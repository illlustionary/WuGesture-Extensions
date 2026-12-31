// SPDX-License-Identifier: AGPL-3.0-only

using System.Runtime.ExceptionServices;

namespace WuGesture.Extensions.TaskbarControl;

/// <summary>
/// 任务栏控制核心逻辑：面向 Windows 10 的「常驻隐藏模式」。
/// 前提是系统已开启任务栏自动隐藏；进入隐藏模式后启动约 10ms 轮询的轻量后台监视线程，
/// 周期性实时枚举主/副任务栏窗口，按窗口尺寸自适应判断自动隐藏的「收起」与「展开」状态：
/// 仅在窗口连续稳定收起后采集固定基准快照（原位置、宽高、显示器、贴靠边、可见厚度），
/// 当光标不在任务栏对应的屏幕边缘且窗口处于收起基准位置时，用 <c>SetWindowRgn</c> 裁剪掉窗口位于屏幕内的
/// 残留厚度（不改变窗口位置、宽高与可见性，不裁剪四周），使 explorer 在任意全屏遮罩/覆盖层显示或隐藏时
/// 重置窗口矩形也不会露出底部 2px 残留白线；窗口始终保持可见且矩形由 explorer 自由管理，
/// 按 Win 键、打开开始菜单、切换等 explorer 滑出任务栏时，矩形一离开收起基准即清除裁剪区域完整显示；
/// 光标到达任务栏对应的屏幕边缘并连续驻留达到驻留阈值后同样清除裁剪区域并交给 explorer 原生展开；
/// 光标离开且任务栏收回基准收起位置后再次裁剪。Win 键按下（含触发角等方式在同一瞬间按下又抬起的模拟 Win 键）
/// 时只读预判并提前清除裁剪区域并短暂宽限，避免滑出首帧被裁剪。退出隐藏模式或释放时清除所有由本插件设置的裁剪区域并清空状态。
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
    /// 默认后台轮询间隔（毫秒）：约 10ms 轮询一次，及时裁剪收起的任务栏并响应贴边/展开。
    /// </summary>
    internal const int DefaultPollIntervalMs = 10;

    /// <summary>
    /// 光标到达任务栏屏幕边缘后需连续停留的 tick 数（10ms 轮询下约 60ms），达到后才清除已设置的裁剪区域并交给 explorer 展开；
    /// 避免手势起手/划过屏幕边缘时瞬间放出任务栏。
    /// </summary>
    internal const int CursorEdgeDwellTicks = 6;

    /// <summary>
    /// 检测到 Win 键按下后保持完整显示的宽限 tick 数（10ms 轮询下约 150ms），
    /// 覆盖 explorer 从收到 Win 键到开始滑出任务栏的动画起始时间；宽限期满且窗口仍处于收起基准时重新裁剪。
    /// </summary>
    internal const int WinKeyGraceTicks = 15;

    /// <summary>
    /// 光标贴边判定的最小容差（像素）：与 Windows 10 自动隐藏收起时残留的 2px 可见厚度对齐
    /// （实测 explorer 仅在光标进入底部 2px 时响应展开；更远会显示却不展开、停在 2px 白条）。
    /// 高 DPI 或高任务栏下基准可见厚度更大时取基准厚度。
    /// </summary>
    internal const int MinEdgeRevealTolerance = 2;

    private const string DisposedMessage = "任务栏控制已释放，请重新加载扩展";
    private const int MonitorJoinTimeoutMs = 1000;
    private const string MonitorThreadName = "TaskbarControl.Monitor";

    // 窗口矩形连续保持不变的 tick 数达到该值才视为「稳定」，只有稳定收起才允许采集基准或裁剪。
    private const int StableTickCount = 3;

    private readonly ITaskbarNative _native;
    private readonly int _pollIntervalMs;
    private readonly object _gate = new();

    // 每个任务栏窗口的隐藏状态（基准快照、稳定性追踪、光标驻留与裁剪记录）：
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
    /// <param name="pollIntervalMs">后台监视线程轮询间隔（毫秒），默认 10ms。</param>
    internal TaskbarController(ITaskbarNative native, int pollIntervalMs = DefaultPollIntervalMs)
    {
        ArgumentNullException.ThrowIfNull(native);
        ArgumentOutOfRangeException.ThrowIfLessThan(pollIntervalMs, 1);
        _native = native;
        _pollIntervalMs = pollIntervalMs;
    }

    /// <summary>
    /// 进入任务栏隐藏模式：要求系统已开启任务栏自动隐藏；进入后立即同步观察一次（收起状态连续稳定后
    /// 设置裁剪区域隐藏屏幕内的残留边线），并启动后台监视线程持续处理展开/收起、光标贴边显示、Win 键预判
    /// 与 explorer 重启带来的窗口变化。已处于隐藏模式时幂等成功并同步刷新一次；未开启自动隐藏时返回带中文指引的失败结果。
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
            TaskbarDiagnosticLog.Write($"进入隐藏模式（轮询间隔 {_pollIntervalMs}ms，稳定 {StableTickCount} tick，光标贴边驻留 {CursorEdgeDwellTicks} tick，Win 键宽限 {WinKeyGraceTicks} tick）");
            try
            {
                // 进入后立即同步观察一次；窗口连续稳定收起后才在后续 tick 设置裁剪区域，不等待后台线程首次轮询。
                ApplyHiddenTickLocked();
                StartMonitorLocked();
            }
            catch
            {
                // 进入失败时回滚隐藏模式并尽力清除已设置的裁剪区域，异常原样向上传播。
                _hiddenMode = false;
                var restoreError = RestoreAllAppliedRegionsLocked();
                if (restoreError is not null)
                {
                    TaskbarDiagnosticLog.Write($"进入隐藏模式失败后的恢复异常：{restoreError.Message}");
                }

                throw;
            }

            return TaskbarOperationResult.Ok;
        }
    }

    /// <summary>
    /// 退出任务栏隐藏模式并停止后台监视线程；清除所有由本插件设置的任务栏窗口裁剪区域，
    /// 并清空全部窗口状态（基准、稳定性与裁剪记录）。未处于隐藏模式时同样成功且幂等；无任务栏窗口时也成功。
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
            TaskbarDiagnosticLog.Write("退出隐藏模式：停止监视线程并清除由本插件设置的任务栏窗口裁剪区域");
            thread = _monitorThread;
            stopSignal = _monitorStopSignal;
            _monitorThread = null;
            _monitorStopSignal = null;

            // 持锁期间线程无法进入 tick；先将 _hiddenMode 置 false，之后线程即使醒来也会直接退出。
            restoreError = RestoreAllAppliedRegionsLocked();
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
    /// 清除仍由本插件设置的任务栏窗口裁剪区域并清空全部窗口状态（内部异常只写调试日志）；之后动作一律失败。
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
            shouldRestore = HasAppliedRegionLocked();
            _hiddenMode = false;
            if (!shouldRestore)
            {
                // 无裁剪记录时无需恢复，直接丢弃基准/稳定性状态。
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
            TaskbarDiagnosticLog.Write($"释放时停止监视线程失败：{exception.Message}");
        }

        if (shouldRestore)
        {
            lock (_gate)
            {
                try
                {
                    var restoreError = RestoreAllAppliedRegionsLocked();
                    if (restoreError is not null)
                    {
                        TaskbarDiagnosticLog.Write($"释放时恢复任务栏失败：{restoreError.Message}");
                    }
                }
                catch (Exception exception)
                {
                    TaskbarDiagnosticLog.Write($"释放时恢复任务栏失败：{exception.Message}");
                }
                finally
                {
                    _windowStates.Clear();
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
    /// 实时枚举全部任务栏窗口；枚举暂时遗漏但句柄仍有效的已知任务栏窗口（如 Windows 10 打开开始菜单期间
    /// <c>EnumWindows</c> 枚举不到 <c>Shell_TrayWnd</c>）按缓存句柄继续处理，仅清理确实不再是任务栏窗口的句柄状态；
    /// 更新每个窗口的稳定性追踪；
    /// 按窗口尺寸自适应判定收起/展开（收起：贴边且 0 &lt; 厚度 &lt;= max(2, 短边 / 4)；展开：厚度超过该阈值或未贴边）：
    /// 展开时清稳定计数与光标驻留，若窗口已设置裁剪区域则立即清除恢复完整显示（交还 explorer，如 Win 键/开始菜单）；
    /// 收起时：光标到达任务栏对应的屏幕边缘并连续驻留达到 <see cref="CursorEdgeDwellTicks"/> 后清除裁剪区域
    /// 交给 explorer 展开；光标离开后，窗口精确回到固定基准收起矩形时立即裁剪（每次校验区域是否被 explorer 重置并补设），
    /// 基准未知或稳定到新位置时连续稳定 <see cref="StableTickCount"/> 个 tick 后采集/更新基准并裁剪；
    /// 窗口矩形偏离基准（展开/收起动画中间帧）时立即清除裁剪区域，避免裁剪到展开中的任务栏；
    /// Win 键按下时提前清除裁剪区域并进入 <see cref="WinKeyGraceTicks"/> 宽限期，宽限期内不重新裁剪。
    /// 裁剪只针对窗口在屏幕内的残留厚度（不裁四周），不改变窗口可见性、位置与宽高，explorer 始终自由移动其矩形。
    /// </summary>
    private void ApplyHiddenTickLocked()
    {
        var windows = new List<TaskbarWindow>(_native.FindTaskbarWindows());
        var liveHandles = new HashSet<IntPtr>();
        foreach (var window in windows)
        {
            liveHandles.Add(window.Handle);
        }

        // Windows 10 打开开始菜单期间，后台线程调用 EnumWindows 会暂时枚举不到 Shell_TrayWnd，
        // 但窗口句柄仍有效且矩形已展开；此时必须保留已有状态并继续按缓存句柄处理，
        // 否则会误判窗口消失而丢弃裁剪记录，导致展开后的任务栏仍被裁掉顶部残留厚度（任务栏与开始菜单之间出现 2px 空隙）。
        foreach (var handle in _windowStates.Keys.ToArray())
        {
            if (liveHandles.Contains(handle))
            {
                continue;
            }

            if (_native.TryGetTaskbarWindow(handle, out var cachedWindow))
            {
                windows.Add(cachedWindow);
                liveHandles.Add(handle);
                continue;
            }

            // 句柄确实不再是任务栏窗口（explorer 重启后旧句柄消失）：清理状态，避免句柄复用误操作。
            TaskbarDiagnosticLog.Write($"任务栏窗口 0x{handle.ToInt64():X} 已消失，清理其隐藏状态");
            _windowStates.Remove(handle);
        }

        var cursor = _native.GetCursorPosition();
        var winKeyPressed = _native.IsWindowsKeyPressed();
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
                TaskbarDiagnosticLog.Write(
                    $"发现任务栏窗口 0x{window.Handle.ToInt64():X}（{(window.IsPrimary ? "主" : "副")}），矩形 {FormatRect(bounds.Window)}");
            }

            var rect = bounds.Window;
            var docked = TryGetDockedEdge(bounds, out var edge, out var thickness);
            var previousRect = state.LastRect;
            var hadPreviousRect = state.HasLastRect;
            UpdateStability(state, rect);
            if (hadPreviousRect && !IsSameWindowRect(previousRect, rect))
            {
                TaskbarDiagnosticLog.Write(
                    $"任务栏窗口 0x{window.Handle.ToInt64():X} 位置变化：{FormatRect(previousRect)} -> {FormatRect(rect)}（{DescribeWindowState(docked, edge, thickness)}，RegionApplied={state.RegionApplied}，StableTicks={state.StableTicks}）");
            }

            if (winKeyPressed)
            {
                state.WinKeyGraceTicks = WinKeyGraceTicks;
            }
            else if (state.WinKeyGraceTicks > 0)
            {
                state.WinKeyGraceTicks--;
            }

            if (state.Baseline is { } invalidBaseline
                && (invalidBaseline.WindowWidth != rect.Width
                    || invalidBaseline.WindowHeight != rect.Height
                    || invalidBaseline.Monitor != bounds.Monitor
                    || invalidBaseline.Edge != edge))
            {
                // 基准失效（窗口宽高/显示器矩形/贴靠边变化或不再贴边）：丢弃基准，允许后续重新采集。
                TaskbarDiagnosticLog.Write($"任务栏窗口 0x{window.Handle.ToInt64():X} 基准失效（窗口宽高/显示器矩形/贴靠边变化），丢弃基准");
                state.Baseline = null;
            }

            if (!docked)
            {
                // 未贴靠任何屏幕边缘：视为展开，按展开分支处理。
                HandleExpandedLocked(window.Handle, state, rect, docked: false, TaskbarEdge.None, thickness);
                continue;
            }

            // 水平任务栏用窗口高、垂直任务栏用窗口宽计算自适应收起阈值。
            var shortSide = rect.Width >= rect.Height ? rect.Height : rect.Width;
            var collapseThreshold = Math.Max(2, shortSide / 4);
            if (thickness > collapseThreshold)
            {
                // 展开（Win 键/开始菜单/外壳滑出或全屏覆盖层导致任务栏滑出）：explorer 已接管位置。
                HandleExpandedLocked(window.Handle, state, rect, docked: true, edge, thickness);
                continue;
            }

            if (state.WasExpanded)
            {
                state.WasExpanded = false;
                TaskbarDiagnosticLog.Write(
                    $"任务栏窗口 0x{window.Handle.ToInt64():X} 回到收起状态（{DescribeWindowState(docked: true, edge, thickness)}，StableTicks={state.StableTicks}，RegionApplied={state.RegionApplied}）");
            }

            // 贴边触区与自动隐藏收起时的可见残留厚度对齐（至少 2px），确保恢复完整显示后 explorer 会自动开始展开动画，
            // 不会出现“显示了却停在 2px 白条”的情况。
            var edgeTolerance = Math.Max(MinEdgeRevealTolerance, state.Baseline?.OriginalThickness ?? thickness);
            var cursorAtEdge = IsCursorAtEdge(cursor.X, cursor.Y, bounds.Monitor, edge, edgeTolerance);
            if (cursorAtEdge)
            {
                if (state.EdgeDwellTicks == 0)
                {
                    TaskbarDiagnosticLog.Write(
                        $"光标到达任务栏边缘（{edge}，光标 {cursor.X},{cursor.Y}），开始驻留计时（需连续 {CursorEdgeDwellTicks} tick）");
                }

                if (state.EdgeDwellTicks < CursorEdgeDwellTicks)
                {
                    state.EdgeDwellTicks++;
                }

                if (state.EdgeDwellTicks >= CursorEdgeDwellTicks)
                {
                    // 光标在边缘驻留达到阈值：清除裁剪区域，交给 explorer 原生自动隐藏展开。
                    ClearRegionLocked(
                        window.Handle,
                        state,
                        $"光标贴边驻留达到 {CursorEdgeDwellTicks} tick，清除裁剪区域交给 explorer 展开");
                }

                // 光标贴边时保持当前显示状态，本轮不采样、不裁剪。
                continue;
            }

            if (state.EdgeDwellTicks > 0)
            {
                TaskbarDiagnosticLog.Write($"光标离开任务栏边缘（{edge}），驻留计时清零");
                state.EdgeDwellTicks = 0;
            }

            if (winKeyPressed)
            {
                // Win 键按下：提前清除裁剪区域，避免 explorer 刚开始滑出时仍被裁剪；宽限期见下方基准分支。
                ClearRegionLocked(window.Handle, state, "Win 键按下，提前清除裁剪区域");
            }

            // 窗口精确回到固定基准收起矩形（展开后收回的终点，或外部覆盖层重置回基准）：首次精确观察即裁剪，
            // 避免在收起终点露出 2px 残留白线；每次校验区域是否仍存在（explorer 可能自行重置），宽限期内不重新裁剪。
            if (state.Baseline is { } baseline)
            {
                if (IsExactBaselineRect(rect, baseline))
                {
                    if (state.WinKeyGraceTicks > 0)
                    {
                        ClearRegionLocked(window.Handle, state, "Win 键展开宽限期内保持完整显示");
                        continue;
                    }

                    ApplyRegionLocked(window.Handle, state, rect, edge, thickness, "精确回到收起基准");
                    continue;
                }

                // 矩形偏离收起基准（展开/收回动画中间帧或 explorer 稳定重置位置）：先清除裁剪区域，避免裁剪到动画中的任务栏。
                ClearRegionLocked(window.Handle, state, "窗口矩形偏离收起基准");

                if (state.StableTicks < StableTickCount)
                {
                    // 收起/展开动画中间帧（位置未稳定且未精确回到基准）：不采样、不裁剪。
                    continue;
                }

                // 稳定收起但位置不同于旧基准（explorer 稳定重置收起位置、尺寸/显示器/贴靠边变化后重新收起）：
                // 重新采集基准后再裁剪。
                var newBaseline = new TaskbarBaseline(
                    rect.Left,
                    rect.Top,
                    rect.Width,
                    rect.Height,
                    bounds.Monitor,
                    edge,
                    thickness);
                state.Baseline = newBaseline;
                TaskbarDiagnosticLog.Write(
                    $"重新采集任务栏窗口 0x{window.Handle.ToInt64():X} 基准：{FormatRect(rect)}（{DescribeWindowState(docked: true, edge, thickness)}）");
                if (state.WinKeyGraceTicks > 0)
                {
                    continue;
                }

                ApplyRegionLocked(window.Handle, state, rect, edge, thickness, "稳定收起（新基准）");
                continue;
            }

            // 基准未知：清除可能残留的旧裁剪区域，等待连续稳定收起后采集基准。
            ClearRegionLocked(window.Handle, state, "尚未采集收起基准");
            if (state.StableTicks < StableTickCount)
            {
                // 基准未知时需连续稳定收起后才采集基准并裁剪，避免采到动画中间帧。
                continue;
            }

            var collectedBaseline = new TaskbarBaseline(
                rect.Left,
                rect.Top,
                rect.Width,
                rect.Height,
                bounds.Monitor,
                edge,
                thickness);
            state.Baseline = collectedBaseline;
            TaskbarDiagnosticLog.Write(
                $"采集任务栏窗口 0x{window.Handle.ToInt64():X} 基准：{FormatRect(rect)}（{DescribeWindowState(docked: true, edge, thickness)}）");
            if (state.WinKeyGraceTicks > 0)
            {
                continue;
            }

            ApplyRegionLocked(window.Handle, state, rect, edge, thickness, "稳定收起");
        }
    }

    /// <summary>
    /// 处理展开状态（调用方必须持有 <see cref="_gate"/>）：清稳定计数与光标驻留；
    /// 若窗口当前已设置裁剪区域，立即清除以恢复完整显示交给 explorer（覆盖 Win 键、开始菜单、外壳滑出等展开场景）。
    /// </summary>
    /// <param name="handle">任务栏窗口句柄。</param>
    /// <param name="state">该窗口的隐藏状态。</param>
    /// <param name="rect">窗口当前矩形。</param>
    /// <param name="docked">窗口当前是否贴靠某条屏幕边缘。</param>
    /// <param name="edge">贴靠的屏幕边缘（未贴靠时为 <see cref="TaskbarEdge.None"/>）。</param>
    /// <param name="thickness">窗口当前在屏幕内的可见厚度（像素）。</param>
    private void HandleExpandedLocked(
        IntPtr handle,
        TaskbarWindowState state,
        in TaskbarRect rect,
        bool docked,
        TaskbarEdge edge,
        int thickness)
    {
        state.StableTicks = 0;
        state.EdgeDwellTicks = 0;
        if (!state.WasExpanded)
        {
            state.WasExpanded = true;
            TaskbarDiagnosticLog.Write(
                $"任务栏窗口 0x{handle.ToInt64():X} 进入展开状态（{DescribeWindowState(docked, edge, thickness)}，坐标 {FormatRect(rect)}，RegionApplied={state.RegionApplied}）");
        }

        if (state.RegionApplied)
        {
            ClearRegionLocked(handle, state, "explorer 展开任务栏");
        }
    }

    /// <summary>
    /// 为收起状态的任务栏窗口设置裁剪区域（调用方必须持有 <see cref="_gate"/>）：
    /// 先按窗口贴靠边与可见厚度计算「只裁掉窗口在屏幕内残留厚度」的区域；
    /// 若已裁剪且 explorer 仍保留同一区域则不做任何事，若区域缺失或被 explorer 重置则重新设置；
    /// 调用 <see cref="ITaskbarNative.SetTaskbarWindowRegion"/> 成功后记录裁剪状态，失败只写诊断日志供下一 tick 重试。
    /// </summary>
    /// <param name="handle">任务栏窗口句柄。</param>
    /// <param name="state">该窗口的隐藏状态。</param>
    /// <param name="rect">窗口当前矩形（仅用于诊断日志）。</param>
    /// <param name="edge">贴靠的屏幕边缘。</param>
    /// <param name="thickness">窗口当前在屏幕内的可见厚度（像素）。</param>
    /// <param name="reason">触发本次裁剪的原因（仅用于诊断日志）。</param>
    private void ApplyRegionLocked(
        IntPtr handle,
        TaskbarWindowState state,
        in TaskbarRect rect,
        TaskbarEdge edge,
        int thickness,
        string reason)
    {
        if (GetCollapsedWindowRegion(rect, edge, thickness) is not { } region)
        {
            ClearRegionLocked(handle, state, "无法计算裁剪区域");
            return;
        }

        if (state.RegionApplied && _native.IsTaskbarWindowRegionApplied(handle, region))
        {
            return;
        }

        if (!_native.SetTaskbarWindowRegion(handle, region))
        {
            TaskbarDiagnosticLog.Write($"设置任务栏窗口裁剪区域失败：0x{handle.ToInt64():X}，区域 {FormatRect(region)}，原因：{reason}");
            return;
        }

        var wasApplied = state.RegionApplied;
        state.RegionApplied = true;
        TaskbarDiagnosticLog.Write(
            $"已{(wasApplied ? "补设" : "设置")}任务栏窗口裁剪区域 0x{handle.ToInt64():X}（窗口 {FormatRect(rect)}，区域 {FormatRect(region)}，原因：{reason}）");
    }

    /// <summary>
    /// 清除由本插件为指定任务栏窗口设置的裁剪区域（调用方必须持有 <see cref="_gate"/>）：
    /// 若窗口当前未设置裁剪区域则不做任何事；调用 <see cref="ITaskbarNative.SetTaskbarWindowRegion"/>
    /// 传入 <see langword="null"/> 成功后清除裁剪记录，失败只写诊断日志供下一 tick 重试。
    /// </summary>
    /// <param name="handle">任务栏窗口句柄。</param>
    /// <param name="state">该窗口的隐藏状态。</param>
    /// <param name="reason">触发本次清除的原因（仅用于诊断日志）。</param>
    private void ClearRegionLocked(IntPtr handle, TaskbarWindowState state, string reason)
    {
        if (!state.RegionApplied)
        {
            return;
        }

        if (!_native.SetTaskbarWindowRegion(handle, null))
        {
            TaskbarDiagnosticLog.Write($"清除任务栏窗口裁剪区域失败：0x{handle.ToInt64():X}，原因：{reason}");
            return;
        }

        state.RegionApplied = false;
        TaskbarDiagnosticLog.Write($"已清除任务栏窗口裁剪区域 0x{handle.ToInt64():X}（原因：{reason}）");
    }

    /// <summary>
    /// 计算收起状态任务栏窗口的裁剪区域（窗口相对坐标）：只裁掉窗口落在屏幕内的残留厚度部分，
    /// 保留其余部分（位于屏幕外）不裁四周，避免切掉图标或底部运行标注。
    /// 底部：裁掉顶部 <paramref name="thickness"/>；顶部：裁掉底部；左侧：裁掉右侧；右侧：裁掉左侧。
    /// </summary>
    /// <param name="rect">窗口当前矩形（提供窗口宽高）。</param>
    /// <param name="edge">贴靠的屏幕边缘。</param>
    /// <param name="thickness">窗口当前在屏幕内的可见厚度（像素）。</param>
    /// <returns>窗口相对坐标的裁剪区域；无法裁剪时返回 <see langword="null"/>。</returns>
    private static TaskbarRect? GetCollapsedWindowRegion(in TaskbarRect rect, TaskbarEdge edge, int thickness)
    {
        if (rect.Width <= 0 || rect.Height <= 0 || thickness <= 0)
        {
            return null;
        }

        var region = edge switch
        {
            TaskbarEdge.Bottom => new TaskbarRect(0, thickness, rect.Width, rect.Height),
            TaskbarEdge.Top => new TaskbarRect(0, 0, rect.Width, rect.Height - thickness),
            TaskbarEdge.Left => new TaskbarRect(0, 0, rect.Width - thickness, rect.Height),
            TaskbarEdge.Right => new TaskbarRect(thickness, 0, rect.Width, rect.Height),
            _ => (TaskbarRect?)null,
        };

        return region is { } value && value.Width > 0 && value.Height > 0 ? region : null;
    }

    /// <summary>
    /// 判断窗口当前矩形是否精确等于基准采集时的收起矩形（Left/Top/Width/Height 完全相等）。
    /// 用于确认收起到达终点（或外部重置回基准）后立即裁剪；动画中间帧不会命中。
    /// </summary>
    /// <param name="rect">窗口当前矩形。</param>
    /// <param name="baseline">固定基准快照。</param>
    /// <returns>矩形完全等于基准收起矩形时返回 <see langword="true"/>。</returns>
    private static bool IsExactBaselineRect(in TaskbarRect rect, in TaskbarBaseline baseline)
    {
        return rect.Left == baseline.OriginalLeft
            && rect.Top == baseline.OriginalTop
            && rect.Width == baseline.WindowWidth
            && rect.Height == baseline.WindowHeight;
    }

    /// <summary>
    /// 格式化任务栏窗口状态描述（仅用于诊断日志）。
    /// </summary>
    /// <param name="docked">窗口是否贴靠屏幕边缘。</param>
    /// <param name="edge">贴靠的屏幕边缘。</param>
    /// <param name="thickness">可见厚度（像素）。</param>
    /// <returns>中文状态描述。</returns>
    private static string DescribeWindowState(bool docked, TaskbarEdge edge, int thickness)
    {
        return docked ? $"贴靠 {edge}，可见厚度 {thickness}px" : "未贴靠屏幕边缘";
    }

    /// <summary>
    /// 格式化窗口矩形（仅用于诊断日志）。
    /// </summary>
    /// <param name="rect">窗口矩形。</param>
    /// <returns>形如 <c>(0,862,1536,902) 1536x40</c> 的文本。</returns>
    private static string FormatRect(in TaskbarRect rect)
    {
        return $"({rect.Left},{rect.Top},{rect.Right},{rect.Bottom}) {rect.Width}x{rect.Height}";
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
    /// 清除所有由本插件设置的任务栏窗口裁剪区域，并移除对应窗口状态
    /// （调用方必须持有 <see cref="_gate"/>）。逐项尽力清除，不因单个失败中断其余恢复；
    /// 清除失败的窗口保留裁剪记录，便于后续再次清除或释放时重试。
    /// 返回首个异常供调用方决定抛出或记录。无裁剪记录时直接清空状态、不调用原生层。
    /// </summary>
    /// <returns>恢复过程中遇到的首个异常；全部成功或无裁剪记录时为 <see langword="null"/>。</returns>
    private Exception? RestoreAllAppliedRegionsLocked()
    {
        Exception? firstError = null;
        foreach (var (handle, state) in _windowStates.ToArray())
        {
            if (!state.RegionApplied)
            {
                _windowStates.Remove(handle);
                continue;
            }

            try
            {
                if (_native.SetTaskbarWindowRegion(handle, null))
                {
                    state.RegionApplied = false;
                    _windowStates.Remove(handle);
                }
                else
                {
                    TaskbarDiagnosticLog.Write($"清除任务栏窗口裁剪区域失败：0x{handle.ToInt64():X}");
                }
            }
            catch (Exception exception)
            {
                firstError ??= exception;
            }
        }

        return firstError;
    }

    /// <summary>
    /// 判断当前是否存在由本插件设置了裁剪区域的窗口（调用方必须持有 <see cref="_gate"/>）。
    /// </summary>
    /// <returns>至少一个窗口设置了裁剪区域时返回 <see langword="true"/>。</returns>
    private bool HasAppliedRegionLocked()
    {
        foreach (var state in _windowStates.Values)
        {
            if (state.RegionApplied)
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
    /// 判断光标是否位于任务栏对应屏幕边缘的贴边触区内：水平任务栏要求另一轴坐标落在显示器范围内，
    /// 垂直方向距离不超过 <paramref name="edgeTolerance"/> 像素（底部：<c>cursorY &gt;= monitor.Bottom - tolerance</c>；
    /// 顶部：<c>cursorY &lt; monitor.Top + tolerance</c>；左右同理）。
    /// </summary>
    /// <param name="cursorX">光标 X 坐标。</param>
    /// <param name="cursorY">光标 Y 坐标。</param>
    /// <param name="monitor">所属显示器完整矩形。</param>
    /// <param name="edge">任务栏贴靠的屏幕边缘。</param>
    /// <param name="edgeTolerance">贴边触区厚度（像素，至少 1）。</param>
    /// <returns>光标位于对应边缘的贴边触区内时返回 <see langword="true"/>。</returns>
    private static bool IsCursorAtEdge(int cursorX, int cursorY, in TaskbarRect monitor, TaskbarEdge edge, int edgeTolerance)
    {
        var tolerance = Math.Max(1, edgeTolerance);
        var withinHorizontal = cursorX >= monitor.Left && cursorX < monitor.Right;
        var withinVertical = cursorY >= monitor.Top && cursorY < monitor.Bottom;
        return edge switch
        {
            TaskbarEdge.Top => cursorY >= monitor.Top && cursorY < monitor.Top + tolerance && withinHorizontal,
            TaskbarEdge.Bottom => cursorY >= monitor.Bottom - tolerance && cursorY < monitor.Bottom && withinHorizontal,
            TaskbarEdge.Left => cursorX >= monitor.Left && cursorX < monitor.Left + tolerance && withinVertical,
            TaskbarEdge.Right => cursorX >= monitor.Right - tolerance && cursorX < monitor.Right && withinVertical,
            _ => false,
        };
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
                    TaskbarDiagnosticLog.Write($"后台轮询异常：{exception.Message}");
                }
            }
        }
        catch (Exception exception)
        {
            TaskbarDiagnosticLog.Write($"监视线程异常退出：{exception.Message}");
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
            TaskbarDiagnosticLog.Write($"等待监视线程退出异常：{exception.Message}");
        }

        if (joined)
        {
            stopSignal?.Dispose();
        }
        else
        {
            // 超时未退出：线程已收到停止信号且受 _disposed/_hiddenMode 保护不会越过锁继续操作窗口。
            TaskbarDiagnosticLog.Write("监视线程未在超时内退出，已请求停止。");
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
    /// 基准一旦固定，后续 tick 不覆盖，仅在句柄消失、宽高/显示器/贴靠边变化，或稳定收起到新位置时更新。
    /// </summary>
    /// <param name="OriginalLeft">基准原位置左边界。</param>
    /// <param name="OriginalTop">基准原位置上边界。</param>
    /// <param name="WindowWidth">基准采集时的窗口宽度。</param>
    /// <param name="WindowHeight">基准采集时的窗口高度。</param>
    /// <param name="Monitor">基准采集时的所属显示器矩形（<c>rcMonitor</c>）。</param>
    /// <param name="Edge">基准采集时的贴靠边。</param>
    /// <param name="OriginalThickness">基准采集时的可见厚度（用于确定贴边触区）。</param>
    private readonly record struct TaskbarBaseline(
        int OriginalLeft,
        int OriginalTop,
        int WindowWidth,
        int WindowHeight,
        TaskbarRect Monitor,
        TaskbarEdge Edge,
        int OriginalThickness);

    /// <summary>
    /// 单个任务栏窗口的隐藏状态：固定基准快照、稳定性追踪、光标贴边驻留计数、Win 键宽限与裁剪记录。
    /// </summary>
    private sealed class TaskbarWindowState
    {
        /// <summary>稳定收起时采集的固定基准快照；未采集或已失效时为 <see langword="null"/>。</summary>
        public TaskbarBaseline? Baseline { get; set; }

        /// <summary>上一次观察到的窗口矩形。</summary>
        public TaskbarRect LastRect { get; set; }

        /// <summary>是否已观察到过窗口矩形。</summary>
        public bool HasLastRect { get; set; }

        /// <summary>窗口矩形连续保持不变的 tick 计数（达到 <see cref="StableTickCount"/> 视为稳定）。</summary>
        public int StableTicks { get; set; }

        /// <summary>光标在任务栏所在屏幕边缘连续停留的 tick 数。</summary>
        public int EdgeDwellTicks { get; set; }

        /// <summary>Win 键按下后剩余保持完整显示的宽限 tick 数。</summary>
        public int WinKeyGraceTicks { get; set; }

        /// <summary>上一次处理时窗口是否处于展开状态（仅用于诊断日志去重）。</summary>
        public bool WasExpanded { get; set; }

        /// <summary>窗口当前是否由本插件设置了裁剪区域（<c>SetWindowRgn</c> 成功且尚未清除）。</summary>
        public bool RegionApplied { get; set; }
    }
}
