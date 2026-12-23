// SPDX-License-Identifier: AGPL-3.0-only

using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace WuGesture.Extensions.TaskbarControl;

/// <summary>
/// 任务栏控制核心逻辑：面向 Windows 10 的「常驻隐藏模式」。
/// 前提是系统已开启任务栏自动隐藏；进入隐藏模式后启动 20ms 轮询的轻量后台监视线程，
/// 周期性实时枚举主/副任务栏窗口，按窗口尺寸自适应判断自动隐藏的「收起」与「展开」状态：
/// 仅在收起状态连续稳定若干 tick 后采集固定基准快照（原位置、宽高、显示器、贴靠边、可见厚度），
/// 以基准按绝对坐标沿贴靠的屏幕边缘向外移出可见厚度像素（完整离屏，消除残留边线/白条）；
/// 动画中间帧、展开冷却期与位置变化中均不采样、不移出，避免与 explorer 动画抢位置导致基准漂移。
/// 当 Win 键、开始菜单或外壳将任务栏滑出（展开）时清理偏移记录、由 explorer 控制完整显示；
/// 光标到达任务栏对应的屏幕边缘时，将已偏移窗口移回基准位置并交给 explorer 原生自动隐藏展开；
/// 光标离开且任务栏重新稳定收起后再移出。退出隐藏模式或释放时停止监视线程并把仍处偏移位置的窗口移回原位。
/// 所有状态由同一把锁保护；不注入 DLL、不安装钩子、不修改注册表/系统设置、不联网、不需要管理员权限。
/// </summary>
internal sealed class TaskbarController : IDisposable
{
    /// <summary>
    /// 系统未开启任务栏自动隐藏时的错误消息（含用户可操作的中文指引）。
    /// </summary>
    internal const string AutoHideDisabledMessage =
        "未开启 Windows 任务栏自动隐藏：请先在 设置 → 个性化 → 任务栏 中开启“自动隐藏任务栏”后再试";

    /// <summary>
    /// 默认后台轮询间隔（毫秒）：20ms 兼顾贴边交接与收起后重新隐藏的响应速度。
    /// </summary>
    internal const int DefaultPollIntervalMs = 20;

    private const string DisposedMessage = "任务栏控制已释放，请重新加载扩展";
    private const int MonitorJoinTimeoutMs = 1000;
    private const string MonitorThreadName = "TaskbarControl.Monitor";

    // 窗口矩形连续保持不变的 tick 数达到该值才视为「稳定」，只有稳定收起才允许采样基准或移出。
    private const int StableTickCount = 3;

    // 检测到展开后保持的冷却 tick 数（20ms 轮询下约 200ms），期间不采样、不移出，避免与 explorer 动画抢位置。
    private const int ExpandCooldownTicks = 10;

    // 位置等价判断容差（像素）：仅用于当前位置 ≈ 基准/移出位置，容忍高 DPI 缩放与坐标舍入带来的 1~2 像素误差；
    // 稳定性判定不使用容差，要求相邻 tick 的窗口矩形完全一致（慢速动画每 tick 位移 ≤2px 也不会被误判为稳定）。
    private const int PositionTolerance = 2;

    private readonly ITaskbarNative _native;
    private readonly int _pollIntervalMs;
    private readonly object _gate = new();

    // 每个任务栏窗口的隐藏状态（基准快照、偏移记录、稳定性追踪与展开冷却）：
    // 键为任务栏窗口句柄；实时枚举清理已消失句柄，避免 explorer 重启后误操作。
    private readonly Dictionary<IntPtr, TaskbarWindowState> _windowStates = [];
    private bool _hiddenMode;
    private bool _disposed;
    private Thread? _monitorThread;
    private ManualResetEventSlim? _monitorStopSignal;

    /// <summary>
    /// 使用默认 Win32 实现与默认轮询间隔创建控制器。构造本身不访问系统窗口或系统设置。
    /// </summary>
    public TaskbarController()
        : this(new Win32TaskbarNative())
    {
    }

    /// <summary>
    /// 使用指定原生实现与轮询间隔创建控制器（供单元测试注入假实现与短/长间隔）。
    /// </summary>
    /// <param name="native">任务栏窗口原生操作实现。</param>
    /// <param name="pollIntervalMs">后台监视线程轮询间隔（毫秒），默认 20ms。</param>
    internal TaskbarController(ITaskbarNative native, int pollIntervalMs = DefaultPollIntervalMs)
    {
        ArgumentNullException.ThrowIfNull(native);
        ArgumentOutOfRangeException.ThrowIfLessThan(pollIntervalMs, 1);
        _native = native;
        _pollIntervalMs = pollIntervalMs;
    }

    /// <summary>
    /// 进入任务栏隐藏模式：要求系统已开启任务栏自动隐藏；进入后立即同步观察一次（收起状态连续稳定后
    /// 按固定基准移出可见厚度像素），并启动后台监视线程持续处理展开/收起、光标贴边交接与 explorer 重启带来的窗口变化。
    /// 已处于隐藏模式时幂等成功并同步刷新一次；未开启自动隐藏时返回带中文指引的失败结果。
    /// </summary>
    /// <returns>操作结果；成功时 <see cref="TaskbarOperationResult.Success"/> 为 <see langword="true"/>。</returns>
    public TaskbarOperationResult Hide()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return TaskbarOperationResult.Fail(DisposedMessage);
            }

            if (_hiddenMode)
            {
                // 幂等：已处于隐藏模式时直接成功，并同步再刷新一次（涵盖 explorer 重启后的新窗口）。
                ApplyHiddenTickLocked();
                return TaskbarOperationResult.Ok;
            }

            if (!_native.IsAutoHideEnabled())
            {
                return TaskbarOperationResult.Fail(AutoHideDisabledMessage);
            }

            _hiddenMode = true;
            try
            {
                // 进入后立即同步观察一次；窗口连续稳定收起后才在后续 tick 移出，不等待后台线程首次轮询。
                ApplyHiddenTickLocked();
                StartMonitorLocked();
            }
            catch
            {
                // 进入失败时回滚隐藏模式并尽力把已移出的窗口移回原位，异常原样向上传播。
                _hiddenMode = false;
                var restoreError = RestoreAllOffsetWindowsLocked();
                if (restoreError is not null)
                {
                    Debug.WriteLine($"[TaskbarControl] 进入隐藏模式失败后的恢复异常：{restoreError.Message}");
                }

                throw;
            }

            return TaskbarOperationResult.Ok;
        }
    }

    /// <summary>
    /// 退出任务栏隐藏模式并停止后台监视线程；将所有仍处于移出位置的窗口移回原位恢复完整显示，
    /// 已自行展开或位置已变化的任务栏不做移动；清空全部窗口状态（基准、稳定性、冷却与偏移记录）。
    /// 未处于隐藏模式时同样成功且幂等；无任务栏窗口时也成功。
    /// </summary>
    /// <returns>操作结果；成功时 <see cref="TaskbarOperationResult.Success"/> 为 <see langword="true"/>。</returns>
    public TaskbarOperationResult Show()
    {
        Thread? thread;
        ManualResetEventSlim? stopSignal;
        Exception? restoreError;

        lock (_gate)
        {
            if (_disposed)
            {
                return TaskbarOperationResult.Fail(DisposedMessage);
            }

            _hiddenMode = false;
            thread = _monitorThread;
            stopSignal = _monitorStopSignal;
            _monitorThread = null;
            _monitorStopSignal = null;

            // 持锁期间线程无法进入 tick；先将 _hiddenMode 置 false，之后线程即使醒来也会直接退出。
            restoreError = RestoreAllOffsetWindowsLocked();
        }

        // 不持锁等待线程退出，避免与线程获取同一把锁造成死锁。
        StopMonitorThread(thread, stopSignal);

        if (restoreError is not null)
        {
            ExceptionDispatchInfo.Capture(restoreError).Throw();
        }

        return TaskbarOperationResult.Ok;
    }

    /// <summary>
    /// 切换任务栏隐藏模式：处于隐藏模式时等价于 <see cref="Show"/>，否则等价于 <see cref="Hide"/>。
    /// 因此未开启系统任务栏自动隐藏时，需要进入隐藏模式的切换同样返回失败。
    /// </summary>
    /// <returns>操作结果。</returns>
    public TaskbarOperationResult Toggle()
    {
        bool enterHiddenMode;
        lock (_gate)
        {
            if (_disposed)
            {
                return TaskbarOperationResult.Fail(DisposedMessage);
            }

            enterHiddenMode = !_hiddenMode;
        }

        // 在锁外调用 Hide/Show，避免可重入锁下等待监视线程退出造成死锁。
        return enterHiddenMode ? Hide() : Show();
    }

    /// <summary>
    /// 释放控制器：幂等且绝不抛异常。停止后台监视线程（带超时等待退出），
    /// 将仍处于移出位置的窗口移回原位并清空全部窗口状态（内部异常只写调试日志）；之后动作一律失败。
    /// 宿主在禁用、重载或退出扩展时调用。
    /// </summary>
    public void Dispose()
    {
        Thread? thread;
        ManualResetEventSlim? stopSignal;
        bool shouldRestore;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            shouldRestore = HasMovedWindowLocked();
            _hiddenMode = false;
            if (!shouldRestore)
            {
                // 无偏移记录时无需枚举恢复，直接丢弃基准/稳定性/冷却状态。
                _windowStates.Clear();
            }

            thread = _monitorThread;
            stopSignal = _monitorStopSignal;
            _monitorThread = null;
            _monitorStopSignal = null;
        }

        try
        {
            StopMonitorThread(thread, stopSignal);
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"[TaskbarControl] 释放时停止监视线程失败：{exception.Message}");
        }

        if (shouldRestore)
        {
            lock (_gate)
            {
                try
                {
                    var restoreError = RestoreAllOffsetWindowsLocked();
                    if (restoreError is not null)
                    {
                        Debug.WriteLine($"[TaskbarControl] 释放时恢复任务栏失败：{restoreError.Message}");
                    }
                }
                catch (Exception exception)
                {
                    _windowStates.Clear();
                    Debug.WriteLine($"[TaskbarControl] 释放时恢复任务栏失败：{exception.Message}");
                }
            }
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// 供单元测试确定性触发一次隐藏模式同步刷新（与后台线程执行同一内部逻辑）。
    /// 未处于隐藏模式或已释放时不做任何事。
    /// </summary>
    internal void RefreshForTest()
    {
        lock (_gate)
        {
            if (_disposed || !_hiddenMode)
            {
                return;
            }

            ApplyHiddenTickLocked();
        }
    }

    /// <summary>
    /// 隐藏模式下的单次同步更新（调用方必须持有 <see cref="_gate"/>）：
    /// 实时枚举全部任务栏窗口并清理已消失句柄的窗口状态，更新每个窗口的稳定性追踪与展开冷却；
    /// 按窗口尺寸自适应判定收起/展开（收起：贴边且 0 &lt; 厚度 &lt;= max(2, 短边 / 4)；展开：厚度超过该阈值或未贴边）：
    /// 展开时清稳定计数、刷新冷却，若存在偏移记录且当前位置仍在移出位置则写回基准原位置，否则仅删除记录；
    /// 光标贴边时把偏移窗口移回基准位置交接给 explorer 并清稳定计数；
    /// 仅稳定收起、不在冷却期且不在移出位置时，以固定基准（首次或失效后重新采集）沿边缘向外移出基准厚度；
    /// 动画中间帧（位置未稳定）不采样、不移出；厚度 == 0 表示已完全移出，保持不动。
    /// </summary>
    private void ApplyHiddenTickLocked()
    {
        var windows = _native.FindTaskbarWindows();
        var liveHandles = new HashSet<IntPtr>();
        foreach (var window in windows)
        {
            liveHandles.Add(window.Handle);
        }

        // explorer 重启后旧句柄消失：清理列表中不再存在的句柄状态，避免句柄复用误操作。
        foreach (var handle in _windowStates.Keys.ToArray())
        {
            if (!liveHandles.Contains(handle))
            {
                _windowStates.Remove(handle);
            }
        }

        var cursor = _native.GetCursorPosition();
        foreach (var window in windows)
        {
            if (!_native.TryGetTaskbarBounds(window.Handle, out var bounds))
            {
                continue;
            }

            if (!_windowStates.TryGetValue(window.Handle, out var state))
            {
                state = new TaskbarWindowState();
                _windowStates.Add(window.Handle, state);
            }

            var rect = bounds.Window;
            UpdateStability(state, rect);

            var docked = TryGetDockedEdge(bounds, out var edge, out var thickness);
            if (state.Baseline is { } invalidBaseline
                && (invalidBaseline.WindowWidth != rect.Width
                    || invalidBaseline.WindowHeight != rect.Height
                    || invalidBaseline.Monitor != bounds.Monitor
                    || invalidBaseline.Edge != edge))
            {
                // 基准失效（窗口宽高/显示器矩形/贴靠边变化或不再贴边）：丢弃基准与偏移记录，允许后续重新采集。
                state.Baseline = null;
                state.Moved = null;
            }

            var inCooldown = state.CooldownTicks > 0;
            if (state.CooldownTicks > 0)
            {
                state.CooldownTicks--;
            }

            if (!docked)
            {
                // 未贴靠任何屏幕边缘：视为展开，按展开分支处理。
                HandleExpandedLocked(window.Handle, state, rect);
                continue;
            }

            // 水平任务栏用窗口高、垂直任务栏用窗口宽计算自适应收起阈值。
            var shortSide = rect.Width >= rect.Height ? rect.Height : rect.Width;
            var collapseThreshold = Math.Max(2, shortSide / 4);
            if (thickness > collapseThreshold)
            {
                // 展开（Win 键/开始菜单/外壳滑出）：explorer 已接管位置。
                HandleExpandedLocked(window.Handle, state, rect);
                continue;
            }

            if (IsCursorAtEdge(cursor.X, cursor.Y, bounds.Monitor, edge))
            {
                if (state.Moved is not null)
                {
                    if (state.Baseline is { } baseline)
                    {
                        // 光标到达屏幕边缘：先把偏移窗口移回基准位置，交给 explorer 原生自动隐藏展开。
                        if (!_native.MoveTaskbarWindow(window.Handle, baseline.OriginalLeft, baseline.OriginalTop))
                        {
                            Debug.WriteLine($"[TaskbarControl] 光标贴边时恢复任务栏窗口位置失败：0x{window.Handle.ToInt64():X}");
                        }
                    }

                    state.Moved = null;
                }

                // 清稳定计数，本轮不重新偏移；光标离开后需重新稳定（且不在冷却期）才再次移出。
                state.StableTicks = 0;
                continue;
            }

            if (thickness == 0)
            {
                // 已完全移出屏幕：不动。
                continue;
            }

            // 以下为收起状态（0 < thickness <= collapseThreshold）。
            if (inCooldown || state.StableTicks < StableTickCount)
            {
                // 展开冷却期内不采样、不移出；位置未稳定（动画中间帧）同样不采样、不移出。
                continue;
            }

            if (IsAtMovedPosition(rect, state))
            {
                // 当前已处于记录的移出位置（比基准更近/等距）：不重复移动，避免与 explorer 抖动抢位置。
                continue;
            }

            var currentBaseline = state.Baseline;
            if (currentBaseline is null
                || !IsNearPosition(
                    rect,
                    currentBaseline.Value.OriginalLeft,
                    currentBaseline.Value.OriginalTop))
            {
                // 稳定收起时采集基准快照；若当前位置离基准超出容差（且不在移出位置附近），
                // 说明 explorer 稳定地重置了收起位置，丢弃旧基准/记录后重新采集（动画帧因未稳定不会走到这里）。
                currentBaseline = new TaskbarBaseline(
                    rect.Left,
                    rect.Top,
                    rect.Width,
                    rect.Height,
                    bounds.Monitor,
                    edge,
                    thickness);
                state.Baseline = currentBaseline;
                state.Moved = null;
            }

            var (targetLeft, targetTop) = ComputeMoveTarget(currentBaseline.Value);
            if (_native.MoveTaskbarWindow(window.Handle, targetLeft, targetTop))
            {
                // 移动成功后记录移出位置，保持基准不变；窗口实际位置已变，稳定性按新位置重新累计。
                state.Moved = new TaskbarMove(targetLeft, targetTop);
                state.LastRect = new TaskbarRect(targetLeft, targetTop, targetLeft + rect.Width, targetTop + rect.Height);
                state.HasLastRect = true;
                state.StableTicks = 1;
            }
        }
    }

    /// <summary>
    /// 处理展开状态（调用方必须持有 <see cref="_gate"/>）：清稳定计数并进入/刷新展开冷却；
    /// 若存在偏移记录，仅当当前位置仍在移出位置容差内时写回基准原位置，否则只删除记录、不移动窗口。
    /// 基准（若未因宽高/显示器/贴靠边变化失效）保留，供下次收起复用。
    /// </summary>
    /// <param name="handle">任务栏窗口句柄。</param>
    /// <param name="state">该窗口的隐藏状态。</param>
    /// <param name="rect">窗口当前矩形。</param>
    private void HandleExpandedLocked(IntPtr handle, TaskbarWindowState state, in TaskbarRect rect)
    {
        state.StableTicks = 0;
        state.CooldownTicks = ExpandCooldownTicks;
        if (state.Moved is { } moved)
        {
            if (state.Baseline is { } baseline && IsNearPosition(rect, moved.Left, moved.Top))
            {
                if (!_native.MoveTaskbarWindow(handle, baseline.OriginalLeft, baseline.OriginalTop))
                {
                    Debug.WriteLine($"[TaskbarControl] 展开时恢复任务栏窗口位置失败：0x{handle.ToInt64():X}");
                }
            }

            state.Moved = null;
        }
    }

    /// <summary>
    /// 更新窗口稳定性追踪（调用方必须持有 <see cref="_gate"/>）：与上一次观察到的矩形精确比较，
    /// 矩形完全一致（Left/Top/Width/Height 均相等，不使用容差）才累加连续稳定计数，否则重置为 1（本轮为新的观察）。
    /// </summary>
    /// <param name="state">该窗口的隐藏状态。</param>
    /// <param name="rect">窗口当前矩形。</param>
    private static void UpdateStability(TaskbarWindowState state, in TaskbarRect rect)
    {
        var unchanged = state.HasLastRect && IsSameWindowRect(state.LastRect, rect);
        state.LastRect = rect;
        state.HasLastRect = true;
        if (unchanged)
        {
            if (state.StableTicks < StableTickCount)
            {
                state.StableTicks++;
            }
        }
        else
        {
            state.StableTicks = 1;
        }
    }

    /// <summary>
    /// 按固定基准计算移出目标位置（绝对屏幕坐标）：沿基准贴靠边向外偏移基准采集时的可见厚度，
    /// 与原逻辑方向一致（顶部向上、底部向下、左侧向左、右侧向右）。
    /// </summary>
    /// <param name="baseline">固定基准快照。</param>
    /// <returns>目标窗口左上角坐标。</returns>
    private static (int Left, int Top) ComputeMoveTarget(in TaskbarBaseline baseline)
    {
        var left = baseline.OriginalLeft;
        var top = baseline.OriginalTop;
        switch (baseline.Edge)
        {
            case TaskbarEdge.Top:
                top -= baseline.OriginalThickness;
                break;
            case TaskbarEdge.Bottom:
                top += baseline.OriginalThickness;
                break;
            case TaskbarEdge.Left:
                left -= baseline.OriginalThickness;
                break;
            case TaskbarEdge.Right:
                left += baseline.OriginalThickness;
                break;
        }

        return (left, top);
    }

    /// <summary>
    /// 将所有仍处偏移位置的窗口移回基准原位置并清空全部窗口状态（基准、稳定性、冷却与偏移记录）
    /// （调用方必须持有 <see cref="_gate"/>）。仅当窗口仍存在且当前位置约等于记录的移出位置时才移回；
    /// 已展开或位置已变化的不移动。无偏移记录时直接清空状态、不枚举窗口。
    /// 逐项尽力恢复，不因单个失败中断其余恢复；返回首个异常供调用方决定抛出或记录。
    /// </summary>
    /// <returns>恢复过程中遇到的首个异常；全部成功或无偏移记录时为 <see langword="null"/>。</returns>
    private Exception? RestoreAllOffsetWindowsLocked()
    {
        if (!HasMovedWindowLocked())
        {
            _windowStates.Clear();
            return null;
        }

        Exception? firstError = null;
        HashSet<IntPtr>? liveHandles = null;
        try
        {
            liveHandles = [.. _native.FindTaskbarWindows().Select(window => window.Handle)];
        }
        catch (Exception exception)
        {
            firstError = exception;
        }

        foreach (var (handle, state) in _windowStates.ToArray())
        {
            if (state.Moved is not { } moved || state.Baseline is not { } baseline)
            {
                continue;
            }

            if (liveHandles is null || !liveHandles.Contains(handle))
            {
                continue;
            }

            try
            {
                if (_native.TryGetTaskbarBounds(handle, out var bounds)
                    && IsNearPosition(bounds.Window, moved.Left, moved.Top))
                {
                    if (!_native.MoveTaskbarWindow(handle, baseline.OriginalLeft, baseline.OriginalTop))
                    {
                        Debug.WriteLine($"[TaskbarControl] 恢复任务栏窗口位置失败：0x{handle.ToInt64():X}");
                    }
                }
            }
            catch (Exception exception)
            {
                firstError ??= exception;
            }
        }

        _windowStates.Clear();
        return firstError;
    }

    /// <summary>
    /// 判断当前是否存在偏移记录（调用方必须持有 <see cref="_gate"/>）。
    /// </summary>
    /// <returns>至少一个窗口处于移出位置时返回 <see langword="true"/>。</returns>
    private bool HasMovedWindowLocked()
    {
        foreach (var state in _windowStates.Values)
        {
            if (state.Moved is not null)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 根据窗口矩形与所属显示器完整矩形判断任务栏贴靠的屏幕边缘及其在屏幕内的可见厚度（像素）。
    /// 宽 ≥ 高视为水平任务栏（先判顶部、再判底部）；否则视为垂直任务栏（先判左侧、再判右侧）。
    /// </summary>
    /// <param name="bounds">窗口矩形与所属显示器矩形。</param>
    /// <param name="edge">贴靠的屏幕边缘；未贴边时为 <see cref="TaskbarEdge.None"/>。</param>
    /// <param name="thickness">窗口在屏幕内的可见厚度；未贴边或尺寸无效时为 0。</param>
    /// <returns>窗口贴靠某条屏幕边缘时返回 <see langword="true"/>。</returns>
    private static bool TryGetDockedEdge(in TaskbarBounds bounds, out TaskbarEdge edge, out int thickness)
    {
        edge = TaskbarEdge.None;
        thickness = 0;

        var window = bounds.Window;
        var monitor = bounds.Monitor;
        var windowWidth = window.Width;
        var windowHeight = window.Height;
        if (windowWidth <= 0 || windowHeight <= 0)
        {
            return false;
        }

        if (windowWidth >= windowHeight)
        {
            if (window.Top <= monitor.Top)
            {
                edge = TaskbarEdge.Top;
                thickness = Math.Max(0, window.Bottom - monitor.Top);
                return true;
            }

            if (window.Bottom >= monitor.Bottom)
            {
                edge = TaskbarEdge.Bottom;
                thickness = Math.Max(0, monitor.Bottom - window.Top);
                return true;
            }

            return false;
        }

        if (window.Left <= monitor.Left)
        {
            edge = TaskbarEdge.Left;
            thickness = Math.Max(0, window.Right - monitor.Left);
            return true;
        }

        if (window.Right >= monitor.Right)
        {
            edge = TaskbarEdge.Right;
            thickness = Math.Max(0, monitor.Right - window.Left);
            return true;
        }

        return false;
    }

    /// <summary>
    /// 判断光标是否位于任务栏对应屏幕边缘：水平任务栏要求另一轴坐标落在显示器范围内（底部/右侧容差 1px）。
    /// </summary>
    /// <param name="cursorX">光标 X 坐标。</param>
    /// <param name="cursorY">光标 Y 坐标。</param>
    /// <param name="monitor">所属显示器完整矩形。</param>
    /// <param name="edge">任务栏贴靠的屏幕边缘。</param>
    /// <returns>光标位于对应边缘时返回 <see langword="true"/>。</returns>
    private static bool IsCursorAtEdge(int cursorX, int cursorY, in TaskbarRect monitor, TaskbarEdge edge)
    {
        var withinHorizontal = cursorX >= monitor.Left && cursorX <= monitor.Right;
        var withinVertical = cursorY >= monitor.Top && cursorY <= monitor.Bottom;
        return edge switch
        {
            TaskbarEdge.Top => cursorY <= monitor.Top && withinHorizontal,
            TaskbarEdge.Bottom => cursorY >= monitor.Bottom - 1 && withinHorizontal,
            TaskbarEdge.Left => cursorX <= monitor.Left && withinVertical,
            TaskbarEdge.Right => cursorX >= monitor.Right - 1 && withinVertical,
            _ => false,
        };
    }

    /// <summary>
    /// 判断窗口当前位置是否处于移出位置（容差 <see cref="PositionTolerance"/> 内）；当基准与移出位置距离很近
    /// （例如可见厚度 2px 时两者相距仅 2px）导致当前位置同时落在两者容差内时，以距更近者为准，
    /// 避免把已回到基准收起位置的窗口误判为仍在移出位置而不再移出。
    /// </summary>
    /// <param name="window">窗口当前矩形。</param>
    /// <param name="state">该窗口的隐藏状态。</param>
    /// <returns>当前位置更接近（或等距于）移出位置时返回 <see langword="true"/>。</returns>
    private static bool IsAtMovedPosition(in TaskbarRect window, TaskbarWindowState state)
    {
        if (state.Moved is not { } moved || !IsNearPosition(window, moved.Left, moved.Top))
        {
            return false;
        }

        if (state.Baseline is not { } baseline)
        {
            return true;
        }

        return PositionDistance(window, moved.Left, moved.Top)
            <= PositionDistance(window, baseline.OriginalLeft, baseline.OriginalTop);
    }

    /// <summary>
    /// 计算窗口左上角到指定位置的距离（曼哈顿距离，像素），用于区分容差范围内的更近位置。
    /// </summary>
    /// <param name="window">窗口当前矩形。</param>
    /// <param name="left">目标左边界。</param>
    /// <param name="top">目标上边界。</param>
    /// <returns>左、上边界差值绝对值之和。</returns>
    private static int PositionDistance(in TaskbarRect window, int left, int top)
    {
        return Math.Abs(window.Left - left) + Math.Abs(window.Top - top);
    }

    /// <summary>
    /// 判断窗口当前位置是否约等于指定位置（容差 <see cref="PositionTolerance"/> 像素）。
    /// </summary>
    /// <param name="window">窗口当前矩形。</param>
    /// <param name="left">目标左边界。</param>
    /// <param name="top">目标上边界。</param>
    /// <returns>左、上边界均在容差内时返回 <see langword="true"/>。</returns>
    private static bool IsNearPosition(in TaskbarRect window, int left, int top)
    {
        return Math.Abs(window.Left - left) <= PositionTolerance
            && Math.Abs(window.Top - top) <= PositionTolerance;
    }

    /// <summary>
    /// 判断两个窗口矩形是否完全一致（Left/Top/Width/Height 精确相等，不使用容差）。
    /// 仅用于稳定性判定：慢速展开/收起动画每 tick 可能只位移 ≤2px，若使用容差会被误判为稳定。
    /// </summary>
    /// <param name="first">上一次观察到的窗口矩形。</param>
    /// <param name="second">当前窗口矩形。</param>
    /// <returns>位置与宽高完全相同时返回 <see langword="true"/>。</returns>
    private static bool IsSameWindowRect(in TaskbarRect first, in TaskbarRect second)
    {
        return first.Left == second.Left
            && first.Top == second.Top
            && first.Width == second.Width
            && first.Height == second.Height;
    }

    /// <summary>
    /// 启动后台监视线程（调用方必须持有 <see cref="_gate"/>）。
    /// 线程为后台线程，宿主退出时不阻止进程结束。
    /// </summary>
    private void StartMonitorLocked()
    {
        var stopSignal = new ManualResetEventSlim(false);
        var thread = new Thread(() => MonitorLoop(stopSignal))
        {
            IsBackground = true,
            Name = MonitorThreadName,
        };

        _monitorStopSignal = stopSignal;
        _monitorThread = thread;
        try
        {
            thread.Start();
        }
        catch
        {
            _monitorThread = null;
            _monitorStopSignal = null;
            stopSignal.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 后台监视线程主循环：按轮询间隔唤醒并执行一次隐藏模式更新。
    /// 任何异常都必须捕获并写调试日志，不得逃逸导致宿主进程终止。
    /// </summary>
    private void MonitorLoop(ManualResetEventSlim stopSignal)
    {
        try
        {
            while (!stopSignal.IsSet)
            {
                if (stopSignal.Wait(_pollIntervalMs))
                {
                    break;
                }

                try
                {
                    lock (_gate)
                    {
                        if (_disposed
                            || !_hiddenMode
                            || !ReferenceEquals(_monitorThread, Thread.CurrentThread))
                        {
                            break;
                        }

                        ApplyHiddenTickLocked();
                    }
                }
                catch (Exception exception)
                {
                    Debug.WriteLine($"[TaskbarControl] 后台轮询异常：{exception.Message}");
                }
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"[TaskbarControl] 监视线程异常退出：{exception.Message}");
        }
    }

    /// <summary>
    /// 请求监视线程停止并带超时等待退出；不持有 <see cref="_gate"/> 调用，避免死锁。
    /// </summary>
    private static void StopMonitorThread(Thread? thread, ManualResetEventSlim? stopSignal)
    {
        try
        {
            stopSignal?.Set();
        }
        catch (ObjectDisposedException)
        {
            // 停止信号已释放：线程早已结束，直接继续等待。
        }

        if (thread is null)
        {
            stopSignal?.Dispose();
            return;
        }

        if (ReferenceEquals(thread, Thread.CurrentThread))
        {
            // 理论上不会从监视线程自身触发；仅发出停止信号，由线程自然退出。
            return;
        }

        var joined = false;
        try
        {
            joined = thread.Join(MonitorJoinTimeoutMs);
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"[TaskbarControl] 等待监视线程退出异常：{exception.Message}");
        }

        if (joined)
        {
            stopSignal?.Dispose();
        }
        else
        {
            // 超时未退出：线程已收到停止信号且受 _disposed/_hiddenMode 保护不会越过锁继续移动窗口。
            Debug.WriteLine("[TaskbarControl] 监视线程未在超时内退出，已请求停止。");
        }
    }

    /// <summary>
    /// 任务栏贴靠的屏幕边缘。
    /// </summary>
    private enum TaskbarEdge
    {
        None,
        Top,
        Bottom,
        Left,
        Right,
    }

    /// <summary>
    /// 稳定收起时采集的固定基准快照：原位置、窗口宽高、所属显示器矩形、贴靠边与当时可见厚度。
    /// 基准一旦固定，后续 tick 不覆盖，仅在句柄消失、宽高/显示器/贴靠边变化或稳定收起位置被重置时丢弃重采。
    /// </summary>
    /// <param name="OriginalLeft">基准原位置左边界。</param>
    /// <param name="OriginalTop">基准原位置上边界。</param>
    /// <param name="WindowWidth">基准采集时的窗口宽度。</param>
    /// <param name="WindowHeight">基准采集时的窗口高度。</param>
    /// <param name="Monitor">基准采集时的所属显示器矩形（<c>rcMonitor</c>）。</param>
    /// <param name="Edge">基准采集时的贴靠边。</param>
    /// <param name="OriginalThickness">基准采集时的可见厚度（移出距离）。</param>
    private readonly record struct TaskbarBaseline(
        int OriginalLeft,
        int OriginalTop,
        int WindowWidth,
        int WindowHeight,
        TaskbarRect Monitor,
        TaskbarEdge Edge,
        int OriginalThickness);

    /// <summary>
    /// 单个任务栏窗口的移出位置记录：成功移出后窗口左上角的绝对屏幕坐标。
    /// </summary>
    /// <param name="Left">移出后窗口左边界。</param>
    /// <param name="Top">移出后窗口上边界。</param>
    private readonly record struct TaskbarMove(int Left, int Top);

    /// <summary>
    /// 单个任务栏窗口的隐藏状态：固定基准快照、偏移记录、稳定性追踪与展开冷却计数。
    /// </summary>
    private sealed class TaskbarWindowState
    {
        /// <summary>稳定收起时采集的固定基准快照；未采集或已失效时为 <see langword="null"/>。</summary>
        public TaskbarBaseline? Baseline { get; set; }

        /// <summary>移出位置记录；未移出或已清理时为 <see langword="null"/>。</summary>
        public TaskbarMove? Moved { get; set; }

        /// <summary>上一次观察到的窗口矩形。</summary>
        public TaskbarRect LastRect { get; set; }

        /// <summary>是否已观察到过窗口矩形。</summary>
        public bool HasLastRect { get; set; }

        /// <summary>窗口矩形连续保持不变的 tick 计数（达到 <see cref="StableTickCount"/> 视为稳定）。</summary>
        public int StableTicks { get; set; }

        /// <summary>展开冷却剩余 tick 数；大于 0 时不采样、不移出。</summary>
        public int CooldownTicks { get; set; }
    }
}
