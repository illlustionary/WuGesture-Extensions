// SPDX-License-Identifier: MIT

using WuGesture.Extensibility;
using WuGesture.Extensions.TaskbarControl;
using Xunit;

namespace WuGesture.Extensions.Tests;

/// <summary>
/// 任务栏控制插件的单元测试：用假的 <see cref="ITaskbarNative"/> 模拟主/副任务栏窗口，
/// 覆盖隐藏、显示、切换的幂等性与释放恢复逻辑，以及动作层的异常隔离与提示行为。
/// </summary>
public sealed class TaskbarControllerTests
{
    private static readonly string[] ExpectedActionIds = ["hide", "show", "toggle"];
    private static readonly string[] ExpectedActionDisplayNames = ["隐藏任务栏", "显示任务栏", "切换任务栏"];

    [Fact]
    public void HideWithPrimaryAndSecondaryWindowsHidesAllWindowsAndMarksHidden()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true);
        var secondary1 = native.AddWindow(isPrimary: false);
        var secondary2 = native.AddWindow(isPrimary: false);
        using var controller = new TaskbarController(native);

        var result = controller.Hide();

        Assert.True(result.Success);
        Assert.Null(result.Error);
        Assert.Equal(new[] { primary, secondary1, secondary2 }, native.HideCalls.ToArray());
        Assert.All(native.Windows, window => Assert.False(window.Visible));

        // 已标记“由本实例隐藏过”：释放时恢复全部任务栏窗口。
        controller.Dispose();
        Assert.Equal(new[] { primary, secondary1, secondary2 }, native.ShowCalls.ToArray());
        Assert.All(native.Windows, window => Assert.True(window.Visible));
    }

    [Fact]
    public void HideCalledTwiceIsIdempotent()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true);
        var secondary = native.AddWindow(isPrimary: false);
        using var controller = new TaskbarController(native);

        var first = controller.Hide();
        var second = controller.Hide();

        Assert.True(first.Success);
        Assert.True(second.Success);
        Assert.Equal(new[] { primary, secondary, primary, secondary }, native.HideCalls.ToArray());
        Assert.All(native.Windows, window => Assert.False(window.Visible));
    }

    [Fact]
    public void ShowCalledTwiceIsIdempotent()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true);
        var secondary = native.AddWindow(isPrimary: false);
        using var controller = new TaskbarController(native);

        var first = controller.Show();
        var second = controller.Show();

        Assert.True(first.Success);
        Assert.True(second.Success);
        Assert.Equal(new[] { primary, secondary, primary, secondary }, native.ShowCalls.ToArray());
        Assert.All(native.Windows, window => Assert.True(window.Visible));

        // 未由本实例隐藏过，释放时不应再次调用显示。
        controller.Dispose();
        Assert.Equal(new[] { primary, secondary, primary, secondary }, native.ShowCalls.ToArray());
    }

    [Fact]
    public void DisposeAfterHideRestoresTaskbarOnlyOnce()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true);
        var secondary = native.AddWindow(isPrimary: false);
        var controller = new TaskbarController(native);
        Assert.True(controller.Hide().Success);

        controller.Dispose();
        controller.Dispose();

        Assert.Equal(new[] { primary, secondary }, native.ShowCalls.ToArray());
        Assert.All(native.Windows, window => Assert.True(window.Visible));
    }

    [Fact]
    public void DisposeWithoutHideDoesNotShowWindows()
    {
        var native = new FakeTaskbarNative();
        native.AddWindow(isPrimary: true);
        var controller = new TaskbarController(native);

        controller.Dispose();

        Assert.Empty(native.ShowCalls);
        Assert.Equal(0, native.EnumerateCalls);
    }

    [Fact]
    public void DisposeWhenRestoreThrowsSwallowsException()
    {
        var native = new FakeTaskbarNative();
        native.AddWindow(isPrimary: true);
        var controller = new TaskbarController(native);
        Assert.True(controller.Hide().Success);
        native.ShowException = new InvalidOperationException("恢复失败");

        var exception = Record.Exception(controller.Dispose);

        Assert.Null(exception);
        Assert.Single(native.ShowCalls);

        // 再次释放不重复尝试，也不抛异常。
        controller.Dispose();
        Assert.Single(native.ShowCalls);
    }

    [Fact]
    public void ToggleWhenPrimaryVisibleHidesAllWindows()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, visible: true);
        var secondary = native.AddWindow(isPrimary: false, visible: true);
        using var controller = new TaskbarController(native);

        var result = controller.Toggle();

        Assert.True(result.Success);
        Assert.Equal(new[] { primary, secondary }, native.HideCalls.ToArray());
        Assert.All(native.Windows, window => Assert.False(window.Visible));
    }

    [Fact]
    public void ToggleWhenPrimaryHiddenShowsAllWindows()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, visible: false);
        var secondary = native.AddWindow(isPrimary: false, visible: false);
        using var controller = new TaskbarController(native);

        var result = controller.Toggle();

        Assert.True(result.Success);
        Assert.Equal(new[] { primary, secondary }, native.ShowCalls.ToArray());
        Assert.All(native.Windows, window => Assert.True(window.Visible));
    }

    [Fact]
    public void ToggleWithoutPrimaryWindowHidesWhenAnySecondaryVisible()
    {
        var native = new FakeTaskbarNative();
        var visibleSecondary = native.AddWindow(isPrimary: false, visible: true);
        var hiddenSecondary = native.AddWindow(isPrimary: false, visible: false);
        using var controller = new TaskbarController(native);

        var result = controller.Toggle();

        Assert.True(result.Success);
        Assert.Equal(new[] { visibleSecondary, hiddenSecondary }, native.HideCalls.ToArray());
        Assert.All(native.Windows, window => Assert.False(window.Visible));
    }

    [Fact]
    public void ToggleWithoutPrimaryWindowShowsWhenAllSecondaryHidden()
    {
        var native = new FakeTaskbarNative();
        var secondary = native.AddWindow(isPrimary: false, visible: false);
        using var controller = new TaskbarController(native);

        var result = controller.Toggle();

        Assert.True(result.Success);
        Assert.Equal(new[] { secondary }, native.ShowCalls.ToArray());
        Assert.All(native.Windows, window => Assert.True(window.Visible));
    }

    [Fact]
    public void HideWhenNoTaskbarWindowReturnsFailureWithoutThrowing()
    {
        var native = new FakeTaskbarNative();
        using var controller = new TaskbarController(native);

        var result = controller.Hide();

        Assert.False(result.Success);
        Assert.Equal("未找到任务栏窗口", result.Error);
        Assert.Empty(native.HideCalls);

        // 失败时不算“由本实例隐藏过”，释放不调用显示。
        controller.Dispose();
        Assert.Empty(native.ShowCalls);
    }

    [Fact]
    public void ShowWhenNoTaskbarWindowReturnsFailureWithoutThrowing()
    {
        var native = new FakeTaskbarNative();
        using var controller = new TaskbarController(native);

        var result = controller.Show();

        Assert.False(result.Success);
        Assert.Equal("未找到任务栏窗口", result.Error);
        Assert.Empty(native.ShowCalls);
    }

    [Fact]
    public void ToggleWhenNoTaskbarWindowReturnsFailureWithoutThrowing()
    {
        var native = new FakeTaskbarNative();
        using var controller = new TaskbarController(native);

        var result = controller.Toggle();

        Assert.False(result.Success);
        Assert.Equal("未找到任务栏窗口", result.Error);
        Assert.Empty(native.HideCalls);
        Assert.Empty(native.ShowCalls);
    }

    [Fact]
    public void GetActionsExposesStableIdsAndDisplayNames()
    {
        var native = new FakeTaskbarNative();
        using var extension = new TaskbarExtension(new TaskbarController(native));

        var actions = extension.GetActions().ToArray();

        Assert.Equal(ExpectedActionIds, actions.Select(action => action.Id).ToArray());
        Assert.Equal(ExpectedActionDisplayNames, actions.Select(action => action.DisplayName).ToArray());
        Assert.All(actions, action => Assert.False(string.IsNullOrWhiteSpace(action.Description)));
    }

    [Fact]
    public void HideActionWithZeroTargetWindowHidesTaskbarWithoutToast()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true);
        var secondary = native.AddWindow(isPrimary: false);
        using var extension = new TaskbarExtension(new TaskbarController(native));
        var hideAction = extension.GetActions().Single(action => action.Id == "hide");
        var toasts = new List<string>();
        var context = new ExtensionActionContext
        {
            TargetWindow = IntPtr.Zero,
            ShowToast = (message, _) => toasts.Add(message),
        };

        hideAction.Execute(context);

        // 成功时不提示，避免打扰；TargetWindow 为 0 时同样正常隐藏全部任务栏窗口。
        Assert.Empty(toasts);
        Assert.Equal(new[] { primary, secondary }, native.HideCalls.ToArray());
        Assert.All(native.Windows, window => Assert.False(window.Visible));
    }

    [Fact]
    public void ActionWhenEnumerationThrowsSwallowsExceptionAndShowsToast()
    {
        var native = new FakeTaskbarNative
        {
            EnumerationException = new InvalidOperationException("枚举失败"),
        };
        using var extension = new TaskbarExtension(new TaskbarController(native));
        var hideAction = extension.GetActions().Single(action => action.Id == "hide");
        var toasts = new List<(string Message, int Duration)>();
        var context = new ExtensionActionContext
        {
            TargetWindow = IntPtr.Zero,
            ShowToast = (message, duration) => toasts.Add((message, duration)),
        };

        var exception = Record.Exception(() => hideAction.Execute(context));

        Assert.Null(exception);
        var toast = Assert.Single(toasts);
        Assert.Contains("枚举失败", toast.Message, StringComparison.Ordinal);
        Assert.Equal(3000, toast.Duration);
    }

    [Fact]
    public void ActionWhenNoTaskbarWindowShowsToastWithoutThrowing()
    {
        var native = new FakeTaskbarNative();
        using var extension = new TaskbarExtension(new TaskbarController(native));
        var showAction = extension.GetActions().Single(action => action.Id == "show");
        var toasts = new List<(string Message, int Duration)>();
        var context = new ExtensionActionContext
        {
            TargetWindow = IntPtr.Zero,
            ShowToast = (message, duration) => toasts.Add((message, duration)),
        };

        var exception = Record.Exception(() => showAction.Execute(context));

        Assert.Null(exception);
        var toast = Assert.Single(toasts);
        Assert.Equal("未找到任务栏窗口", toast.Message);
        Assert.Equal(3000, toast.Duration);
    }

    [Fact]
    public void ActionWhenToastCallbackThrowsSwallowsException()
    {
        var native = new FakeTaskbarNative();
        using var extension = new TaskbarExtension(new TaskbarController(native));
        var hideAction = extension.GetActions().Single(action => action.Id == "hide");
        var context = new ExtensionActionContext
        {
            ShowToast = (_, _) => throw new InvalidOperationException("提示失败"),
        };

        var exception = Record.Exception(() => hideAction.Execute(context));

        Assert.Null(exception);
    }

    [Fact]
    public void DisposeExtensionAfterHideRestoresTaskbar()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true);
        var extension = new TaskbarExtension(new TaskbarController(native));
        var hideAction = extension.GetActions().Single(action => action.Id == "hide");
        hideAction.Execute(new ExtensionActionContext());

        extension.Dispose();
        extension.Dispose();

        Assert.Equal(new[] { primary }, native.ShowCalls.ToArray());
        Assert.All(native.Windows, window => Assert.True(window.Visible));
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

    /// <summary>
    /// 假的任务栏窗口原生实现：在内存中维护窗口可见状态，并记录隐藏/显示调用序列。
    /// </summary>
    private sealed class FakeTaskbarNative : ITaskbarNative
    {
        private int nextHandle = 1;

        public List<FakeWindow> Windows { get; } = [];

        public List<IntPtr> HideCalls { get; } = [];

        public List<IntPtr> ShowCalls { get; } = [];

        public int EnumerateCalls { get; private set; }

        public Exception? EnumerationException { get; set; }

        public Exception? ShowException { get; set; }

        public IntPtr AddWindow(bool isPrimary, bool visible = true)
        {
            var handle = new IntPtr(nextHandle++);
            Windows.Add(new FakeWindow(handle, isPrimary, visible));
            return handle;
        }

        public IReadOnlyList<TaskbarWindow> FindTaskbarWindows()
        {
            EnumerateCalls++;
            if (EnumerationException is not null)
            {
                throw EnumerationException;
            }

            return Windows.Select(window => new TaskbarWindow(window.Handle, window.IsPrimary)).ToArray();
        }

        public bool IsVisible(IntPtr windowHandle)
        {
            return FindWindow(windowHandle).Visible;
        }

        public void HideWindow(IntPtr windowHandle)
        {
            HideCalls.Add(windowHandle);
            FindWindow(windowHandle).Visible = false;
        }

        public void ShowWindow(IntPtr windowHandle)
        {
            ShowCalls.Add(windowHandle);
            if (ShowException is not null)
            {
                throw ShowException;
            }

            FindWindow(windowHandle).Visible = true;
        }

        private FakeWindow FindWindow(IntPtr handle)
        {
            return Windows.Single(window => window.Handle == handle);
        }

        public sealed class FakeWindow(IntPtr handle, bool isPrimary, bool visible)
        {
            public IntPtr Handle { get; } = handle;

            public bool IsPrimary { get; } = isPrimary;

            public bool Visible { get; set; } = visible;
        }
    }
}
