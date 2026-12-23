// SPDX-License-Identifier: AGPL-3.0-only

using WuGesture.Extensibility;
using WuGesture.Extensions.TaskbarControl;
using Xunit;

namespace WuGesture.Extensions.Tests;

/// <summary>
/// 任务栏控制插件的单元测试：用假的 <see cref="ITaskbarNative"/> 模拟主/副任务栏窗口的几何位置、
/// 所属显示器矩形、光标坐标与系统自动隐藏开关，覆盖进入隐藏模式的条件与幂等性、
/// 收起窗口沿各屏幕边缘向外移出 2 像素、展开时清理记录不移动、光标贴边交接与离开后重新隐藏、
/// explorer 重启后的旧句柄清理与新句柄发现、显示/切换/释放恢复、后台轮询线程与动作层失败传播。
/// </summary>
public sealed class TaskbarControllerTests
{
    private static readonly string[] ExpectedActionIds = ["hide", "show", "toggle"];
    private static readonly string[] ExpectedActionDisplayNames = ["隐藏任务栏", "显示任务栏", "切换任务栏"];

    // 确定性测试使用足够大的轮询间隔，仅通过 RefreshForTest 驱动刷新，避免后台线程造成竞态。
    private const int LongPollIntervalMs = 60_000;

    // 后台轮询相关测试使用短间隔，通过 SpinWait 等待条件满足，不依赖固定长睡眠。
    private const int ShortPollIntervalMs = 10;

    private const int DefaultMonitorRight = 1536;
    private const int DefaultMonitorBottom = 864;
    private const int CollapsedVisibleThickness = 2;

    [Fact]
    public void HideAndToggleWhenAutoHideDisabledFailWithGuidanceAndMoveNothing()
    {
        var native = new FakeTaskbarNative { AutoHideEnabled = false };
        native.AddWindow(isPrimary: true, collapsed: true);
        native.AddWindow(isPrimary: false, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);

        var hide = controller.Hide();
        var toggle = controller.Toggle();

        Assert.False(hide.Success);
        Assert.Contains("自动隐藏", Assert.IsType<string>(hide.Error), StringComparison.Ordinal);
        Assert.False(toggle.Success);
        Assert.Contains("自动隐藏", Assert.IsType<string>(toggle.Error), StringComparison.Ordinal);
        Assert.Empty(native.MoveCalls);

        // 未进入隐藏模式：同步刷新不做任何移动。
        controller.RefreshForTest();
        Assert.Empty(native.MoveCalls);
    }

    [Fact]
    public void DefaultPollIntervalConstantIs20Milliseconds()
    {
        Assert.Equal(20, TaskbarController.DefaultPollIntervalMs);
    }

    [Fact]
    public void HideMovesCollapsedBottomTaskbarsOutByTwoPixelsAndLeavesExpandedUntouched()
    {
        var native = new FakeTaskbarNative();
        var collapsedPrimary = native.AddWindow(isPrimary: true, collapsed: true);
        var collapsedSecondary = native.AddWindow(isPrimary: false, collapsed: true);
        var expandedSecondary = native.AddWindow(isPrimary: false, collapsed: false);
        using var controller = new TaskbarController(native, LongPollIntervalMs);

        var result = controller.Hide();

        Assert.True(result.Success);
        Assert.Null(result.Error);
        Assert.Equal(
            [
                new MoveCall(collapsedPrimary, 0, DefaultMonitorBottom),
                new MoveCall(collapsedSecondary, 0, DefaultMonitorBottom),
            ],
            native.MoveCalls);
        Assert.DoesNotContain(native.MoveCalls, call => call.Handle == expandedSecondary);

        // 收起窗口原矩形 (0,862,1536,902)：可见厚度 2px，向下移出 2px 后完全离屏。
        Assert.Equal(
            new TaskbarRect(0, DefaultMonitorBottom, DefaultMonitorRight, DefaultMonitorBottom + 40),
            native.GetWindowRect(collapsedPrimary));
    }

    [Fact]
    public void HideMovesCollapsedTaskbarsOutwardAlongTopLeftAndRightEdges()
    {
        var native = new FakeTaskbarNative();
        var top = native.AddWindow(isPrimary: true, collapsed: true, FakeEdge.Top);
        var left = native.AddWindow(isPrimary: false, collapsed: true, FakeEdge.Left);
        var right = native.AddWindow(isPrimary: false, collapsed: true, FakeEdge.Right);
        using var controller = new TaskbarController(native, LongPollIntervalMs);

        var result = controller.Hide();

        Assert.True(result.Success);
        Assert.Equal(
            [
                new MoveCall(top, 0, -40),
                new MoveCall(left, -40, 0),
                new MoveCall(right, DefaultMonitorRight, 0),
            ],
            native.MoveCalls);
    }

    [Fact]
    public void RepeatedHideIsIdempotentAndDoesNotMoveAgain()
    {
        var native = new FakeTaskbarNative();
        native.AddWindow(isPrimary: true, collapsed: true);
        native.AddWindow(isPrimary: false, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);

        var first = controller.Hide();
        var movesAfterFirst = native.MoveCalls;

        var second = controller.Hide();

        Assert.True(first.Success);
        Assert.True(second.Success);
        Assert.Null(second.Error);
        Assert.Equal(2, movesAfterFirst.Length);
        Assert.Equal(movesAfterFirst, native.MoveCalls);
    }

    [Fact]
    public void ExpandedWindowClearsOffsetRecordWithoutMovingAndRehidesAfterCollapse()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);
        Assert.Equal(new MoveCall(primary, 0, DefaultMonitorBottom), Assert.Single(native.MoveCalls));

        // 模拟 Win 键/开始菜单展开：窗口由 explorer 移到展开矩形，刷新只清理记录、不移动窗口。
        native.SetCollapsed(primary, false);
        controller.RefreshForTest();
        Assert.Single(native.MoveCalls);

        // 若展开时未清除记录，下面窗口位于旧移出位置 1px 内（可见厚度 1px）会被误判为已在位；
        // 记录已清理则应继续向外移出 1px 至完全离屏。
        native.SetWindowRect(primary, 0, DefaultMonitorBottom - 1, DefaultMonitorRight, DefaultMonitorBottom + 39);
        controller.RefreshForTest();
        Assert.Equal(2, native.MoveCalls.Length);
        Assert.Equal(new MoveCall(primary, 0, DefaultMonitorBottom), native.MoveCalls[1]);

        // 再次收起（explorer 恢复收起几何）：重新移出。
        native.SetCollapsed(primary, true);
        controller.RefreshForTest();
        Assert.Equal(3, native.MoveCalls.Length);
        Assert.Equal(new MoveCall(primary, 0, DefaultMonitorBottom), native.MoveCalls[2]);
    }

    [Fact]
    public void CursorAtScreenEdgeRestoresOffsetWindowWithoutReoffsetAndReoffsetsAfterLeaving()
    {
        foreach (var edge in new[] { FakeEdge.Top, FakeEdge.Bottom, FakeEdge.Left, FakeEdge.Right })
        {
            var native = new FakeTaskbarNative();
            var primary = native.AddWindow(isPrimary: true, collapsed: true, edge);
            var originalRect = native.GetWindowRect(primary);
            using var controller = new TaskbarController(native, LongPollIntervalMs);
            Assert.True(controller.Hide().Success);
            var movedRect = native.GetWindowRect(primary);
            Assert.Single(native.MoveCalls);
            Assert.NotEqual(originalRect, movedRect);

            // 光标到达该屏幕边缘：把偏移窗口移回原位并清记录，本轮不重新偏移。
            var (cursorX, cursorY) = edge switch
            {
                FakeEdge.Top => (500, 0),
                FakeEdge.Bottom => (500, DefaultMonitorBottom - 1),
                FakeEdge.Left => (0, 500),
                _ => (DefaultMonitorRight - 1, 500),
            };
            native.SetCursor(cursorX, cursorY);
            controller.RefreshForTest();
            Assert.Equal(2, native.MoveCalls.Length);
            Assert.Equal(new MoveCall(primary, originalRect.Left, originalRect.Top), native.MoveCalls[1]);
            Assert.Equal(originalRect, native.GetWindowRect(primary));

            // 光标仍贴边：无记录不再移动，交由 explorer 原生展开。
            controller.RefreshForTest();
            Assert.Equal(2, native.MoveCalls.Length);

            // 光标离开且任务栏仍收起：再次移出隐藏残留边线。
            native.SetCursor(500, 500);
            controller.RefreshForTest();
            Assert.Equal(3, native.MoveCalls.Length);
            Assert.Equal(new MoveCall(primary, movedRect.Left, movedRect.Top), native.MoveCalls[2]);
        }
    }

    [Fact]
    public void ExplorerRestartPrunesVanishedHandleAndDiscoversAndOffsetsNewWindows()
    {
        var native = new FakeTaskbarNative();
        var oldPrimary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);
        Assert.Equal(new MoveCall(oldPrimary, 0, DefaultMonitorBottom), Assert.Single(native.MoveCalls));

        // explorer 重启：旧任务栏窗口消失，刷新清理旧句柄的偏移记录。
        native.RemoveAllWindows();
        controller.RefreshForTest();
        Assert.Single(native.MoveCalls);

        // 旧句柄被复用为展开窗口，同时出现新的主/副任务栏收起窗口。
        native.AddWindowWithHandle(oldPrimary, isPrimary: true, collapsed: false);
        var newPrimary = native.AddWindow(isPrimary: true, collapsed: true);
        var newSecondary = native.AddWindow(isPrimary: false, collapsed: true);
        controller.RefreshForTest();

        Assert.Equal(3, native.MoveCalls.Length);
        Assert.Equal(
            new MoveCall(oldPrimary, 0, DefaultMonitorBottom),
            native.MoveCalls[0]);
        Assert.DoesNotContain(native.MoveCalls.Skip(1), call => call.Handle == oldPrimary);
        Assert.Contains(new MoveCall(newPrimary, 0, DefaultMonitorBottom), native.MoveCalls);
        Assert.Contains(new MoveCall(newSecondary, 0, DefaultMonitorBottom), native.MoveCalls);
    }

    [Fact]
    public void ShowRestoresOnlyWindowsStillAtMovedPositionAndIsIdempotent()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        var expanded = native.AddWindow(isPrimary: false, collapsed: true);
        var shifted = native.AddWindow(isPrimary: false, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);
        Assert.Equal(3, native.MoveCalls.Length);

        // 一个窗口已被 explorer 展开，另一个位置被改到移出位置之外；仅仍处移出位置的窗口应被移回。
        native.SetCollapsed(expanded, false);
        native.SetWindowRect(shifted, 10, 870, 10 + DefaultMonitorRight, 910);
        var show = controller.Show();

        Assert.True(show.Success);
        Assert.Null(show.Error);
        Assert.Equal(4, native.MoveCalls.Length);
        Assert.Equal(new MoveCall(primary, 0, DefaultMonitorBottom - CollapsedVisibleThickness), native.MoveCalls[3]);
        Assert.Equal(1, native.MoveCalls.Count(call => call.Handle == expanded));
        Assert.Equal(1, native.MoveCalls.Count(call => call.Handle == shifted));
        Assert.Equal(2, native.MoveCalls.Count(call => call.Handle == primary));

        // 幂等：再次 Show 不重复移动。
        var second = controller.Show();

        Assert.True(second.Success);
        Assert.Null(second.Error);
        Assert.Equal(4, native.MoveCalls.Length);
    }

    [Fact]
    public void ShowWhenNotHiddenAndWithoutWindowsSucceeds()
    {
        var native = new FakeTaskbarNative();
        using var controller = new TaskbarController(native, LongPollIntervalMs);

        var showWhenNotHidden = controller.Show();

        Assert.True(showWhenNotHidden.Success);
        Assert.Null(showWhenNotHidden.Error);
        Assert.Empty(native.MoveCalls);
        Assert.Equal(0, native.EnumerateCalls);

        // 隐藏模式但无任务栏窗口：Show 同样成功。
        Assert.True(controller.Hide().Success);
        var showWithoutWindows = controller.Show();

        Assert.True(showWithoutWindows.Success);
        Assert.Null(showWithoutWindows.Error);
        Assert.Empty(native.MoveCalls);
    }

    [Fact]
    public void ShowStopsBackgroundMonitor()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, ShortPollIntervalMs);
        Assert.True(controller.Hide().Success);
        Assert.True(controller.Show().Success);

        var moveCountAfterShow = native.MoveCalls.Length;
        Assert.Equal(2, moveCountAfterShow);

        // 监视已停止：等待数个轮询间隔后再改变状态，不应再出现移动调用。
        native.SetCollapsed(primary, false);
        Thread.Sleep(80);
        native.SetCollapsed(primary, true);
        Thread.Sleep(80);

        Assert.Equal(moveCountAfterShow, native.MoveCalls.Length);
    }

    [Fact]
    public void ToggleSwitchesBetweenHiddenModeAndNormalMode()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);

        // 正常模式 → 隐藏模式：移出收起任务栏。
        var enter = controller.Toggle();
        Assert.True(enter.Success);
        Assert.Equal(new MoveCall(primary, 0, DefaultMonitorBottom), Assert.Single(native.MoveCalls));

        // 隐藏模式 → 显示：移回原位并退出隐藏模式。
        var exit = controller.Toggle();
        Assert.True(exit.Success);
        Assert.Equal(2, native.MoveCalls.Length);
        Assert.Equal(new MoveCall(primary, 0, DefaultMonitorBottom - CollapsedVisibleThickness), native.MoveCalls[1]);

        native.SetCollapsed(primary, false);
        controller.RefreshForTest();
        Assert.Equal(2, native.MoveCalls.Length);

        // 再次切换 → 重新进入隐藏模式并重新移出。
        native.SetCollapsed(primary, true);
        var reenter = controller.Toggle();
        Assert.True(reenter.Success);
        Assert.Equal(3, native.MoveCalls.Length);
        Assert.Equal(new MoveCall(primary, 0, DefaultMonitorBottom), native.MoveCalls[2]);
    }

    [Fact]
    public void DisposeInHiddenModeRestoresMovedWindowsStopsMonitorAndRejectsActions()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        var secondary = native.AddWindow(isPrimary: false, collapsed: true);
        var controller = new TaskbarController(native, ShortPollIntervalMs);
        Assert.True(controller.Hide().Success);
        Assert.Equal(2, native.MoveCalls.Length);

        var firstDispose = Record.Exception(controller.Dispose);
        Assert.Null(firstDispose);
        Assert.Equal(4, native.MoveCalls.Length);
        Assert.Contains(new MoveCall(primary, 0, DefaultMonitorBottom - CollapsedVisibleThickness), native.MoveCalls);
        Assert.Contains(new MoveCall(secondary, 0, DefaultMonitorBottom - CollapsedVisibleThickness), native.MoveCalls);

        // 可重复调用且不抛异常。
        Assert.Null(Record.Exception(controller.Dispose));
        Assert.Equal(4, native.MoveCalls.Length);

        // 释放后监视已停止，状态变化不再移动。
        native.SetCollapsed(primary, false);
        Thread.Sleep(80);
        native.SetCollapsed(primary, true);
        Thread.Sleep(80);
        Assert.Equal(4, native.MoveCalls.Length);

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
    public void DisposeWhenMoveThrowsSwallowsExceptionAndIsIdempotent()
    {
        var native = new FakeTaskbarNative();
        native.AddWindow(isPrimary: true, collapsed: true);
        var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);
        Assert.Single(native.MoveCalls);
        native.MoveException = new InvalidOperationException("恢复失败");

        var exception = Record.Exception(controller.Dispose);

        Assert.Null(exception);
        Assert.Equal(2, native.MoveCalls.Length);

        // 再次释放不重复尝试恢复，也不抛异常。
        Assert.Null(Record.Exception(controller.Dispose));
        Assert.Equal(2, native.MoveCalls.Length);
    }

    [Fact]
    public void DisposeWithoutHideDoesNotEnumerateOrMove()
    {
        var native = new FakeTaskbarNative();
        native.AddWindow(isPrimary: true, collapsed: true);
        var controller = new TaskbarController(native, LongPollIntervalMs);

        var exception = Record.Exception(controller.Dispose);

        Assert.Null(exception);
        Assert.Equal(0, native.EnumerateCalls);
        Assert.Empty(native.MoveCalls);
    }

    [Fact]
    public void HideWhenMoveThrowsRollsBackMovedWindowsAndRethrows()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        var secondary = native.AddWindow(isPrimary: false, collapsed: true);
        native.MoveException = new InvalidOperationException("移动失败");
        native.ThrowOnMoveCallNumber = 2;
        using var controller = new TaskbarController(native, LongPollIntervalMs);

        var exception = Assert.Throws<InvalidOperationException>(() => controller.Hide());

        Assert.Same(native.MoveException, exception);
        Assert.Equal(
            [
                new MoveCall(primary, 0, DefaultMonitorBottom),
                new MoveCall(secondary, 0, DefaultMonitorBottom),
                new MoveCall(primary, 0, DefaultMonitorBottom - CollapsedVisibleThickness),
            ],
            native.MoveCalls);

        // 隐藏模式已回滚：同步刷新不再移动。
        controller.RefreshForTest();
        Assert.Equal(3, native.MoveCalls.Length);

        // 故障解除后可重新进入隐藏模式并移出两个收起窗口。
        native.ThrowOnMoveCallNumber = null;
        native.MoveException = null;
        Assert.True(controller.Hide().Success);
        Assert.Equal(5, native.MoveCalls.Length);
        Assert.Equal(new MoveCall(primary, 0, DefaultMonitorBottom), native.MoveCalls[3]);
        Assert.Equal(new MoveCall(secondary, 0, DefaultMonitorBottom), native.MoveCalls[4]);
    }

    [Fact]
    public void HideWithoutWindowSucceedsAndMovesWindowThatAppearsLater()
    {
        var native = new FakeTaskbarNative();
        using var controller = new TaskbarController(native, LongPollIntervalMs);

        var hide = controller.Hide();

        Assert.True(hide.Success);
        Assert.Empty(native.MoveCalls);

        var lateWindow = native.AddWindow(isPrimary: true, collapsed: true);
        controller.RefreshForTest();
        Assert.Contains(new MoveCall(lateWindow, 0, DefaultMonitorBottom), native.MoveCalls);
    }

    [Fact]
    public void BackgroundMonitorSyncsStateChangesAtShortInterval()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, ShortPollIntervalMs);
        Assert.True(controller.Hide().Success);
        Assert.Contains(new MoveCall(primary, 0, DefaultMonitorBottom), native.MoveCalls);

        // 展开（Win 键/开始菜单唤出）：后台线程只清理记录、不移动窗口。
        native.SetCollapsed(primary, false);
        Thread.Sleep(60);
        Assert.Single(native.MoveCalls);

        // 再次收起：后台线程重新移出。
        native.SetCollapsed(primary, true);
        WaitUntil(() => native.MoveCalls.Count(call => call.Handle == primary) >= 2);

        // explorer 重启出现新句柄：后台线程自动发现并移出。
        native.RemoveAllWindows();
        var restarted = native.AddWindow(isPrimary: false, collapsed: true);
        WaitUntil(() => native.MoveCalls.Any(call => call.Handle == restarted));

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
        Assert.Contains("2 像素", hideDescription, StringComparison.Ordinal);
        Assert.Contains("Win 键", hideDescription, StringComparison.Ordinal);
        Assert.Contains("开始菜单", hideDescription, StringComparison.Ordinal);
        Assert.Contains("隐藏模式", showDescription, StringComparison.Ordinal);
        Assert.Contains("移回原位", showDescription, StringComparison.Ordinal);
        Assert.Contains("自动隐藏", toggleDescription, StringComparison.Ordinal);
        Assert.Contains("隐藏模式", toggleDescription, StringComparison.Ordinal);
    }

    [Fact]
    public void HideActionWithZeroTargetWindowEntersHiddenModeAndMovesCollapsedOnly()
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
        Assert.Contains(new MoveCall(primary, 0, DefaultMonitorBottom), native.MoveCalls);
        Assert.DoesNotContain(native.MoveCalls, call => call.Handle == expandedSecondary);
    }

    [Fact]
    public void ShowAndToggleActionsSucceedWithoutThrowing()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var extension = new TaskbarExtension(new TaskbarController(native, LongPollIntervalMs));
        var actions = extension.GetActions().ToDictionary(action => action.Id);
        var context = new ExtensionActionContext { TargetWindow = IntPtr.Zero };

        // 未处于隐藏模式时 show 幂等成功且不移动窗口。
        Assert.Null(Record.Exception(() => actions["show"].Execute(context)));
        Assert.Empty(native.MoveCalls);

        // toggle 进入隐藏模式：移出收起窗口。
        Assert.Null(Record.Exception(() => actions["toggle"].Execute(context)));
        Assert.Contains(new MoveCall(primary, 0, DefaultMonitorBottom), native.MoveCalls);

        // 再次 toggle 退出隐藏模式：移回原位。
        Assert.Null(Record.Exception(() => actions["toggle"].Execute(context)));
        Assert.Contains(new MoveCall(primary, 0, DefaultMonitorBottom - CollapsedVisibleThickness), native.MoveCalls);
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
        Assert.Empty(native.MoveCalls);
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
        var hideAction = extension.GetActions().Single(action => action.Id == "hide");
        var context = new ExtensionActionContext
        {
            TargetWindow = IntPtr.Zero,
        };

        var exception = Assert.Throws<FakeNativeException>(() => hideAction.Execute(context));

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
        Assert.Contains(new MoveCall(primary, 0, DefaultMonitorBottom), native.MoveCalls);

        extension.Dispose();
        extension.Dispose();

        Assert.Equal(2, native.MoveCalls.Length);
        Assert.Contains(new MoveCall(primary, 0, DefaultMonitorBottom - CollapsedVisibleThickness), native.MoveCalls);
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
    /// 任务栏贴靠的屏幕边缘（测试用）。
    /// </summary>
    private enum FakeEdge
    {
        Top,
        Bottom,
        Left,
        Right,
    }

    /// <summary>
    /// 一次 <see cref="ITaskbarNative.MoveTaskbarWindow"/> 调用的记录。
    /// </summary>
    /// <param name="Handle">任务栏窗口句柄。</param>
    /// <param name="Left">目标左边界。</param>
    /// <param name="Top">目标上边界。</param>
    private readonly record struct MoveCall(IntPtr Handle, int Left, int Top);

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
    /// 假的任务栏原生实现：线程安全地在内存中维护主/副任务栏窗口的当前矩形、所属显示器矩形（默认 0,0,1536,864）、
    /// 贴靠边缘与收起/展开状态、光标坐标、自动隐藏开关，并记录窗口移动调用序列，模拟后台线程与同步刷新并发访问。
    /// </summary>
    private sealed class FakeTaskbarNative : ITaskbarNative
    {
        private readonly object _sync = new();
        private readonly Dictionary<IntPtr, FakeWindow> _windows = [];
        private readonly List<MoveCall> _moveCalls = [];
        private int _nextHandle = 1;
        private int _enumerateCalls;
        private int _moveAttempts;
        private bool _autoHideEnabled = true;
        private int _cursorX = 500;
        private int _cursorY = 500;
        private Exception? _enumerationException;
        private Exception? _moveException;
        private int? _throwOnMoveCallNumber;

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

        public Exception? MoveException
        {
            get
            {
                lock (_sync)
                {
                    return _moveException;
                }
            }

            set
            {
                lock (_sync)
                {
                    _moveException = value;
                }
            }
        }

        public int? ThrowOnMoveCallNumber
        {
            get
            {
                lock (_sync)
                {
                    return _throwOnMoveCallNumber;
                }
            }

            set
            {
                lock (_sync)
                {
                    _throwOnMoveCallNumber = value;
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

        public MoveCall[] MoveCalls
        {
            get
            {
                lock (_sync)
                {
                    return [.. _moveCalls];
                }
            }
        }

        public IntPtr AddWindow(bool isPrimary, bool collapsed, FakeEdge edge = FakeEdge.Bottom)
        {
            lock (_sync)
            {
                var handle = new IntPtr(_nextHandle++);
                _windows.Add(handle, new FakeWindow(handle, isPrimary, edge, collapsed));
                return handle;
            }
        }

        public void AddWindowWithHandle(IntPtr handle, bool isPrimary, bool collapsed, FakeEdge edge = FakeEdge.Bottom)
        {
            lock (_sync)
            {
                _windows.Add(handle, new FakeWindow(handle, isPrimary, edge, collapsed));
            }
        }

        public void SetCollapsed(IntPtr handle, bool collapsed)
        {
            lock (_sync)
            {
                FindWindowLocked(handle).SetCollapsed(collapsed);
            }
        }

        public void SetWindowRect(IntPtr handle, int left, int top, int right, int bottom)
        {
            lock (_sync)
            {
                var window = FindWindowLocked(handle);
                window.Left = left;
                window.Top = top;
                window.Right = right;
                window.Bottom = bottom;
            }
        }

        public TaskbarRect GetWindowRect(IntPtr handle)
        {
            lock (_sync)
            {
                var window = FindWindowLocked(handle);
                return new TaskbarRect(window.Left, window.Top, window.Right, window.Bottom);
            }
        }

        public void SetCursor(int x, int y)
        {
            lock (_sync)
            {
                _cursorX = x;
                _cursorY = y;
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

                return _windows.Values.Select(window => new TaskbarWindow(window.Handle, window.IsPrimary)).ToArray();
            }
        }

        public bool IsAutoHideEnabled()
        {
            lock (_sync)
            {
                return _autoHideEnabled;
            }
        }

        public bool TryGetTaskbarBounds(IntPtr windowHandle, out TaskbarBounds bounds)
        {
            lock (_sync)
            {
                if (_windows.TryGetValue(windowHandle, out var window))
                {
                    bounds = new TaskbarBounds(
                        new TaskbarRect(window.Left, window.Top, window.Right, window.Bottom),
                        new TaskbarRect(window.MonitorLeft, window.MonitorTop, window.MonitorRight, window.MonitorBottom));
                    return true;
                }

                bounds = default;
                return false;
            }
        }

        public bool MoveTaskbarWindow(IntPtr windowHandle, int left, int top)
        {
            lock (_sync)
            {
                _moveAttempts++;
                _moveCalls.Add(new MoveCall(windowHandle, left, top));
                if (_moveException is not null
                    && (_throwOnMoveCallNumber is null || _throwOnMoveCallNumber == _moveAttempts))
                {
                    throw _moveException;
                }

                if (!_windows.TryGetValue(windowHandle, out var window))
                {
                    return false;
                }

                var width = window.Right - window.Left;
                var height = window.Bottom - window.Top;
                window.Left = left;
                window.Top = top;
                window.Right = left + width;
                window.Bottom = top + height;
                return true;
            }
        }

        public (int X, int Y) GetCursorPosition()
        {
            lock (_sync)
            {
                return (_cursorX, _cursorY);
            }
        }

        private FakeWindow FindWindowLocked(IntPtr handle)
        {
            return _windows[handle];
        }

        public sealed class FakeWindow
        {
            private const int TaskbarThickness = 40;
            private const int CollapsedVisible = 2;

            public FakeWindow(IntPtr handle, bool isPrimary, FakeEdge edge, bool collapsed)
            {
                Handle = handle;
                IsPrimary = isPrimary;
                Edge = edge;
                MonitorLeft = 0;
                MonitorTop = 0;
                MonitorRight = DefaultMonitorRight;
                MonitorBottom = DefaultMonitorBottom;
                SetCollapsed(collapsed);
            }

            public IntPtr Handle { get; }

            public bool IsPrimary { get; }

            public FakeEdge Edge { get; }

            public bool Collapsed { get; private set; }

            public int MonitorLeft { get; }

            public int MonitorTop { get; }

            public int MonitorRight { get; }

            public int MonitorBottom { get; }

            public int Left { get; set; }

            public int Top { get; set; }

            public int Right { get; set; }

            public int Bottom { get; set; }

            public void SetCollapsed(bool collapsed)
            {
                Collapsed = collapsed;
                switch (Edge)
                {
                    case FakeEdge.Bottom:
                        Left = MonitorLeft;
                        Right = MonitorRight;
                        Top = collapsed ? MonitorBottom - CollapsedVisible : MonitorBottom - TaskbarThickness;
                        Bottom = Top + TaskbarThickness;
                        break;
                    case FakeEdge.Top:
                        Left = MonitorLeft;
                        Right = MonitorRight;
                        Top = collapsed ? MonitorTop + CollapsedVisible - TaskbarThickness : MonitorTop;
                        Bottom = Top + TaskbarThickness;
                        break;
                    case FakeEdge.Left:
                        Top = MonitorTop;
                        Bottom = MonitorBottom;
                        Left = collapsed ? MonitorLeft + CollapsedVisible - TaskbarThickness : MonitorLeft;
                        Right = Left + TaskbarThickness;
                        break;
                    default:
                        Top = MonitorTop;
                        Bottom = MonitorBottom;
                        Left = collapsed ? MonitorRight - CollapsedVisible : MonitorRight - TaskbarThickness;
                        Right = Left + TaskbarThickness;
                        break;
                }
            }
        }
    }
}
