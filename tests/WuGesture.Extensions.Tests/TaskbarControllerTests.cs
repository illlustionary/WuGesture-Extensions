// SPDX-License-Identifier: AGPL-3.0-only

using WuGesture.Extensibility;
using WuGesture.Extensions.TaskbarControl;
using Xunit;

namespace WuGesture.Extensions.Tests;

/// <summary>
/// 任务栏控制插件的单元测试：用假的 <see cref="ITaskbarNative"/> 模拟主/副任务栏窗口的收起/展开状态与
/// 系统自动隐藏开关，覆盖隐藏模式的进入条件与幂等性、窗口区域裁剪/恢复、展开/收起切换、explorer 重启后的
/// 新句柄发现与旧句柄清理、后台轮询线程、释放恢复与动作层失败传播。
/// </summary>
public sealed class TaskbarControllerTests
{
    private static readonly string[] ExpectedActionIds = ["hide", "show", "toggle"];
    private static readonly string[] ExpectedActionDisplayNames = ["隐藏任务栏", "显示任务栏", "切换任务栏"];

    // 确定性测试使用足够大的轮询间隔，仅通过 RefreshForTest 驱动刷新，避免后台线程造成竞态。
    private const int LongPollIntervalMs = 60_000;

    // 后台轮询相关测试使用短间隔，通过 SpinWait 等待条件满足，不依赖固定长睡眠。
    private const int ShortPollIntervalMs = 10;

    [Fact]
    public void HideWhenAutoHideDisabledFailsWithGuidanceAndClipsNothing()
    {
        var native = new FakeTaskbarNative { AutoHideEnabled = false };
        native.AddWindow(isPrimary: true, collapsed: true);
        native.AddWindow(isPrimary: false, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);

        var result = controller.Hide();

        Assert.False(result.Success);
        var error = Assert.IsType<string>(result.Error);
        Assert.Contains("自动隐藏", error, StringComparison.Ordinal);
        Assert.Empty(native.ClipCalls);
        Assert.Empty(native.RestoreCalls);

        // 未进入隐藏模式：同步刷新不做任何裁剪。
        controller.RefreshForTest();
        Assert.Empty(native.ClipCalls);
    }

    [Fact]
    public void ToggleWhenAutoHideDisabledFailsWithGuidanceAndClipsNothing()
    {
        var native = new FakeTaskbarNative { AutoHideEnabled = false };
        native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);

        var result = controller.Toggle();

        Assert.False(result.Success);
        var error = Assert.IsType<string>(result.Error);
        Assert.Contains("自动隐藏", error, StringComparison.Ordinal);
        Assert.Empty(native.ClipCalls);
        Assert.Empty(native.RestoreCalls);
    }

    [Fact]
    public void HideClipsOnlyCollapsedTaskbarsAndIsIdempotent()
    {
        var native = new FakeTaskbarNative();
        var collapsedPrimary = native.AddWindow(isPrimary: true, collapsed: true);
        var collapsedSecondary = native.AddWindow(isPrimary: false, collapsed: true);
        var expandedSecondary = native.AddWindow(isPrimary: false, collapsed: false);
        using var controller = new TaskbarController(native, LongPollIntervalMs);

        var first = controller.Hide();
        var second = controller.Hide();

        Assert.True(first.Success);
        Assert.Null(first.Error);
        Assert.True(second.Success);
        Assert.Null(second.Error);
        Assert.Equal(
            new[] { collapsedPrimary, collapsedSecondary }.OrderBy(handle => handle.ToInt64()).ToArray(),
            native.ClipCalls.OrderBy(handle => handle.ToInt64()).ToArray());
        Assert.DoesNotContain(expandedSecondary, native.ClipCalls);
        Assert.Empty(native.RestoreCalls);
    }

    [Fact]
    public void RefreshRestoresExpandedTaskbarAndReclipsWhenCollapsedAgain()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        var secondary = native.AddWindow(isPrimary: false, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);

        native.SetCollapsed(primary, false);
        native.SetCollapsed(secondary, false);
        controller.RefreshForTest();

        Assert.Equal(
            new[] { primary, secondary }.OrderBy(handle => handle.ToInt64()).ToArray(),
            native.RestoreCalls.OrderBy(handle => handle.ToInt64()).ToArray());
        Assert.Equal(1, native.ClipCalls.Count(handle => handle == primary));

        native.SetCollapsed(primary, true);
        controller.RefreshForTest();

        Assert.Equal(2, native.ClipCalls.Count(handle => handle == primary));
        Assert.Equal(1, native.ClipCalls.Count(handle => handle == secondary));
    }

    [Fact]
    public void RefreshDiscoversNewHandlesAfterExplorerRestart()
    {
        var native = new FakeTaskbarNative();
        var oldPrimary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);
        Assert.Contains(oldPrimary, native.ClipCalls);

        // 模拟 explorer 重启：旧任务栏窗口消失，新的主/副任务栏窗口以新句柄出现且处于收起状态。
        native.RemoveAllWindows();
        var newPrimary = native.AddWindow(isPrimary: true, collapsed: true);
        var newSecondary = native.AddWindow(isPrimary: false, collapsed: true);
        controller.RefreshForTest();

        Assert.Contains(newPrimary, native.ClipCalls);
        Assert.Contains(newSecondary, native.ClipCalls);
        Assert.Empty(native.RestoreCalls);
    }

    [Fact]
    public void RefreshPrunesVanishedHandleSoReusedExpandedHandleIsNotRestored()
    {
        var native = new FakeTaskbarNative();
        var oldHandle = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);
        Assert.Single(native.ClipCalls);

        // 窗口消失后先刷新一次，清理集合中不再存在的句柄。
        native.RemoveAllWindows();
        controller.RefreshForTest();

        // 若旧句柄仍留在裁剪集合，下面复用了旧句柄的展开窗口会误触发 RestoreTaskbar。
        native.AddWindowWithHandle(oldHandle, isPrimary: true, collapsed: false);
        controller.RefreshForTest();

        Assert.Empty(native.RestoreCalls);
        Assert.Single(native.ClipCalls);
    }

    [Fact]
    public void ShowRestoresAllTaskbarsClearsClippedSetAndIsIdempotent()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        var secondary = native.AddWindow(isPrimary: false, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);

        var first = controller.Show();
        var second = controller.Show();

        Assert.True(first.Success);
        Assert.Null(first.Error);
        Assert.True(second.Success);
        Assert.Null(second.Error);
        Assert.Contains(primary, native.RestoreCalls);
        Assert.Contains(secondary, native.RestoreCalls);

        // 退出隐藏模式后状态变化不再触发裁剪/恢复。
        var restoreCount = native.RestoreCalls.Length;
        native.SetCollapsed(secondary, false);
        controller.RefreshForTest();
        Assert.Equal(restoreCount, native.RestoreCalls.Length);
        Assert.Equal(1, native.ClipCalls.Count(handle => handle == primary));
    }

    [Fact]
    public void ShowWhenNotHiddenAndWithoutWindowsSucceeds()
    {
        var native = new FakeTaskbarNative();
        using var controller = new TaskbarController(native, LongPollIntervalMs);

        var result = controller.Show();

        Assert.True(result.Success);
        Assert.Null(result.Error);
        Assert.Empty(native.ClipCalls);
        Assert.Empty(native.RestoreCalls);
    }

    [Fact]
    public void ShowStopsBackgroundMonitor()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, ShortPollIntervalMs);
        Assert.True(controller.Hide().Success);

        var show = controller.Show();
        Assert.True(show.Success);

        var clipCountAfterShow = native.ClipCalls.Length;
        var restoreCountAfterShow = native.RestoreCalls.Length;

        // 监视已停止：等待数个轮询间隔后再改变状态，不应再出现裁剪/恢复调用。
        native.SetCollapsed(primary, false);
        Thread.Sleep(80);
        native.SetCollapsed(primary, true);
        Thread.Sleep(80);

        Assert.Equal(clipCountAfterShow, native.ClipCalls.Length);
        Assert.Equal(restoreCountAfterShow, native.RestoreCalls.Length);
    }

    [Fact]
    public void ToggleSwitchesBetweenHiddenModeAndNormalMode()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);

        // 正常模式 → 隐藏模式。
        var enter = controller.Toggle();
        Assert.True(enter.Success);
        Assert.Equal(1, native.ClipCalls.Count(handle => handle == primary));

        // 隐藏模式 → 显示并退出隐藏模式。
        var exit = controller.Toggle();
        Assert.True(exit.Success);
        Assert.Contains(primary, native.RestoreCalls);

        native.SetCollapsed(primary, false);
        controller.RefreshForTest();
        Assert.DoesNotContain(primary, native.RestoreCalls.Skip(1));

        // 正常模式再次切换 → 重新进入隐藏模式并重新裁剪。
        native.SetCollapsed(primary, true);
        var reenter = controller.Toggle();
        Assert.True(reenter.Success);
        Assert.Equal(2, native.ClipCalls.Count(handle => handle == primary));
    }

    [Fact]
    public void DisposeInHiddenModeRestoresTaskbarsStopsMonitorAndRejectsActions()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        var secondary = native.AddWindow(isPrimary: false, collapsed: true);
        var controller = new TaskbarController(native, ShortPollIntervalMs);
        Assert.True(controller.Hide().Success);

        var firstDispose = Record.Exception(controller.Dispose);
        Assert.Null(firstDispose);
        Assert.Contains(primary, native.RestoreCalls);
        Assert.Contains(secondary, native.RestoreCalls);

        // 可重复调用且不抛异常。
        Assert.Null(Record.Exception(controller.Dispose));

        // 释放后状态变化不再裁剪或恢复。
        var clipCount = native.ClipCalls.Length;
        var restoreCount = native.RestoreCalls.Length;
        native.SetCollapsed(primary, false);
        Thread.Sleep(80);
        Assert.Equal(clipCount, native.ClipCalls.Length);
        Assert.Equal(restoreCount, native.RestoreCalls.Length);

        var hide = controller.Hide();
        var show = controller.Show();
        var toggle = controller.Toggle();
        foreach (var result in new[] { hide, show, toggle })
        {
            Assert.False(result.Success);
            Assert.NotNull(result.Error);
        }
    }

    [Fact]
    public void DisposeWhenRestoreThrowsSwallowsExceptionAndIsIdempotent()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);
        native.RestoreException = new InvalidOperationException("恢复失败");

        var exception = Record.Exception(controller.Dispose);

        Assert.Null(exception);
        Assert.Contains(primary, native.RestoreCalls);

        // 再次释放不重复尝试恢复，也不抛异常。
        Assert.Null(Record.Exception(controller.Dispose));
        Assert.Single(native.RestoreCalls);
    }

    [Fact]
    public void DisposeWithoutHideDoesNotEnumerateOrRestore()
    {
        var native = new FakeTaskbarNative();
        native.AddWindow(isPrimary: true, collapsed: true);
        var controller = new TaskbarController(native, LongPollIntervalMs);

        var exception = Record.Exception(controller.Dispose);

        Assert.Null(exception);
        Assert.Equal(0, native.EnumerateCalls);
        Assert.Empty(native.ClipCalls);
        Assert.Empty(native.RestoreCalls);
    }

    [Fact]
    public void HideWithoutWindowSucceedsAndClipsWindowThatAppearsLater()
    {
        var native = new FakeTaskbarNative();
        using var controller = new TaskbarController(native, LongPollIntervalMs);

        var hide = controller.Hide();

        Assert.True(hide.Success);
        Assert.Empty(native.ClipCalls);

        var lateWindow = native.AddWindow(isPrimary: true, collapsed: true);
        controller.RefreshForTest();
        Assert.Contains(lateWindow, native.ClipCalls);
    }

    [Fact]
    public void BackgroundMonitorSyncsStateChangesAtShortInterval()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, ShortPollIntervalMs);
        Assert.True(controller.Hide().Success);
        Assert.Contains(primary, native.ClipCalls);

        // 展开（Win 键/开始菜单唤出）：后台线程自动清除裁剪。
        native.SetCollapsed(primary, false);
        WaitUntil(() => native.RestoreCalls.Contains(primary));

        // 再次收起：后台线程重新裁剪。
        native.SetCollapsed(primary, true);
        WaitUntil(() => native.ClipCalls.Count(handle => handle == primary) >= 2);

        // explorer 重启出现新句柄：后台线程自动发现并裁剪。
        native.RemoveAllWindows();
        var restarted = native.AddWindow(isPrimary: false, collapsed: true);
        WaitUntil(() => native.ClipCalls.Contains(restarted));

        Assert.True(controller.Show().Success);
    }

    [Fact]
    public void GetActionsExposesStableIdsDisplayNamesAndChineseDescriptions()
    {
        var native = new FakeTaskbarNative();
        using var extension = new TaskbarExtension(new TaskbarController(native, LongPollIntervalMs));

        var actions = extension.GetActions().ToArray();
        var descriptions = actions.ToDictionary(action => action.Id, action => action.Description);

        Assert.Equal(ExpectedActionIds, actions.Select(action => action.Id).ToArray());
        Assert.Equal(ExpectedActionDisplayNames, actions.Select(action => action.DisplayName).ToArray());
        Assert.All(actions, action => Assert.False(string.IsNullOrWhiteSpace(action.Description)));

        var hideDescription = Assert.IsType<string>(descriptions["hide"]);
        var showDescription = Assert.IsType<string>(descriptions["show"]);
        var toggleDescription = Assert.IsType<string>(descriptions["toggle"]);
        Assert.Contains("自动隐藏", hideDescription, StringComparison.Ordinal);
        Assert.Contains("Win 键", hideDescription, StringComparison.Ordinal);
        Assert.Contains("隐藏模式", showDescription, StringComparison.Ordinal);
        Assert.Contains("自动隐藏", toggleDescription, StringComparison.Ordinal);
    }

    [Fact]
    public void HideActionWithZeroTargetWindowEntersHiddenModeAndClipsOnlyCollapsedTaskbar()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        var expandedSecondary = native.AddWindow(isPrimary: false, collapsed: false);
        using var extension = new TaskbarExtension(new TaskbarController(native, LongPollIntervalMs));
        var hideAction = extension.GetActions().Single(action => action.Id == "hide");
        var context = new ExtensionActionContext
        {
            TargetWindow = IntPtr.Zero,
        };

        // 成功路径正常返回、不抛异常；TargetWindow 为 0 时同样正常进入隐藏模式。
        var exception = Record.Exception(() => hideAction.Execute(context));

        Assert.Null(exception);
        Assert.Contains(primary, native.ClipCalls);
        Assert.DoesNotContain(expandedSecondary, native.ClipCalls);
    }

    [Fact]
    public void ShowAndToggleActionsSucceedWithoutThrowing()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var extension = new TaskbarExtension(new TaskbarController(native, LongPollIntervalMs));
        var actions = extension.GetActions().ToDictionary(action => action.Id);
        var context = new ExtensionActionContext { TargetWindow = IntPtr.Zero };

        Assert.Null(Record.Exception(() => actions["show"].Execute(context)));
        Assert.Null(Record.Exception(() => actions["toggle"].Execute(context)));
        Assert.Contains(primary, native.ClipCalls);

        Assert.Null(Record.Exception(() => actions["toggle"].Execute(context)));
        Assert.Contains(primary, native.RestoreCalls);
    }

    [Fact]
    public void HideAndToggleActionsWhenAutoHideDisabledThrowInvalidOperationExceptionWithMessage()
    {
        var native = new FakeTaskbarNative { AutoHideEnabled = false };
        native.AddWindow(isPrimary: true, collapsed: true);
        using var extension = new TaskbarExtension(new TaskbarController(native, LongPollIntervalMs));
        var actions = extension.GetActions().ToDictionary(action => action.Id);
        var context = new ExtensionActionContext { TargetWindow = IntPtr.Zero };

        var hideException = Assert.Throws<InvalidOperationException>(() => actions["hide"].Execute(context));
        var toggleException = Assert.Throws<InvalidOperationException>(() => actions["toggle"].Execute(context));

        Assert.Contains("自动隐藏", hideException.Message, StringComparison.Ordinal);
        Assert.Contains("自动隐藏", toggleException.Message, StringComparison.Ordinal);
        Assert.Empty(native.ClipCalls);
    }

    [Fact]
    public void ActionsAfterDisposeThrowInvalidOperationExceptionWithDisposedMessage()
    {
        var native = new FakeTaskbarNative();
        using var extension = new TaskbarExtension(new TaskbarController(native, LongPollIntervalMs));
        extension.Dispose();
        var context = new ExtensionActionContext { TargetWindow = IntPtr.Zero };

        foreach (var action in extension.GetActions())
        {
            var exception = Assert.Throws<InvalidOperationException>(() => action.Execute(context));

            Assert.Contains("已释放", exception.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ActionWhenEnumerationThrowsPropagatesSameException()
    {
        var expected = new InvalidOperationException("枚举失败");
        var native = new FakeTaskbarNative { EnumerationException = expected };
        using var extension = new TaskbarExtension(new TaskbarController(native, LongPollIntervalMs));
        var hideAction = extension.GetActions().Single(action => action.Id == "hide");
        var context = new ExtensionActionContext
        {
            TargetWindow = IntPtr.Zero,
        };

        var exception = Assert.Throws<InvalidOperationException>(() => hideAction.Execute(context));

        Assert.Same(expected, exception);
    }

    [Fact]
    public void ActionWhenNativeThrowsCustomExceptionPropagatesSameException()
    {
        var expected = new FakeNativeException("原生调用失败");
        var native = new FakeTaskbarNative
        {
            EnumerationException = expected,
        };
        using var extension = new TaskbarExtension(new TaskbarController(native, LongPollIntervalMs));
        var showAction = extension.GetActions().Single(action => action.Id == "show");
        var context = new ExtensionActionContext
        {
            TargetWindow = IntPtr.Zero,
        };

        var exception = Assert.Throws<FakeNativeException>(() => showAction.Execute(context));

        // 异常原样传播，由宿主捕获并转换为失败结果。
        Assert.Same(expected, exception);
    }

    [Fact]
    public void DisposeExtensionAfterHideRestoresTaskbar()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        var extension = new TaskbarExtension(new TaskbarController(native, LongPollIntervalMs));
        var hideAction = extension.GetActions().Single(action => action.Id == "hide");
        hideAction.Execute(new ExtensionActionContext());
        Assert.Contains(primary, native.ClipCalls);

        extension.Dispose();
        extension.Dispose();

        Assert.Contains(primary, native.RestoreCalls);
    }

    [Fact]
    public void DefaultConstructorExposesEntryContractAndThreeActions()
    {
        // 宿主通过反射要求公共无参构造函数；构造与未隐藏时的释放都不应访问真实任务栏窗口。
        using var extension = new TaskbarExtension();

        Assert.NotNull(typeof(TaskbarExtension).GetConstructor(Type.EmptyTypes));
        Assert.True(typeof(IWuGestureExtension).IsAssignableFrom(typeof(TaskbarExtension)));
        Assert.True(typeof(IDisposable).IsAssignableFrom(typeof(TaskbarExtension)));
        Assert.Equal(ExpectedActionIds, extension.GetActions().Select(action => action.Id).ToArray());
    }

    private static void WaitUntil(Func<bool> condition, int timeoutMs = 2000)
    {
        Assert.True(SpinWait.SpinUntil(condition, timeoutMs), $"条件在 {timeoutMs}ms 内未满足。");
    }

    /// <summary>
    /// 用于验证原生实现抛出的自定义异常会原样传播到宿主。
    /// </summary>
    private sealed class FakeNativeException : Exception
    {
        public FakeNativeException()
        {
        }

        public FakeNativeException(string message)
            : base(message)
        {
        }

        public FakeNativeException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }

    /// <summary>
    /// 假的任务栏原生实现：线程安全地在内存中维护主/副任务栏窗口及其收起状态、自动隐藏开关，
    /// 并记录裁剪/恢复调用序列，模拟后台线程与同步刷新并发访问。
    /// </summary>
    private sealed class FakeTaskbarNative : ITaskbarNative
    {
        private readonly object _sync = new();
        private readonly List<FakeWindow> _windows = [];
        private readonly List<IntPtr> _clipCalls = [];
        private readonly List<IntPtr> _restoreCalls = [];
        private int _nextHandle = 1;
        private int _enumerateCalls;
        private bool _autoHideEnabled = true;
        private Exception? _enumerationException;
        private Exception? _restoreException;

        public bool AutoHideEnabled
        {
            get
            {
                lock (_sync)
                {
                    return _autoHideEnabled;
                }
            }

            set
            {
                lock (_sync)
                {
                    _autoHideEnabled = value;
                }
            }
        }

        public Exception? EnumerationException
        {
            get
            {
                lock (_sync)
                {
                    return _enumerationException;
                }
            }

            set
            {
                lock (_sync)
                {
                    _enumerationException = value;
                }
            }
        }

        public Exception? RestoreException
        {
            get
            {
                lock (_sync)
                {
                    return _restoreException;
                }
            }

            set
            {
                lock (_sync)
                {
                    _restoreException = value;
                }
            }
        }

        public int EnumerateCalls
        {
            get
            {
                lock (_sync)
                {
                    return _enumerateCalls;
                }
            }
        }

        public IntPtr[] ClipCalls
        {
            get
            {
                lock (_sync)
                {
                    return [.. _clipCalls];
                }
            }
        }

        public IntPtr[] RestoreCalls
        {
            get
            {
                lock (_sync)
                {
                    return [.. _restoreCalls];
                }
            }
        }

        public IntPtr AddWindow(bool isPrimary, bool collapsed = true)
        {
            lock (_sync)
            {
                var handle = new IntPtr(_nextHandle++);
                _windows.Add(new FakeWindow(handle, isPrimary, collapsed));
                return handle;
            }
        }

        public void AddWindowWithHandle(IntPtr handle, bool isPrimary, bool collapsed)
        {
            lock (_sync)
            {
                _windows.Add(new FakeWindow(handle, isPrimary, collapsed));
            }
        }

        public void SetCollapsed(IntPtr handle, bool collapsed)
        {
            lock (_sync)
            {
                FindWindowLocked(handle).Collapsed = collapsed;
            }
        }

        public void RemoveAllWindows()
        {
            lock (_sync)
            {
                _windows.Clear();
            }
        }

        public IReadOnlyList<TaskbarWindow> FindTaskbarWindows()
        {
            lock (_sync)
            {
                _enumerateCalls++;
                if (_enumerationException is not null)
                {
                    throw _enumerationException;
                }

                return _windows.Select(window => new TaskbarWindow(window.Handle, window.IsPrimary)).ToArray();
            }
        }

        public bool IsAutoHideEnabled()
        {
            lock (_sync)
            {
                return _autoHideEnabled;
            }
        }

        public bool IsTaskbarCollapsed(IntPtr windowHandle)
        {
            lock (_sync)
            {
                foreach (var window in _windows)
                {
                    if (window.Handle == windowHandle)
                    {
                        return window.Collapsed;
                    }
                }

                return false;
            }
        }

        public bool ClipTaskbar(IntPtr windowHandle)
        {
            lock (_sync)
            {
                _clipCalls.Add(windowHandle);
                return true;
            }
        }

        public void RestoreTaskbar(IntPtr windowHandle)
        {
            lock (_sync)
            {
                _restoreCalls.Add(windowHandle);
                if (_restoreException is not null)
                {
                    throw _restoreException;
                }
            }
        }

        private FakeWindow FindWindowLocked(IntPtr handle)
        {
            return _windows.Single(window => window.Handle == handle);
        }

        public sealed class FakeWindow(IntPtr handle, bool isPrimary, bool collapsed)
        {
            public IntPtr Handle { get; } = handle;

            public bool IsPrimary { get; } = isPrimary;

            public bool Collapsed { get; set; } = collapsed;
        }
    }
}
