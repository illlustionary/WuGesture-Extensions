// SPDX-License-Identifier: AGPL-3.0-only

using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace WuGesture.Extensions.TaskbarControl;

/// <summary>
/// 任务栏控制核心逻辑：面向 Windows 10 的「常驻隐藏模式」。
/// 前提是系统已开启任务栏自动隐藏；进入隐藏模式后启动 20ms 轮询的轻量后台监视线程，
/// 周期性实时枚举主/副任务栏窗口，对处于自动隐藏「收起」状态的任务栏窗口沿其贴靠的屏幕边缘
/// 向外移出 2 像素（完整离屏，消除残留边线/白条）；当 Win 键、开始菜单或外壳将任务栏滑出（展开）时
/// 仅删除偏移记录、由 explorer 控制完整显示，之后再次收起时重新移出。
/// 光标到达任务栏对应的屏幕边缘时，将已偏移窗口移回原位并交给 explorer 原生自动隐藏展开；
/// 光标离开且任务栏仍收起时再移出。退出隐藏模式或释放时停止监视线程并把仍处偏移位置的窗口移回原位。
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
    private const int CollapsedThicknessThreshold = 4;
    private const int PositionTolerance = 1;

    private readonly ITaskbarNative _native;
    private readonly int _pollIntervalMs;
    private readonly object _gate = new();

    // 已移出窗口的偏移记录：键为任务栏窗口句柄；实时枚举清理已消失句柄，避免 explorer 重启后误操作。
    private readonly Dictionary<IntPtr, TaskbarOffset> _offsets = [];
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
    /// 进入任务栏隐藏模式：要求系统已开启任务栏自动隐藏；进入后立即同步将收起状态的任务栏移出 2 像素，
    /// 并启动后台监视线程持续处理展开/收起、光标贴边交接与 explorer 重启带来的窗口变化。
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
                // 进入后立即同步执行一次移出/更新，不等待后台线程首次轮询。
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
    /// 已自行展开或位置已变化的任务栏不做移动；清空偏移记录。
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
    /// 将仍处于移出位置的窗口移回原位并清空偏移记录（内部异常只写调试日志）；之后动作一律失败。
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
            shouldRestore = _offsets.Count > 0;
            _hiddenMode = false;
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
                    _offsets.Clear();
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
    /// 实时枚举全部任务栏窗口并清理已消失句柄的偏移记录；按窗口矩形与所属显示器矩形判断贴靠边缘与可见厚度：
    /// 可见厚度 &gt; 4 视为展开（仅清除记录不移动）；厚度 &lt;= 4 视为收起，光标位于对应屏幕边缘时把已偏移窗口
    /// 移回原位交接给 explorer，否则在厚度 &gt; 0 且未处于移出位置时沿边缘向外移出厚度像素；厚度 == 0 时保持不动。
    /// </summary>
    private void ApplyHiddenTickLocked()
    {
        var windows = _native.FindTaskbarWindows();

        if (_offsets.Count > 0)
        {
            // explorer 重启后旧句柄消失：清理列表中不再存在的句柄记录，避免句柄复用误操作。
            var liveHandles = new HashSet<IntPtr>();
            foreach (var window in windows)
            {
                liveHandles.Add(window.Handle);
            }

            foreach (var handle in _offsets.Keys.ToArray())
            {
                if (!liveHandles.Contains(handle))
                {
                    _offsets.Remove(handle);
                }
            }
        }

        var cursor = _native.GetCursorPosition();
        foreach (var window in windows)
        {
            if (!_native.TryGetTaskbarBounds(window.Handle, out var bounds))
            {
                continue;
            }

            if (!TryGetDockedEdge(bounds, out var edge, out var thickness))
            {
                // 未贴靠任何屏幕边缘：视为可见/展开，仅清除偏移记录，不移动窗口。
                _offsets.Remove(window.Handle);
                continue;
            }

            if (thickness > CollapsedThicknessThreshold)
            {
                // 展开（Win 键/开始菜单/外壳滑出）：explorer 已接管位置，仅删除记录，不移动窗口。
                _offsets.Remove(window.Handle);
                continue;
            }

            // 以下为收起状态（含已完全移出屏幕厚度为 0 的情况）。
            if (IsCursorAtEdge(cursor.X, cursor.Y, bounds.Monitor, edge))
            {
                if (_offsets.Remove(window.Handle, out var previous))
                {
                    // 光标到达屏幕边缘：先把偏移窗口移回原位，交给 explorer 原生自动隐藏展开。
                    if (!_native.MoveTaskbarWindow(window.Handle, previous.OriginalLeft, previous.OriginalTop))
                    {
                        Debug.WriteLine($"[TaskbarControl] 光标贴边时恢复任务栏窗口位置失败：0x{window.Handle.ToInt64():X}");
                    }
                }

                // 本轮不重新偏移；本来没偏移也不动，让 explorer 原生展开。
                continue;
            }

            if (thickness == 0)
            {
                // 已完全移出屏幕：有记录保持，无记录不处理。
                continue;
            }

            if (_offsets.TryGetValue(window.Handle, out var existing)
                && IsNearPosition(bounds.Window, existing.MovedLeft, existing.MovedTop))
            {
                // 当前已处于记录的移出位置：不重复移动。
                continue;
            }

            var left = bounds.Window.Left;
            var top = bounds.Window.Top;
            var targetLeft = left;
            var targetTop = top;
            switch (edge)
            {
                case TaskbarEdge.Top:
                    targetTop = top - thickness;
                    break;
                case TaskbarEdge.Bottom:
                    targetTop = top + thickness;
                    break;
                case TaskbarEdge.Left:
                    targetLeft = left - thickness;
                    break;
                case TaskbarEdge.Right:
                    targetLeft = left + thickness;
                    break;
            }

            if (_native.MoveTaskbarWindow(window.Handle, targetLeft, targetTop))
            {
                // 记录原始位置与移出位置；explorer 把带残边窗口重置回来或首次进入时覆盖旧记录。
                _offsets[window.Handle] = new TaskbarOffset(
                    left,
                    top,
                    targetLeft,
                    targetTop,
                    targetLeft - left,
                    targetTop - top);
            }
        }
    }

    /// <summary>
    /// 将所有仍处偏移位置的窗口移回原位置并清空偏移记录（调用方必须持有 <see cref="_gate"/>）。
    /// 仅当窗口仍存在且当前位置约等于记录的移出位置时才移回；已展开或位置已变化的不移动。
    /// 逐项尽力恢复，不因单个失败中断其余恢复；返回首个异常供调用方决定抛出或记录。
    /// </summary>
    private Exception? RestoreAllOffsetWindowsLocked()
    {
        if (_offsets.Count == 0)
        {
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

        foreach (var (handle, offset) in _offsets.ToArray())
        {
            if (liveHandles is null || !liveHandles.Contains(handle))
            {
                continue;
            }

            try
            {
                if (_native.TryGetTaskbarBounds(handle, out var bounds)
                    && IsNearPosition(bounds.Window, offset.MovedLeft, offset.MovedTop))
                {
                    if (!_native.MoveTaskbarWindow(handle, offset.OriginalLeft, offset.OriginalTop))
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

        _offsets.Clear();
        return firstError;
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
    /// 判断窗口当前位置是否约等于指定位置（容差 1 像素）。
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
    /// 单个任务栏窗口的偏移记录：原始位置、移出位置与偏移量。
    /// </summary>
    /// <param name="OriginalLeft">偏移前窗口左边界。</param>
    /// <param name="OriginalTop">偏移前窗口上边界。</param>
    /// <param name="MovedLeft">移出后窗口左边界。</param>
    /// <param name="MovedTop">移出后窗口上边界。</param>
    /// <param name="Dx">水平偏移量（像素，沿边缘向外为正/负）。</param>
    /// <param name="Dy">垂直偏移量（像素，沿边缘向外为正/负）。</param>
    private readonly record struct TaskbarOffset(
        int OriginalLeft,
        int OriginalTop,
        int MovedLeft,
        int MovedTop,
        int Dx,
        int Dy);
}
