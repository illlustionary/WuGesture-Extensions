// SPDX-License-Identifier: AGPL-3.0-only

using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace WuGesture.Extensions.TaskbarControl;

/// <summary>
/// 任务栏控制核心逻辑：面向 Windows 10 的「常驻隐藏模式」。
/// 前提是系统已开启任务栏自动隐藏；进入隐藏模式后启动轻量后台监视线程，
/// 周期性实时枚举主/副任务栏窗口，仅对处于自动隐藏「收起」状态的任务栏用窗口区域向内裁剪 2px
/// 消除残留边线/白条；当 Win 键、开始菜单或外壳将任务栏滑出（展开）时清除裁剪区域恢复完整显示，
/// 之后再次收起时重新裁剪。退出隐藏模式或释放时停止监视线程并清除全部裁剪区域恢复任务栏。
/// 所有状态由同一把锁保护；不注入 DLL、不安装钩子、不修改注册表/系统设置、不联网、不需要管理员权限。
/// </summary>
internal sealed class TaskbarController : IDisposable
{
    /// <summary>
    /// 系统未开启任务栏自动隐藏时的错误消息（含用户可操作的中文指引）。
    /// </summary>
    internal const string AutoHideDisabledMessage =
        "未开启 Windows 任务栏自动隐藏：请先在 设置 → 个性化 → 任务栏 中开启“自动隐藏任务栏”后再试";

    private const string DisposedMessage = "任务栏控制已释放，请重新加载扩展";
    private const int DefaultPollIntervalMs = 30;
    private const int MonitorJoinTimeoutMs = 1000;
    private const string MonitorThreadName = "TaskbarControl.Monitor";

    private readonly ITaskbarNative _native;
    private readonly int _pollIntervalMs;
    private readonly object _gate = new();
    private readonly HashSet<IntPtr> _clippedHandles = [];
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
    /// <param name="pollIntervalMs">后台监视线程轮询间隔（毫秒），默认 30ms。</param>
    internal TaskbarController(ITaskbarNative native, int pollIntervalMs = DefaultPollIntervalMs)
    {
        ArgumentNullException.ThrowIfNull(native);
        ArgumentOutOfRangeException.ThrowIfLessThan(pollIntervalMs, 1);
        _native = native;
        _pollIntervalMs = pollIntervalMs;
    }

    /// <summary>
    /// 进入任务栏隐藏模式：要求系统已开启任务栏自动隐藏；进入后立即同步裁剪一次收起状态的任务栏，
    /// 并启动后台监视线程持续处理展开/收起与 explorer 重启带来的窗口变化。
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
                // 进入后立即同步执行一次裁剪/更新，不等待后台线程首次轮询。
                ApplyHiddenTickLocked();
                StartMonitorLocked();
            }
            catch
            {
                // 进入失败时回滚隐藏模式并尽力恢复已设置的裁剪区域，异常原样向上传播。
                _hiddenMode = false;
                var restoreError = RestoreAllTaskbarsLocked();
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
    /// 退出任务栏隐藏模式并停止后台监视线程；清除所有已找到任务栏窗口与所有已裁剪句柄的窗口区域，
    /// 恢复任务栏完整显示。未处于隐藏模式时同样成功且幂等；无任务栏窗口时也成功。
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
            restoreError = RestoreAllTaskbarsLocked();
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
    /// 清除所有裁剪区域恢复任务栏完整显示（内部异常只写调试日志）；之后动作一律失败。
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
            shouldRestore = _hiddenMode || _clippedHandles.Count > 0;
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
                    var restoreError = RestoreAllTaskbarsLocked();
                    if (restoreError is not null)
                    {
                        Debug.WriteLine($"[TaskbarControl] 释放时恢复任务栏失败：{restoreError.Message}");
                    }
                }
                catch (Exception exception)
                {
                    _clippedHandles.Clear();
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
    /// 实时枚举全部任务栏窗口，清理已消失句柄，对收起窗口裁剪、对展开窗口清除裁剪。
    /// </summary>
    private void ApplyHiddenTickLocked()
    {
        var windows = _native.FindTaskbarWindows();

        if (_clippedHandles.Count > 0)
        {
            // explorer 重启后旧句柄消失：清理集合中不再存在的句柄，避免句柄复用误操作。
            var liveHandles = new HashSet<IntPtr>();
            foreach (var window in windows)
            {
                liveHandles.Add(window.Handle);
            }

            _clippedHandles.RemoveWhere(handle => !liveHandles.Contains(handle));
        }

        foreach (var window in windows)
        {
            if (!_native.IsTaskbarCollapsed(window.Handle))
            {
                // 展开（Win 键/开始菜单/外壳滑出）：曾在裁剪集合中则清除裁剪并移出集合，完整显示。
                if (_clippedHandles.Remove(window.Handle))
                {
                    _native.RestoreTaskbar(window.Handle);
                }

                continue;
            }

            // 收起且已裁剪过：避免每 tick 重复设置窗口区域。
            if (_clippedHandles.Contains(window.Handle))
            {
                continue;
            }

            if (_native.ClipTaskbar(window.Handle))
            {
                _clippedHandles.Add(window.Handle);
            }
        }
    }

    /// <summary>
    /// 清除所有已找到任务栏窗口与所有已裁剪句柄的窗口区域并清空集合（调用方必须持有 <see cref="_gate"/>）。
    /// 逐项尽力恢复，不因单个失败中断其余恢复；返回首个异常供调用方决定抛出或记录。
    /// </summary>
    private Exception? RestoreAllTaskbarsLocked()
    {
        Exception? firstError = null;
        var restored = new HashSet<IntPtr>();

        IReadOnlyList<TaskbarWindow> windows;
        try
        {
            windows = _native.FindTaskbarWindows();
        }
        catch (Exception exception)
        {
            firstError = exception;
            windows = [];
        }

        foreach (var window in windows)
        {
            restored.Add(window.Handle);
            try
            {
                _native.RestoreTaskbar(window.Handle);
            }
            catch (Exception exception)
            {
                firstError ??= exception;
            }
        }

        foreach (var handle in _clippedHandles)
        {
            if (restored.Contains(handle))
            {
                continue;
            }

            try
            {
                _native.RestoreTaskbar(handle);
            }
            catch (Exception exception)
            {
                firstError ??= exception;
            }
        }

        _clippedHandles.Clear();
        return firstError;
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
            // 超时未退出：线程已收到停止信号且受 _disposed/_hiddenMode 保护不会越过锁继续裁剪。
            Debug.WriteLine("[TaskbarControl] 监视线程未在超时内退出，已请求停止。");
        }
    }
}
