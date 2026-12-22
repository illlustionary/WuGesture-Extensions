// SPDX-License-Identifier: AGPL-3.0-only

using System.Diagnostics;

namespace WuGesture.Extensions.TaskbarControl;

/// <summary>
/// 任务栏控制核心逻辑：隐藏、显示与切换主任务栏及所有副任务栏，并在释放时恢复由本实例隐藏的任务栏。
/// 所有公开操作经内部锁串行化，可安全地在宿主手势线程与扩展页线程之间并发调用。
/// </summary>
internal sealed class TaskbarController : IDisposable
{
    /// <summary>
    /// 找不到任何任务栏窗口时返回的错误消息。
    /// </summary>
    internal const string NoTaskbarWindowMessage = "未找到任务栏窗口";

    private const string DisposedMessage = "任务栏控制已释放，请重新加载扩展";

    private readonly ITaskbarNative _native;
    private readonly object _gate = new();
    private bool _hiddenByUs;
    private bool _disposed;

    /// <summary>
    /// 使用默认 Win32 实现创建控制器。构造本身不访问系统窗口，首次执行动作时才实时枚举任务栏。
    /// </summary>
    public TaskbarController()
        : this(new Win32TaskbarNative())
    {
    }

    /// <summary>
    /// 使用指定原生实现创建控制器（供单元测试注入假实现）。
    /// </summary>
    /// <param name="native">任务栏窗口原生操作实现。</param>
    internal TaskbarController(ITaskbarNative native)
    {
        ArgumentNullException.ThrowIfNull(native);
        _native = native;
    }

    /// <summary>
    /// 隐藏主任务栏与所有副任务栏。对已隐藏的任务栏重复调用同样成功；找不到任务栏窗口时返回失败。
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

            return HideCore(_native.FindTaskbarWindows());
        }
    }

    /// <summary>
    /// 显示主任务栏与所有副任务栏。任务栏本就可见时重复调用同样成功；找不到任务栏窗口时返回失败。
    /// </summary>
    /// <returns>操作结果；成功时 <see cref="TaskbarOperationResult.Success"/> 为 <see langword="true"/>。</returns>
    public TaskbarOperationResult Show()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return TaskbarOperationResult.Fail(DisposedMessage);
            }

            return ShowCore(_native.FindTaskbarWindows());
        }
    }

    /// <summary>
    /// 切换任务栏：主任务栏可见时隐藏全部任务栏窗口，主任务栏不可见时显示全部任务栏窗口。
    /// 主任务栏窗口不存在时退化为「任一任务栏窗口可见则隐藏，否则显示」。
    /// </summary>
    /// <returns>操作结果；找不到任务栏窗口时返回失败。</returns>
    public TaskbarOperationResult Toggle()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return TaskbarOperationResult.Fail(DisposedMessage);
            }

            var windows = _native.FindTaskbarWindows();
            if (windows.Count == 0)
            {
                return TaskbarOperationResult.Fail(NoTaskbarWindowMessage);
            }

            // 优先按主任务栏的可见性判断目标状态；主任务栏缺失时退化为任一任务栏窗口可见。
            var shouldHide = TryGetPrimaryVisibility(windows) ?? AnyWindowVisible(windows);
            return shouldHide ? HideCore(windows) : ShowCore(windows);
        }
    }

    /// <summary>
    /// 释放控制器：仅当任务栏由本实例隐藏过时恢复显示，且只恢复一次；可重复调用，不抛异常。
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (!_hiddenByUs)
            {
                return;
            }

            // 先清除标记再恢复，保证即使恢复失败也只尝试一次。
            _hiddenByUs = false;
            RestoreHiddenTaskbar();
        }

        GC.SuppressFinalize(this);
    }

    private TaskbarOperationResult HideCore(IReadOnlyList<TaskbarWindow> windows)
    {
        if (windows.Count == 0)
        {
            return TaskbarOperationResult.Fail(NoTaskbarWindowMessage);
        }

        foreach (var window in windows)
        {
            _native.HideWindow(window.Handle);
        }

        // 只要确认存在任务栏窗口，就视为本实例接管了隐藏状态，释放时由本实例负责恢复。
        _hiddenByUs = true;
        return TaskbarOperationResult.Ok;
    }

    private TaskbarOperationResult ShowCore(IReadOnlyList<TaskbarWindow> windows)
    {
        if (windows.Count == 0)
        {
            // 保留 _hiddenByUs：若任务栏由本实例隐藏后窗口暂时消失（如 explorer 重启中），
            // 仍由 Dispose 在窗口重新出现后尝试恢复。
            return TaskbarOperationResult.Fail(NoTaskbarWindowMessage);
        }

        foreach (var window in windows)
        {
            _native.ShowWindow(window.Handle);
        }

        _hiddenByUs = false;
        return TaskbarOperationResult.Ok;
    }

    private void RestoreHiddenTaskbar()
    {
        try
        {
            var windows = _native.FindTaskbarWindows();
            if (windows.Count == 0)
            {
                Debug.WriteLine("[TaskbarControl] 释放时未找到任务栏窗口，跳过恢复。");
                return;
            }

            foreach (var window in windows)
            {
                _native.ShowWindow(window.Handle);
            }
        }
        catch (Exception exception)
        {
            // 释放路径不允许异常外泄：恢复失败只记录调试日志，不阻断宿主卸载扩展。
            Debug.WriteLine($"[TaskbarControl] 释放时恢复任务栏失败：{exception.Message}");
        }
    }

    private bool? TryGetPrimaryVisibility(IReadOnlyList<TaskbarWindow> windows)
    {
        foreach (var window in windows)
        {
            if (window.IsPrimary)
            {
                return _native.IsVisible(window.Handle);
            }
        }

        return null;
    }

    private bool AnyWindowVisible(IReadOnlyList<TaskbarWindow> windows)
    {
        foreach (var window in windows)
        {
            if (_native.IsVisible(window.Handle))
            {
                return true;
            }
        }

        return false;
    }
}
