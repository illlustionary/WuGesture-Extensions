// SPDX-License-Identifier: AGPL-3.0-only

using WuGesture.Extensibility;
using WuGesture.Extensions.TaskbarControl;
using Xunit;

namespace WuGesture.Extensions.Tests;

/// <summary>
/// 任务栏控制插件的单元测试：用假的 <see cref="ITaskbarNative"/> 模拟主/副任务栏窗口的几何位置、
/// 所属显示器矩形、光标坐标、裁剪区域、Win 键状态与系统自动隐藏开关，覆盖进入隐藏模式的条件与幂等性、
/// 收起窗口连续稳定后采集固定基准并用 <c>SetWindowRgn</c> 裁剪屏幕内残留厚度（不改变窗口可见性、位置与矩形）、
/// 动画中间帧不采样、矩形偏离基准立即清除区域、隐藏状态下窗口矩形被 explorer 重置不显示不移动、
/// 光标贴边驻留后清除区域交还 explorer 展开、展开（Win 键/开始菜单）立即清除区域、Win 键预判清除与宽限期、
/// 区域被 explorer 重置后补设、收起回到基准后再次裁剪、基准失效重采、explorer 重启后的旧句柄清理与新句柄发现、
/// 显示/切换/释放恢复、后台轮询线程与动作层失败传播。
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
    public void HideAndToggleWhenAutoHideDisabledFailWithGuidanceAndHideNothing()
    {
        var native = new FakeTaskbarNative { AutoHideEnabled = false };
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        var secondary = native.AddWindow(isPrimary: false, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);

        var hide = controller.Hide();
        var toggle = controller.Toggle();

        Assert.False(hide.Success);
        Assert.Contains("自动隐藏", Assert.IsType<string>(hide.Error), StringComparison.Ordinal);
        Assert.False(toggle.Success);
        Assert.Contains("自动隐藏", Assert.IsType<string>(toggle.Error), StringComparison.Ordinal);
        Assert.Empty(native.RegionCalls);
        Assert.Null(native.GetRegion(primary));
        Assert.Null(native.GetRegion(secondary));

        // 未进入隐藏模式：同步刷新不做任何裁剪/清除调用。
        controller.RefreshForTest();
        Assert.Empty(native.RegionCalls);
    }

    [Fact]
    public void DefaultPollIntervalConstantIs10Milliseconds()
    {
        Assert.Equal(10, TaskbarController.DefaultPollIntervalMs);
    }

    [Fact]
    public void HideTrimsCollapsedBottomTaskbarsAfterStableTicksAndLeavesExpandedUntouched()
    {
        var native = new FakeTaskbarNative();
        var collapsedPrimary = native.AddWindow(isPrimary: true, collapsed: true);
        var collapsedSecondary = native.AddWindow(isPrimary: false, collapsed: true);
        var expandedSecondary = native.AddWindow(isPrimary: false, collapsed: false);
        using var controller = new TaskbarController(native, LongPollIntervalMs);

        var result = controller.Hide();

        Assert.True(result.Success);
        Assert.Null(result.Error);

        // 进入隐藏模式同步执行第 1 个 tick，收起窗口连续稳定 3 个 tick 后才设置裁剪区域。
        Assert.Empty(native.RegionCalls);
        controller.RefreshForTest();
        Assert.Empty(native.RegionCalls);
        controller.RefreshForTest();

        var expectedRegion = CollapsedRegion(FakeEdge.Bottom);
        Assert.Equal(2, native.RegionCalls.Length);
        Assert.Contains(new RegionCall(collapsedPrimary, expectedRegion), native.RegionCalls);
        Assert.Contains(new RegionCall(collapsedSecondary, expectedRegion), native.RegionCalls);
        Assert.DoesNotContain(native.RegionCalls, call => call.Handle == expandedSecondary);

        // 只设置裁剪区域，窗口矩形保持基准收起矩形不变，窗口始终可见（不隐藏、不移动、不裁剪四周）。
        Assert.Equal(
            new TaskbarRect(0, DefaultMonitorBottom - CollapsedVisibleThickness, DefaultMonitorRight, DefaultMonitorBottom + 38),
            native.GetWindowRect(collapsedPrimary));
        Assert.Equal(
            new TaskbarRect(0, DefaultMonitorBottom - CollapsedVisibleThickness, DefaultMonitorRight, DefaultMonitorBottom + 38),
            native.GetWindowRect(collapsedSecondary));
        Assert.Equal(expectedRegion, native.GetRegion(collapsedPrimary));
        Assert.Equal(expectedRegion, native.GetRegion(collapsedSecondary));
        Assert.Null(native.GetRegion(expandedSecondary));
        Assert.All(native.GetAllWindows(), window => Assert.True(native.GetVisible(window)));
    }

    [Fact]
    public void HideTrimsCollapsedTaskbarsAlongTopLeftAndRightEdges()
    {
        var native = new FakeTaskbarNative();
        var top = native.AddWindow(isPrimary: true, collapsed: true, FakeEdge.Top);
        var left = native.AddWindow(isPrimary: false, collapsed: true, FakeEdge.Left);
        var right = native.AddWindow(isPrimary: false, collapsed: true, FakeEdge.Right);
        var bottom = native.AddWindow(isPrimary: false, collapsed: true, FakeEdge.Bottom);
        var originalRects = new[] { top, left, right, bottom }.ToDictionary(handle => handle, handle => native.GetWindowRect(handle));
        using var controller = new TaskbarController(native, LongPollIntervalMs);

        var result = controller.Hide();
        CompleteInitialStabilization(controller);

        Assert.True(result.Success);
        Assert.Equal(4, native.RegionCalls.Length);
        Assert.Contains(new RegionCall(top, CollapsedRegion(FakeEdge.Top)), native.RegionCalls);
        Assert.Contains(new RegionCall(left, CollapsedRegion(FakeEdge.Left)), native.RegionCalls);
        Assert.Contains(new RegionCall(right, CollapsedRegion(FakeEdge.Right)), native.RegionCalls);
        Assert.Contains(new RegionCall(bottom, CollapsedRegion(FakeEdge.Bottom)), native.RegionCalls);
        foreach (var handle in new[] { top, left, right, bottom })
        {
            Assert.NotNull(native.GetRegion(handle));
            Assert.True(native.GetVisible(handle));
            Assert.Equal(originalRects[handle], native.GetWindowRect(handle));
        }
    }

    [Fact]
    public void RepeatedHideIsIdempotentAndDoesNotTrimAgain()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        var secondary = native.AddWindow(isPrimary: false, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);

        var first = controller.Hide();
        CompleteInitialStabilization(controller);
        var callsAfterFirst = native.RegionCalls;
        Assert.Equal(2, callsAfterFirst.Length);

        var second = controller.Hide();

        Assert.True(first.Success);
        Assert.True(second.Success);
        Assert.Null(second.Error);
        Assert.Equal(callsAfterFirst, native.RegionCalls);
        Assert.NotNull(native.GetRegion(primary));
        Assert.NotNull(native.GetRegion(secondary));
    }

    [Fact]
    public void ExpandedTrimmedWindowIsRestoredImmediatelyOnExplorerExpandAndRetrimmedAfterCollapse()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);
        CompleteInitialStabilization(controller);
        Assert.Single(native.RegionCalls);
        Assert.NotNull(native.GetRegion(primary));

        // 模拟 Win 键/开始菜单展开：explorer 把窗口矩形移到展开位置（top = 824），窗口一直可见。
        native.SetCollapsed(primary, false);
        controller.RefreshForTest();

        Assert.Equal(
            [
                new RegionCall(primary, CollapsedRegion(FakeEdge.Bottom)),
                new RegionCall(primary, null),
            ],
            native.RegionCalls);
        Assert.Null(native.GetRegion(primary));
        Assert.True(native.GetVisible(primary));
        Assert.Equal(
            new TaskbarRect(0, DefaultMonitorBottom - 40, DefaultMonitorRight, DefaultMonitorBottom),
            native.GetWindowRect(primary));

        // 展开保持期间不重复清除、不重新裁剪。
        controller.RefreshForTest();
        Assert.Equal(2, native.RegionCalls.Length);

        // 开始菜单关闭/鼠标离开后 explorer 收回基准收起矩形：精确回到基准即立即再次裁剪。
        native.SetCollapsed(primary, true);
        controller.RefreshForTest();

        Assert.Equal(3, native.RegionCalls.Length);
        Assert.Equal(new RegionCall(primary, CollapsedRegion(FakeEdge.Bottom)), native.RegionCalls[2]);
        Assert.NotNull(native.GetRegion(primary));
    }

    [Fact]
    public void EnumerationMissWhileWindowStillExistsKeepsStateAndClearsRegionOnExpand()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);
        CompleteInitialStabilization(controller);
        Assert.Single(native.RegionCalls);
        Assert.NotNull(native.GetRegion(primary));

        // 模拟 Windows 10 打开开始菜单期间 EnumWindows 暂时枚举不到任务栏窗口，但句柄仍有效且任务栏已展开：
        // 必须按缓存句柄继续处理、保留裁剪记录并清除区域，不能误判窗口消失而丢弃状态（否则展开后的任务栏仍被裁掉顶部 2px）。
        native.SetExcludedFromEnumeration(primary, true);
        native.SetCollapsed(primary, false);
        controller.RefreshForTest();

        Assert.Equal(
            [
                new RegionCall(primary, CollapsedRegion(FakeEdge.Bottom)),
                new RegionCall(primary, null),
            ],
            native.RegionCalls);
        Assert.Null(native.GetRegion(primary));

        // 展开保持且仍被枚举遗漏时不重复清除、不重新裁剪。
        controller.RefreshForTest();
        Assert.Equal(2, native.RegionCalls.Length);
        Assert.Null(native.GetRegion(primary));

        // 开始菜单关闭、任务栏收回基准收起矩形：即使仍被枚举遗漏，保留的基准仍使其立即重新裁剪。
        native.SetCollapsed(primary, true);
        controller.RefreshForTest();
        Assert.Equal(3, native.RegionCalls.Length);
        Assert.Equal(new RegionCall(primary, CollapsedRegion(FakeEdge.Bottom)), native.RegionCalls[2]);
        Assert.NotNull(native.GetRegion(primary));

        // 枚举恢复后不重复裁剪；退出隐藏模式时仍能凭保留的状态清除区域。
        native.SetExcludedFromEnumeration(primary, false);
        controller.RefreshForTest();
        Assert.Equal(3, native.RegionCalls.Length);
        Assert.True(controller.Show().Success);
        Assert.Null(native.GetRegion(primary));
    }

    [Fact]
    public void TrimmedWindowRectResetByOverlayDoesNotMoveWindowAndRetrimsAfterTransientFrame()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        var originalRect = native.GetWindowRect(primary);
        using var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);
        CompleteInitialStabilization(controller);
        Assert.Single(native.RegionCalls);
        Assert.NotNull(native.GetRegion(primary));

        // 裁剪状态下模拟任意全屏遮罩/覆盖层切换：explorer 把窗口矩形重置回收起基准（原位置）。
        // 区域仍保持，不重复设置、不露白线。
        native.SetWindowRect(primary, 0, DefaultMonitorBottom - CollapsedVisibleThickness, DefaultMonitorRight, DefaultMonitorBottom + 38);
        controller.RefreshForTest();
        Assert.Single(native.RegionCalls);
        Assert.NotNull(native.GetRegion(primary));
        Assert.Equal(originalRect, native.GetWindowRect(primary));

        // 窗口矩形短暂处于收起动画帧（厚度 7px <= 阈值 10px）：矩形偏离基准即清除区域，避免裁剪到动画中的任务栏。
        native.SetWindowRect(primary, 0, DefaultMonitorBottom - 7, DefaultMonitorRight, DefaultMonitorBottom + 33);
        controller.RefreshForTest();
        Assert.Equal(2, native.RegionCalls.Length);
        Assert.Null(native.GetRegion(primary));
        Assert.True(native.GetVisible(primary));

        // 矩形回到基准：立即重新裁剪，不移动窗口。
        native.SetWindowRect(primary, 0, DefaultMonitorBottom - CollapsedVisibleThickness, DefaultMonitorRight, DefaultMonitorBottom + 38);
        controller.RefreshForTest();
        Assert.Equal(3, native.RegionCalls.Length);
        Assert.Equal(CollapsedRegion(FakeEdge.Bottom), native.GetRegion(primary));

        // 退出隐藏模式时才清除区域，且矩形未被本插件改动。
        Assert.True(controller.Show().Success);
        Assert.Equal(4, native.RegionCalls.Length);
        Assert.Null(native.GetRegion(primary));
        Assert.True(native.GetVisible(primary));
        Assert.Equal(originalRect, native.GetWindowRect(primary));
    }

    [Fact]
    public void CursorAtScreenEdgeClearsRegionOnlyAfterDwellAndRetrimsAfterLeaving()
    {
        foreach (var edge in new[] { FakeEdge.Top, FakeEdge.Bottom, FakeEdge.Left, FakeEdge.Right })
        {
            var native = new FakeTaskbarNative();
            var primary = native.AddWindow(isPrimary: true, collapsed: true, edge);
            using var controller = new TaskbarController(native, LongPollIntervalMs);
            Assert.True(controller.Hide().Success);
            CompleteInitialStabilization(controller);
            Assert.Single(native.RegionCalls);
            Assert.Equal(CollapsedRegion(edge), native.GetRegion(primary));

            // 光标进入该屏幕边缘贴边触区（底部 2px：y >= monitor.Bottom - 2；顶部/左侧/右侧对称）：
            // 驻留未满 CursorEdgeDwellTicks 前保持裁剪，不提前清除。
            var (cursorX, cursorY) = edge switch
            {
                FakeEdge.Top => (500, 1),
                FakeEdge.Bottom => (500, DefaultMonitorBottom - 2),
                FakeEdge.Left => (1, 500),
                _ => (DefaultMonitorRight - 2, 500),
            };
            native.SetCursor(cursorX, cursorY);
            RefreshTimes(controller, TaskbarController.CursorEdgeDwellTicks - 1);
            Assert.Single(native.RegionCalls);
            Assert.NotNull(native.GetRegion(primary));

            // 驻留达到阈值：清除区域，交给 explorer 原生自动隐藏展开。
            controller.RefreshForTest();
            Assert.Equal(2, native.RegionCalls.Length);
            Assert.Equal(new RegionCall(primary, null), native.RegionCalls[1]);
            Assert.Null(native.GetRegion(primary));

            // 光标仍贴边：保持完整显示，不重新裁剪、不重复清除。
            controller.RefreshForTest();
            Assert.Equal(2, native.RegionCalls.Length);
            Assert.Null(native.GetRegion(primary));

            // 光标离开：任务栏仍处于收起基准矩形，下一 tick 立即再次裁剪。
            native.SetCursor(500, 500);
            controller.RefreshForTest();
            Assert.Equal(3, native.RegionCalls.Length);
            Assert.Equal(new RegionCall(primary, CollapsedRegion(edge)), native.RegionCalls[2]);
            Assert.NotNull(native.GetRegion(primary));

            // 已裁剪后重复 tick 不产生额外调用；窗口矩形始终不变。
            controller.RefreshForTest();
            Assert.Equal(3, native.RegionCalls.Length);
            Assert.Equal(CollapsedRegion(edge), native.GetRegion(primary));
        }
    }

    [Fact]
    public void BriefCursorTouchAtScreenEdgeDoesNotClearTrimmedTaskbar()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);
        CompleteInitialStabilization(controller);
        Assert.Single(native.RegionCalls);
        Assert.NotNull(native.GetRegion(primary));

        // 光标短暂掠过底边（未达到驻留阈值）后离开：任务栏保持裁剪，不提前清除区域。
        native.SetCursor(500, DefaultMonitorBottom - 2);
        RefreshTimes(controller, TaskbarController.CursorEdgeDwellTicks - 1);
        native.SetCursor(500, 500);
        RefreshTimes(controller, 3);

        Assert.Single(native.RegionCalls);
        Assert.NotNull(native.GetRegion(primary));
        Assert.Equal(
            new TaskbarRect(0, DefaultMonitorBottom - CollapsedVisibleThickness, DefaultMonitorRight, DefaultMonitorBottom + 38),
            native.GetWindowRect(primary));
    }

    [Fact]
    public void HideDoesNotTrimTaskbarWhileCursorAtEdgeAndTrimsAfterLeaving()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);

        // 进入隐藏模式时光标正贴底边：任务栏保持完整可见等待 explorer 展开，不裁剪、不采集基准。
        native.SetCursor(500, DefaultMonitorBottom - 2);
        Assert.True(controller.Hide().Success);
        RefreshTimes(controller, TaskbarController.CursorEdgeDwellTicks + 2);

        Assert.Empty(native.RegionCalls);
        Assert.Null(native.GetRegion(primary));
        Assert.True(native.GetVisible(primary));

        // 光标离开后，稳定收起的任务栏采集基准并裁剪。
        native.SetCursor(500, 500);
        controller.RefreshForTest();

        Assert.Single(native.RegionCalls);
        Assert.Equal(new RegionCall(primary, CollapsedRegion(FakeEdge.Bottom)), native.RegionCalls[0]);
        Assert.NotNull(native.GetRegion(primary));
    }

    [Fact]
    public void CursorAtEdgeClearThenExplorerExpandsAndRetrimsAfterCollapse()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);
        CompleteInitialStabilization(controller);
        Assert.Single(native.RegionCalls);

        // 光标贴边驻留达到阈值：清除区域，随后 explorer 开始滑出动画。
        native.SetCursor(500, DefaultMonitorBottom - 2);
        RefreshTimes(controller, TaskbarController.CursorEdgeDwellTicks);
        Assert.Equal(2, native.RegionCalls.Length);
        Assert.Null(native.GetRegion(primary));

        // 展开动画中间帧（厚度 7px 仍属收起阈值，之后厚度 14px/40px 属展开）：中间帧不重新裁剪，最终展开保持完整显示。
        native.SetWindowRect(primary, 0, DefaultMonitorBottom - 7, DefaultMonitorRight, DefaultMonitorBottom + 33);
        controller.RefreshForTest();
        Assert.Equal(2, native.RegionCalls.Length);
        Assert.Null(native.GetRegion(primary));

        native.SetWindowRect(primary, 0, DefaultMonitorBottom - 14, DefaultMonitorRight, DefaultMonitorBottom + 26);
        controller.RefreshForTest();
        native.SetCollapsed(primary, false);
        controller.RefreshForTest();
        Assert.Equal(2, native.RegionCalls.Length);
        Assert.Null(native.GetRegion(primary));

        // 光标离开：explorer 开始收回，中间帧（厚度 30px/15px/7px）均不裁剪。
        native.SetCursor(500, 500);
        native.SetWindowRect(primary, 0, DefaultMonitorBottom - 30, DefaultMonitorRight, DefaultMonitorBottom + 10);
        controller.RefreshForTest();
        native.SetWindowRect(primary, 0, DefaultMonitorBottom - 15, DefaultMonitorRight, DefaultMonitorBottom + 25);
        controller.RefreshForTest();
        native.SetWindowRect(primary, 0, DefaultMonitorBottom - 7, DefaultMonitorRight, DefaultMonitorBottom + 33);
        controller.RefreshForTest();
        Assert.Equal(2, native.RegionCalls.Length);
        Assert.Null(native.GetRegion(primary));

        // 收回终点精确回到基准收起矩形：首次精确观察即立即再次裁剪。
        native.SetCollapsed(primary, true);
        controller.RefreshForTest();
        Assert.Equal(3, native.RegionCalls.Length);
        Assert.Equal(new RegionCall(primary, CollapsedRegion(FakeEdge.Bottom)), native.RegionCalls[2]);
        Assert.NotNull(native.GetRegion(primary));
    }

    [Fact]
    public void CursorEdgeToleranceFollowsBaselineVisibleThickness()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);

        // 高 DPI/高窗口：高度 50、收起残留厚度 5px（top = 859）。基准采集后贴边触区取 5px，而不是固定 2px。
        native.SetWindowRect(primary, 0, DefaultMonitorBottom - 5, DefaultMonitorRight, DefaultMonitorBottom + 45);
        using var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);
        CompleteInitialStabilization(controller);
        Assert.Single(native.RegionCalls);
        Assert.Equal(new TaskbarRect(0, 5, DefaultMonitorRight, 50), native.GetRegion(primary));

        // 光标距底边 4px（y = 860）：在 5px 贴边触区内，驻留达到阈值后清除区域。
        native.SetCursor(500, DefaultMonitorBottom - 4);
        RefreshTimes(controller, TaskbarController.CursorEdgeDwellTicks - 1);
        Assert.Single(native.RegionCalls);
        controller.RefreshForTest();
        Assert.Equal(2, native.RegionCalls.Length);
        Assert.Null(native.GetRegion(primary));
    }

    [Fact]
    public void BaselineIsNotOverwrittenByIntermediateFramesAndRepeatedCyclesDoNotMoveWindow()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        var originalRect = native.GetWindowRect(primary);
        using var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);
        CompleteInitialStabilization(controller);
        Assert.Single(native.RegionCalls);

        for (var cycle = 0; cycle < 2; cycle++)
        {
            // 展开：窗口被 explorer 移到展开矩形时清除区域。
            native.SetCollapsed(primary, false);
            controller.RefreshForTest();
            Assert.Null(native.GetRegion(primary));

            // 收回动画中间帧：不采样、不裁剪。
            native.SetWindowRect(primary, 0, DefaultMonitorBottom - 12, DefaultMonitorRight, DefaultMonitorBottom + 28);
            controller.RefreshForTest();
            native.SetWindowRect(primary, 0, DefaultMonitorBottom - 5, DefaultMonitorRight, DefaultMonitorBottom + 35);
            controller.RefreshForTest();
            Assert.Null(native.GetRegion(primary));

            // 回到精确基准收起矩形：立即再次裁剪。
            native.SetCollapsed(primary, true);
            controller.RefreshForTest();
            Assert.NotNull(native.GetRegion(primary));
        }

        Assert.Equal(5, native.RegionCalls.Length);
        Assert.Equal(originalRect, native.GetWindowRect(primary));
    }

    [Fact]
    public void UnstableAnimationFramesAreNotTrimmedUntilStableCollapse()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);

        // 收起动画中间帧每 tick 位置都在变化（厚度 3/7/9px 均 <= 收起阈值 10px），既不采样也不裁剪。
        native.SetWindowRect(primary, 0, DefaultMonitorBottom - 3, DefaultMonitorRight, DefaultMonitorBottom + 37);
        controller.RefreshForTest();
        native.SetWindowRect(primary, 0, DefaultMonitorBottom - 7, DefaultMonitorRight, DefaultMonitorBottom + 33);
        controller.RefreshForTest();
        native.SetWindowRect(primary, 0, DefaultMonitorBottom - 9, DefaultMonitorRight, DefaultMonitorBottom + 31);
        controller.RefreshForTest();
        Assert.Empty(native.RegionCalls);
        Assert.Null(native.GetRegion(primary));

        // 稳定在厚度 5px 的位置（top = 859）连续 3 个 tick：前两次仍不稳定不裁剪，第 3 次才采集基准并裁剪。
        native.SetWindowRect(primary, 0, DefaultMonitorBottom - 5, DefaultMonitorRight, DefaultMonitorBottom + 35);
        controller.RefreshForTest();
        controller.RefreshForTest();
        Assert.Empty(native.RegionCalls);
        controller.RefreshForTest();
        Assert.Single(native.RegionCalls);
        Assert.Equal(new TaskbarRect(0, 5, DefaultMonitorRight, 40), native.GetRegion(primary));

        // 基准取自稳定后的位置（top = 859）：展开时清除，再回到 859 精确基准立即裁剪（不会回到 862 旧位置）。
        native.SetWindowRect(primary, 0, DefaultMonitorBottom - 40, DefaultMonitorRight, DefaultMonitorBottom);
        controller.RefreshForTest();
        Assert.Null(native.GetRegion(primary));
        native.SetWindowRect(primary, 0, DefaultMonitorBottom - 5, DefaultMonitorRight, DefaultMonitorBottom + 35);
        controller.RefreshForTest();
        Assert.Equal(3, native.RegionCalls.Length);
        Assert.Equal(new TaskbarRect(0, 5, DefaultMonitorRight, 40), native.GetRegion(primary));

        // 恢复显示（清除区域）时窗口矩形仍是基准位置 859，从未被本插件移动。
        Assert.True(controller.Show().Success);
        Assert.Null(native.GetRegion(primary));
        Assert.Equal(
            new TaskbarRect(0, DefaultMonitorBottom - 5, DefaultMonitorRight, DefaultMonitorBottom + 35),
            native.GetWindowRect(primary));
    }

    [Fact]
    public void SlowSlidingCollapsedAnimationIsNotSampledUntilRectIsExactlyStable()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);

        // 慢速收起动画：每 tick 仅位移 2px（厚度 4/6/8/10px 均 <= 收起阈值 10px）。
        // 相邻 tick 差值恰为 2px 也不得视为稳定，连续多个 tick 不采样、不裁剪。
        for (var offset = 4; offset <= 10; offset += 2)
        {
            native.SetWindowRect(primary, 0, DefaultMonitorBottom - offset, DefaultMonitorRight, DefaultMonitorBottom - offset + 40);
            controller.RefreshForTest();
            Assert.Empty(native.RegionCalls);
        }

        // 最后一次位移 top = 854（厚度 10px）后在循环中观察 1 次，再观察 1 次（连续稳定 2 个 tick）
        // 未满 3 个完全一致的 tick，仍不采样、不裁剪。
        controller.RefreshForTest();
        Assert.Empty(native.RegionCalls);

        // 第 3 个完全一致的 tick：矩形精确稳定后才采集基准（top = 854）并裁剪。
        controller.RefreshForTest();
        Assert.Single(native.RegionCalls);
        Assert.Equal(new TaskbarRect(0, 10, DefaultMonitorRight, 40), native.GetRegion(primary));

        // 展开后回到 854 精确基准立即裁剪，证明基准取自稳定后的位置而非动画中间帧。
        native.SetCollapsed(primary, false);
        controller.RefreshForTest();
        Assert.Null(native.GetRegion(primary));
        native.SetWindowRect(primary, 0, DefaultMonitorBottom - 10, DefaultMonitorRight, DefaultMonitorBottom + 30);
        controller.RefreshForTest();
        Assert.Equal(3, native.RegionCalls.Length);
        Assert.Equal(new TaskbarRect(0, 10, DefaultMonitorRight, 40), native.GetRegion(primary));
    }

    [Fact]
    public void HighResidualThicknessAboveFourIsStillCollapsedAndTrimmed()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);

        // 高 DPI/高窗口：高度 50 时收起阈值为 max(2, 50/4) = 12px，残留厚度 5px 仍属收起。
        native.SetWindowRect(primary, 0, DefaultMonitorBottom - 5, DefaultMonitorRight, DefaultMonitorBottom + 45);
        using var controller = new TaskbarController(native, LongPollIntervalMs);

        Assert.True(controller.Hide().Success);
        CompleteInitialStabilization(controller);

        Assert.Single(native.RegionCalls);
        Assert.Equal(new RegionCall(primary, new TaskbarRect(0, 5, DefaultMonitorRight, 50)), native.RegionCalls[0]);
        Assert.Equal(new TaskbarRect(0, 5, DefaultMonitorRight, 50), native.GetRegion(primary));

        // 窗口矩形保持基准位置（残留 5px 处，top = 859），未被移动。
        Assert.Equal(
            new TaskbarRect(0, DefaultMonitorBottom - 5, DefaultMonitorRight, DefaultMonitorBottom + 45),
            native.GetWindowRect(primary));

        // 清除区域后完整显示，矩形不变。
        Assert.True(controller.Show().Success);
        Assert.Equal(2, native.RegionCalls.Length);
        Assert.Null(native.GetRegion(primary));
        Assert.Equal(
            new TaskbarRect(0, DefaultMonitorBottom - 5, DefaultMonitorRight, DefaultMonitorBottom + 45),
            native.GetWindowRect(primary));
    }

    [Fact]
    public void BaselineInvalidatedWhenWindowSizeChangesAndRecollectedAfterStableCollapse()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);
        CompleteInitialStabilization(controller);
        Assert.Single(native.RegionCalls);
        Assert.NotNull(native.GetRegion(primary));

        // 窗口高度从 40 变为 50 并展开（top = 814，厚度 50 > 新阈值 12）：基准失效、旧基准丢弃，清除区域交还 explorer。
        native.SetWindowRect(primary, 0, DefaultMonitorBottom - 50, DefaultMonitorRight, DefaultMonitorBottom);
        controller.RefreshForTest();
        Assert.Equal(2, native.RegionCalls.Length);
        Assert.Null(native.GetRegion(primary));

        // 新尺寸下收起（残留 5px，top = 859）：基准未知需稳定 3 个 tick 后采集新基准并裁剪。
        native.SetWindowRect(primary, 0, DefaultMonitorBottom - 5, DefaultMonitorRight, DefaultMonitorBottom + 45);
        controller.RefreshForTest();
        controller.RefreshForTest();
        Assert.Equal(2, native.RegionCalls.Length);
        controller.RefreshForTest();
        Assert.Equal(3, native.RegionCalls.Length);
        Assert.Equal(new TaskbarRect(0, 5, DefaultMonitorRight, 50), native.GetRegion(primary));

        // 清除区域后仍在新基准 859，而不是旧基准 862。
        Assert.True(controller.Show().Success);
        Assert.Null(native.GetRegion(primary));
        Assert.Equal(
            new TaskbarRect(0, DefaultMonitorBottom - 5, DefaultMonitorRight, DefaultMonitorBottom + 45),
            native.GetWindowRect(primary));
    }

    [Fact]
    public void BaselineInvalidatedWhenMonitorRectChangesAndRecollectedAfterStableCollapse()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);
        CompleteInitialStabilization(controller);
        Assert.Single(native.RegionCalls);

        // 显示器矩形变化（换到 1920x1080），窗口同时展开到新显示器底部（top = 1040，厚度 40px）：基准失效并清除区域。
        native.SetMonitorRect(primary, 0, 0, 1920, 1080);
        native.SetWindowRect(primary, 0, 1040, 1536, 1080);
        controller.RefreshForTest();
        Assert.Equal(2, native.RegionCalls.Length);
        Assert.Null(native.GetRegion(primary));

        // 新显示器下收起（top = 1078，残留 2px）：稳定 3 个 tick 后采集新基准并裁剪。
        native.SetWindowRect(primary, 0, 1078, 1536, 1118);
        controller.RefreshForTest();
        controller.RefreshForTest();
        Assert.Equal(2, native.RegionCalls.Length);
        controller.RefreshForTest();
        Assert.Equal(3, native.RegionCalls.Length);
        Assert.Equal(new TaskbarRect(0, 2, 1536, 40), native.GetRegion(primary));

        // 清除区域后矩形仍在 1078 新基准，不变。
        Assert.True(controller.Show().Success);
        Assert.Null(native.GetRegion(primary));
        Assert.Equal(new TaskbarRect(0, 1078, 1536, 1118), native.GetWindowRect(primary));
    }

    [Fact]
    public void BaselineInvalidatedWhenDockedEdgeChangesAndRecollectedAfterStableCollapse()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);
        CompleteInitialStabilization(controller);
        Assert.Single(native.RegionCalls);

        // 任务栏从底部改为顶部贴靠并展开（top = 0，厚度 40px）：基准失效、旧基准丢弃，清除区域交还 explorer。
        native.SetWindowRect(primary, 0, 0, DefaultMonitorRight, 40);
        controller.RefreshForTest();
        Assert.Equal(2, native.RegionCalls.Length);
        Assert.Null(native.GetRegion(primary));

        // 顶部收起（残留厚度 2px：top = -38, bottom = 2）：稳定 3 个 tick 后采集新贴靠边基准并裁剪。
        native.SetWindowRect(primary, 0, -38, DefaultMonitorRight, 2);
        controller.RefreshForTest();
        controller.RefreshForTest();
        Assert.Equal(2, native.RegionCalls.Length);
        controller.RefreshForTest();
        Assert.Equal(3, native.RegionCalls.Length);
        Assert.Equal(new TaskbarRect(0, 0, DefaultMonitorRight, 38), native.GetRegion(primary));

        // 清除区域后矩形仍在顶部收起基准位置（top = -38），不变。
        Assert.True(controller.Show().Success);
        Assert.Null(native.GetRegion(primary));
        Assert.Equal(new TaskbarRect(0, -38, DefaultMonitorRight, 2), native.GetWindowRect(primary));
    }

    [Fact]
    public void StableCollapsedPositionResetByExplorerRecollectsBaseline()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);
        CompleteInitialStabilization(controller);
        Assert.Single(native.RegionCalls);

        // explorer 在裁剪状态下把收起位置稳定改到新位置（top = 856，厚度 8px）：
        // 偏离基准立即清除区域，稳定 3 个 tick 后重采基准并重新裁剪。
        native.SetWindowRect(primary, 0, DefaultMonitorBottom - 8, DefaultMonitorRight, DefaultMonitorBottom + 32);
        controller.RefreshForTest();
        Assert.Equal(2, native.RegionCalls.Length);
        Assert.Null(native.GetRegion(primary));
        RefreshTimes(controller, 2);
        Assert.Equal(3, native.RegionCalls.Length);
        Assert.Equal(new TaskbarRect(0, 8, DefaultMonitorRight, 40), native.GetRegion(primary));

        // 展开（top = 824）：清除区域。
        native.SetCollapsed(primary, false);
        controller.RefreshForTest();
        Assert.Equal(4, native.RegionCalls.Length);
        Assert.Null(native.GetRegion(primary));

        // 收回精确回到新基准 856：立即裁剪（旧基准 862 不再用于精确匹配）。
        native.SetWindowRect(primary, 0, DefaultMonitorBottom - 8, DefaultMonitorRight, DefaultMonitorBottom + 32);
        controller.RefreshForTest();
        Assert.Equal(5, native.RegionCalls.Length);
        Assert.Equal(new TaskbarRect(0, 8, DefaultMonitorRight, 40), native.GetRegion(primary));
        Assert.Equal(
            new TaskbarRect(0, DefaultMonitorBottom - 8, DefaultMonitorRight, DefaultMonitorBottom + 32),
            native.GetWindowRect(primary));
    }

    [Fact]
    public void ExplorerRestartPrunesVanishedHandleAndTrimsNewWindows()
    {
        var native = new FakeTaskbarNative();
        var oldPrimary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);
        CompleteInitialStabilization(controller);
        Assert.Single(native.RegionCalls);
        Assert.NotNull(native.GetRegion(oldPrimary));

        // explorer 重启：旧任务栏窗口消失，刷新清理旧句柄的窗口状态（不尝试清除已消失窗口）。
        native.RemoveAllWindows();
        controller.RefreshForTest();
        Assert.Single(native.RegionCalls);

        // 旧句柄被复用为展开窗口，同时出现新的主/副任务栏收起窗口。
        native.AddWindowWithHandle(oldPrimary, isPrimary: true, collapsed: false);
        var newPrimary = native.AddWindow(isPrimary: true, collapsed: true);
        var newSecondary = native.AddWindow(isPrimary: false, collapsed: true);

        // 新窗口需连续稳定 3 个 tick 才会被裁剪；复用的旧句柄处于展开状态，不裁剪。
        RefreshTimes(controller, 3);

        Assert.Equal(3, native.RegionCalls.Length);
        Assert.Null(native.GetRegion(oldPrimary));
        Assert.Equal(CollapsedRegion(FakeEdge.Bottom), native.GetRegion(newPrimary));
        Assert.Equal(CollapsedRegion(FakeEdge.Bottom), native.GetRegion(newSecondary));
        Assert.DoesNotContain(native.RegionCalls.Skip(1), call => call.Handle == oldPrimary);
    }

    [Fact]
    public void ShowRestoresOnlyTrimmedWindowsAndIsIdempotent()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        var expanded = native.AddWindow(isPrimary: false, collapsed: false);
        var secondary = native.AddWindow(isPrimary: false, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);
        CompleteInitialStabilization(controller);
        Assert.Equal(2, native.RegionCalls.Length);
        Assert.NotNull(native.GetRegion(primary));
        Assert.NotNull(native.GetRegion(secondary));
        Assert.Null(native.GetRegion(expanded));

        var show = controller.Show();

        Assert.True(show.Success);
        Assert.Null(show.Error);
        Assert.Equal(4, native.RegionCalls.Length);
        Assert.Equal(2, native.RegionCalls.Count(call => call.Region is null));
        Assert.Null(native.GetRegion(primary));
        Assert.Null(native.GetRegion(secondary));
        Assert.Null(native.GetRegion(expanded));
        Assert.DoesNotContain(native.RegionCalls, call => call.Handle == expanded);

        // 幂等：再次 Show 不重复清除区域。
        var second = controller.Show();
        Assert.True(second.Success);
        Assert.Null(second.Error);
        Assert.Equal(4, native.RegionCalls.Length);
    }

    [Fact]
    public void ShowWhenNotHiddenAndWithoutWindowsSucceeds()
    {
        var native = new FakeTaskbarNative();
        using var controller = new TaskbarController(native, LongPollIntervalMs);

        var showWhenNotHidden = controller.Show();

        Assert.True(showWhenNotHidden.Success);
        Assert.Null(showWhenNotHidden.Error);
        Assert.Empty(native.RegionCalls);
        Assert.Equal(0, native.EnumerateCalls);

        // 隐藏模式但无任务栏窗口：Show 同样成功且不调用区域操作。
        Assert.True(controller.Hide().Success);
        var showWithoutWindows = controller.Show();

        Assert.True(showWithoutWindows.Success);
        Assert.Null(showWithoutWindows.Error);
        Assert.Empty(native.RegionCalls);
    }

    [Fact]
    public void ShowStopsBackgroundMonitor()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, ShortPollIntervalMs);
        Assert.True(controller.Hide().Success);
        WaitUntil(() => native.GetRegion(primary) is not null);
        Assert.True(controller.Show().Success);
        Assert.Null(native.GetRegion(primary));

        var callCountAfterShow = native.RegionCalls.Length;

        // 监视已停止：等待数个轮询间隔后再改变状态，不应再出现裁剪/清除调用。
        native.SetCollapsed(primary, false);
        Thread.Sleep(80);
        native.SetCollapsed(primary, true);
        Thread.Sleep(80);

        Assert.Equal(callCountAfterShow, native.RegionCalls.Length);
    }

    [Fact]
    public void ToggleSwitchesBetweenHiddenModeAndNormalMode()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);

        // 正常模式 → 隐藏模式：连续稳定后裁剪收起任务栏。
        var enter = controller.Toggle();
        CompleteInitialStabilization(controller);
        Assert.True(enter.Success);
        Assert.Single(native.RegionCalls);
        Assert.NotNull(native.GetRegion(primary));

        // 隐藏模式 → 显示：清除区域并退出隐藏模式。
        var exit = controller.Toggle();
        Assert.True(exit.Success);
        Assert.Equal(2, native.RegionCalls.Length);
        Assert.Null(native.GetRegion(primary));

        // 退出隐藏模式后刷新不做任何事。
        native.SetCollapsed(primary, false);
        controller.RefreshForTest();
        Assert.Equal(2, native.RegionCalls.Length);

        // 再次切换 → 重新进入隐藏模式，稳定后重新裁剪。
        native.SetCollapsed(primary, true);
        var reenter = controller.Toggle();
        CompleteInitialStabilization(controller);
        Assert.True(reenter.Success);
        Assert.Equal(3, native.RegionCalls.Length);
        Assert.NotNull(native.GetRegion(primary));
    }

    [Fact]
    public void DisposeInHiddenModeClearsRegionsStopsMonitorAndRejectsActions()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        var secondary = native.AddWindow(isPrimary: false, collapsed: true);
        var controller = new TaskbarController(native, ShortPollIntervalMs);
        Assert.True(controller.Hide().Success);
        WaitUntil(() => native.GetRegion(primary) is not null && native.GetRegion(secondary) is not null);

        var firstDispose = Record.Exception(controller.Dispose);
        Assert.Null(firstDispose);
        Assert.Equal(4, native.RegionCalls.Length);
        Assert.Null(native.GetRegion(primary));
        Assert.Null(native.GetRegion(secondary));

        // 可重复调用且不抛异常。
        Assert.Null(Record.Exception(controller.Dispose));
        Assert.Equal(4, native.RegionCalls.Length);

        // 释放后监视已停止，状态变化不再裁剪/清除。
        native.SetCollapsed(primary, false);
        Thread.Sleep(80);
        native.SetCollapsed(primary, true);
        Thread.Sleep(80);
        Assert.Equal(4, native.RegionCalls.Length);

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
    public void DisposeWhenRegionUpdateThrowsSwallowsExceptionAndIsIdempotent()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);
        CompleteInitialStabilization(controller);
        Assert.Single(native.RegionCalls);
        native.RegionException = new InvalidOperationException("恢复失败");

        var exception = Record.Exception(controller.Dispose);

        Assert.Null(exception);
        Assert.Equal(2, native.RegionCalls.Length);

        // 再次释放不重复尝试恢复，也不抛异常。
        Assert.Null(Record.Exception(controller.Dispose));
        Assert.Equal(2, native.RegionCalls.Length);
    }

    [Fact]
    public void DisposeWithoutHideDoesNotEnumerateOrTrim()
    {
        var native = new FakeTaskbarNative();
        native.AddWindow(isPrimary: true, collapsed: true);
        var controller = new TaskbarController(native, LongPollIntervalMs);

        var exception = Record.Exception(controller.Dispose);

        Assert.Null(exception);
        Assert.Equal(0, native.EnumerateCalls);
        Assert.Empty(native.RegionCalls);
    }

    [Fact]
    public void HideWhenSynchronousTickThrowsRollsBackHiddenModeAndRethrows()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        var synchronousError = new InvalidOperationException("同步刷新失败");
        native.EnumerationException = synchronousError;
        using var controller = new TaskbarController(native, LongPollIntervalMs);

        var exception = Assert.Throws<InvalidOperationException>(() => controller.Hide());

        Assert.Same(synchronousError, exception);
        Assert.Empty(native.RegionCalls);
        Assert.Equal(1, native.EnumerateCalls);

        // 隐藏模式已回滚：同步刷新不做任何事（不再枚举、不裁剪）。
        controller.RefreshForTest();
        Assert.Equal(1, native.EnumerateCalls);
        Assert.Empty(native.RegionCalls);

        // 故障解除后可重新进入隐藏模式，连续稳定后裁剪收起窗口。
        native.EnumerationException = null;
        Assert.True(controller.Hide().Success);
        CompleteInitialStabilization(controller);
        Assert.Single(native.RegionCalls);
        Assert.NotNull(native.GetRegion(primary));
    }

    [Fact]
    public void HideWithoutWindowSucceedsAndTrimsWindowThatAppearsLater()
    {
        var native = new FakeTaskbarNative();
        using var controller = new TaskbarController(native, LongPollIntervalMs);

        var hide = controller.Hide();

        Assert.True(hide.Success);
        Assert.Empty(native.RegionCalls);

        var lateWindow = native.AddWindow(isPrimary: true, collapsed: true);
        RefreshTimes(controller, 3);
        Assert.Single(native.RegionCalls);
        Assert.Equal(new RegionCall(lateWindow, CollapsedRegion(FakeEdge.Bottom)), native.RegionCalls[0]);
        Assert.NotNull(native.GetRegion(lateWindow));
    }

    [Fact]
    public void RegionFailureIsRetriedOnNextTick()
    {
        var native = new FakeTaskbarNative { FailRegionCalls = 1 };
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);

        // 第 3 个 tick 首次裁剪失败：窗口暂时保持完整显示，裁剪记录不置位。
        CompleteInitialStabilization(controller);
        Assert.Single(native.RegionCalls);
        Assert.Null(native.GetRegion(primary));

        // 下一 tick 重试成功，窗口被裁剪。
        controller.RefreshForTest();
        Assert.Equal(2, native.RegionCalls.Length);
        Assert.Equal(CollapsedRegion(FakeEdge.Bottom), native.GetRegion(primary));

        // 成功后区域仍匹配，不再重复调用。
        controller.RefreshForTest();
        Assert.Equal(2, native.RegionCalls.Length);
    }

    [Fact]
    public void WindowsKeyPressClearsRegionImmediatelyAndGracePreventsImmediateRetrim()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);
        CompleteInitialStabilization(controller);
        Assert.Single(native.RegionCalls);
        Assert.NotNull(native.GetRegion(primary));

        // 只需只读检测到 Win 键按下：不等 explorer 移动矩形，立即清除裁剪区域。
        native.WindowsKeyPressed = true;
        controller.RefreshForTest();
        Assert.Equal(2, native.RegionCalls.Length);
        Assert.Null(native.GetRegion(primary));

        // 松开 Win 键后在宽限期内保持完整显示，不立即重新裁剪。
        native.WindowsKeyPressed = false;
        RefreshTimes(controller, TaskbarController.WinKeyGraceTicks - 1);
        Assert.Equal(2, native.RegionCalls.Length);
        Assert.Null(native.GetRegion(primary));

        // 宽限期满且窗口仍处于收起基准：重新裁剪，不移动窗口。
        controller.RefreshForTest();
        Assert.Equal(3, native.RegionCalls.Length);
        Assert.Equal(CollapsedRegion(FakeEdge.Bottom), native.GetRegion(primary));
        Assert.Equal(
            new TaskbarRect(0, DefaultMonitorBottom - CollapsedVisibleThickness, DefaultMonitorRight, DefaultMonitorBottom + 38),
            native.GetWindowRect(primary));
    }

    [Fact]
    public void RegionResetByExplorerIsDetectedAndReapplied()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, LongPollIntervalMs);
        Assert.True(controller.Hide().Success);
        CompleteInitialStabilization(controller);
        Assert.Single(native.RegionCalls);
        Assert.Equal(CollapsedRegion(FakeEdge.Bottom), native.GetRegion(primary));

        // 模拟 explorer 自行清除/重置了窗口区域：下一 tick 只读校验发现区域缺失并补设。
        native.ResetRegionExternally(primary);
        Assert.Null(native.GetRegion(primary));
        controller.RefreshForTest();
        Assert.Equal(2, native.RegionCalls.Length);
        Assert.Equal(new RegionCall(primary, CollapsedRegion(FakeEdge.Bottom)), native.RegionCalls[1]);
        Assert.Equal(CollapsedRegion(FakeEdge.Bottom), native.GetRegion(primary));

        // 补设成功后不重复调用。
        controller.RefreshForTest();
        Assert.Equal(2, native.RegionCalls.Length);
    }

    [Fact]
    public void BackgroundMonitorSyncsStateChangesAtShortInterval()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        using var controller = new TaskbarController(native, ShortPollIntervalMs);
        Assert.True(controller.Hide().Success);
        WaitUntil(() => native.GetRegion(primary) is not null);

        // 展开（Win 键/开始菜单唤出）：后台线程清除裁剪区域。
        native.SetCollapsed(primary, false);
        WaitUntil(() => native.GetRegion(primary) is null);

        // 再次收起回到基准：后台线程重新裁剪。
        native.SetCollapsed(primary, true);
        WaitUntil(() => native.GetRegion(primary) is not null);

        // explorer 重启出现新句柄：后台线程自动发现并裁剪。
        native.RemoveAllWindows();
        var restarted = native.AddWindow(isPrimary: false, collapsed: true);
        WaitUntil(() => native.GetRegion(restarted) is not null);

        Assert.True(controller.Show().Success);
        Assert.Null(native.GetRegion(restarted));
    }

    [Fact]
    public void GetActionsExposesStableIdsDisplayNamesAndNullDescriptions()
    {
        var native = new FakeTaskbarNative();
        using var extension = new TaskbarExtension(new TaskbarController(native, LongPollIntervalMs));

        var actions = extension.GetActions().ToArray();

        Assert.Equal(ExpectedActionIds, actions.Select(action => action.Id).ToArray());
        Assert.Equal(ExpectedActionDisplayNames, actions.Select(action => action.DisplayName).ToArray());
        Assert.All(actions, action => Assert.Null(action.Description));
    }

    [Fact]
    public void HideActionWithZeroTargetWindowEntersHiddenModeAndTrimsCollapsedOnly()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        var expandedSecondary = native.AddWindow(isPrimary: false, collapsed: false);
        var controller = new TaskbarController(native, LongPollIntervalMs);
        using var extension = new TaskbarExtension(controller);
        var hideAction = extension.GetActions().Single(action => action.Id == "hide");
        var context = new ExtensionActionContext
        {
            TargetWindow = IntPtr.Zero,
        };

        // 成功路径正常返回、不抛异常；TargetWindow 为 0 时同样正常进入隐藏模式。
        var exception = Record.Exception(() => hideAction.Execute(context));
        CompleteInitialStabilization(controller);

        Assert.Null(exception);
        Assert.Contains(new RegionCall(primary, CollapsedRegion(FakeEdge.Bottom)), native.RegionCalls);
        Assert.DoesNotContain(native.RegionCalls, call => call.Handle == expandedSecondary);
        Assert.NotNull(native.GetRegion(primary));
        Assert.Null(native.GetRegion(expandedSecondary));
    }

    [Fact]
    public void ShowAndToggleActionsSucceedWithoutThrowing()
    {
        var native = new FakeTaskbarNative();
        var primary = native.AddWindow(isPrimary: true, collapsed: true);
        var controller = new TaskbarController(native, LongPollIntervalMs);
        using var extension = new TaskbarExtension(controller);
        var actions = extension.GetActions().ToDictionary(action => action.Id);
        var context = new ExtensionActionContext { TargetWindow = IntPtr.Zero };

        // 未处于隐藏模式时 show 幂等成功且不调用区域操作。
        Assert.Null(Record.Exception(() => actions["show"].Execute(context)));
        Assert.Empty(native.RegionCalls);

        // toggle 进入隐藏模式：连续稳定后裁剪收起窗口。
        Assert.Null(Record.Exception(() => actions["toggle"].Execute(context)));
        CompleteInitialStabilization(controller);
        Assert.Contains(new RegionCall(primary, CollapsedRegion(FakeEdge.Bottom)), native.RegionCalls);
        Assert.NotNull(native.GetRegion(primary));

        // 再次 toggle 退出隐藏模式：清除区域。
        Assert.Null(Record.Exception(() => actions["toggle"].Execute(context)));
        Assert.Contains(new RegionCall(primary, null), native.RegionCalls);
        Assert.Null(native.GetRegion(primary));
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
        Assert.Empty(native.RegionCalls);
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
        var controller = new TaskbarController(native, LongPollIntervalMs);
        var extension = new TaskbarExtension(controller);
        var hideAction = extension.GetActions().Single(action => action.Id == "hide");
        hideAction.Execute(new ExtensionActionContext());
        CompleteInitialStabilization(controller);
        Assert.Contains(new RegionCall(primary, CollapsedRegion(FakeEdge.Bottom)), native.RegionCalls);
        Assert.NotNull(native.GetRegion(primary));

        extension.Dispose();
        extension.Dispose();

        Assert.Equal(2, native.RegionCalls.Length);
        Assert.Contains(new RegionCall(primary, null), native.RegionCalls);
        Assert.Null(native.GetRegion(primary));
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
    /// 确定性驱动指定次数的同步刷新（每次等价于后台线程的一个 tick）。
    /// </summary>
    /// <param name="controller">任务栏控制器。</param>
    /// <param name="count">刷新次数。</param>
    private static void RefreshTimes(TaskbarController controller, int count)
    {
        for (var i = 0; i < count; i++)
        {
            controller.RefreshForTest();
        }
    }

    /// <summary>
    /// 进入隐藏模式后（<c>Hide()</c> 已同步执行第 1 个 tick）再驱动 2 次刷新，
    /// 使收起窗口连续稳定 3 个 tick 后按基准设置裁剪区域。
    /// </summary>
    /// <param name="controller">任务栏控制器。</param>
    private static void CompleteInitialStabilization(TaskbarController controller)
    {
        RefreshTimes(controller, 2);
    }

    /// <summary>
    /// 计算给定边缘收起状态下的期望裁剪区域（窗口相对坐标，只裁屏幕内残留厚度）。
    /// </summary>
    /// <param name="edge">任务栏贴靠的屏幕边缘。</param>
    /// <param name="thickness">收起时屏幕内的可见残留厚度（默认 2px）。</param>
    /// <returns>期望的窗口相对坐标裁剪区域。</returns>
    private static TaskbarRect CollapsedRegion(FakeEdge edge, int thickness = CollapsedVisibleThickness)
    {
        return edge switch
        {
            FakeEdge.Bottom => new TaskbarRect(0, thickness, DefaultMonitorRight, 40),
            FakeEdge.Top => new TaskbarRect(0, 0, DefaultMonitorRight, 40 - thickness),
            FakeEdge.Left => new TaskbarRect(0, 0, 40 - thickness, DefaultMonitorBottom),
            _ => new TaskbarRect(thickness, 0, 40, DefaultMonitorBottom),
        };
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
    /// 一次 <see cref="ITaskbarNative.SetTaskbarWindowRegion"/> 调用的记录。
    /// </summary>
    /// <param name="Handle">任务栏窗口句柄。</param>
    /// <param name="Region">设置的窗口相对坐标裁剪区域；<see langword="null"/> 表示清除区域。</param>
    private readonly record struct RegionCall(IntPtr Handle, TaskbarRect? Region);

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
    /// 贴靠边缘、收起/展开状态与裁剪区域，光标坐标、Win 键状态、自动隐藏开关，并记录裁剪区域调用序列，
    /// 模拟后台线程与同步刷新并发访问。
    /// </summary>
    private sealed class FakeTaskbarNative : ITaskbarNative
    {
        private readonly object _sync = new();
        private readonly Dictionary<IntPtr, FakeWindow> _windows = [];
        private readonly HashSet<IntPtr> _excludedFromEnumeration = [];
        private readonly List<RegionCall> _regionCalls = [];
        private int _nextHandle = 1;
        private int _enumerateCalls;
        private bool _autoHideEnabled = true;
        private bool _windowsKeyPressed;
        private int _cursorX = 500;
        private int _cursorY = 500;
        private Exception? _enumerationException;
        private Exception? _regionException;
        private int _failRegionCalls;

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

        public bool WindowsKeyPressed
        {
            get
            {
                lock (_sync)
                {
                    return _windowsKeyPressed;
                }
            }

            set
            {
                lock (_sync)
                {
                    _windowsKeyPressed = value;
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

        public Exception? RegionException
        {
            get
            {
                lock (_sync)
                {
                    return _regionException;
                }
            }

            set
            {
                lock (_sync)
                {
                    _regionException = value;
                }
            }
        }

        public int FailRegionCalls
        {
            get
            {
                lock (_sync)
                {
                    return _failRegionCalls;
                }
            }

            set
            {
                lock (_sync)
                {
                    _failRegionCalls = value;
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

        public RegionCall[] RegionCalls
        {
            get
            {
                lock (_sync)
                {
                    return [.. _regionCalls];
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

        public IntPtr[] GetAllWindows()
        {
            lock (_sync)
            {
                return [.. _windows.Keys];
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

        public void SetMonitorRect(IntPtr handle, int left, int top, int right, int bottom)
        {
            lock (_sync)
            {
                var window = FindWindowLocked(handle);
                window.MonitorLeft = left;
                window.MonitorTop = top;
                window.MonitorRight = right;
                window.MonitorBottom = bottom;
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

        public TaskbarRect? GetRegion(IntPtr handle)
        {
            lock (_sync)
            {
                return FindWindowLocked(handle).Region;
            }
        }

        public bool GetVisible(IntPtr handle)
        {
            lock (_sync)
            {
                return FindWindowLocked(handle).Visible;
            }
        }

        public void ResetRegionExternally(IntPtr handle)
        {
            lock (_sync)
            {
                FindWindowLocked(handle).Region = null;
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
                _excludedFromEnumeration.Clear();
            }
        }

        public void SetExcludedFromEnumeration(IntPtr handle, bool excluded)
        {
            lock (_sync)
            {
                if (excluded)
                {
                    _excludedFromEnumeration.Add(handle);
                }
                else
                {
                    _excludedFromEnumeration.Remove(handle);
                }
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

                return _windows.Values
                    .Where(window => !_excludedFromEnumeration.Contains(window.Handle))
                    .Select(window => new TaskbarWindow(window.Handle, window.IsPrimary))
                    .ToArray();
            }
        }

        public bool TryGetTaskbarWindow(IntPtr windowHandle, out TaskbarWindow window)
        {
            lock (_sync)
            {
                if (_windows.TryGetValue(windowHandle, out var existing))
                {
                    window = new TaskbarWindow(existing.Handle, existing.IsPrimary);
                    return true;
                }

                window = default;
                return false;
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

        public bool SetTaskbarWindowRegion(IntPtr windowHandle, TaskbarRect? region)
        {
            lock (_sync)
            {
                _regionCalls.Add(new RegionCall(windowHandle, region));
                if (_regionException is not null)
                {
                    throw _regionException;
                }

                if (_failRegionCalls > 0)
                {
                    _failRegionCalls--;
                    return false;
                }

                if (!_windows.TryGetValue(windowHandle, out var window))
                {
                    return false;
                }

                window.Region = region;
                return true;
            }
        }

        public bool IsTaskbarWindowRegionApplied(IntPtr windowHandle, TaskbarRect region)
        {
            lock (_sync)
            {
                return _windows.TryGetValue(windowHandle, out var window) && window.Region == region;
            }
        }

        public bool IsWindowsKeyPressed()
        {
            lock (_sync)
            {
                return _windowsKeyPressed;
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
                Visible = true;
                SetCollapsed(collapsed);
            }

            public IntPtr Handle { get; }

            public bool IsPrimary { get; }

            public FakeEdge Edge { get; }

            public bool Collapsed { get; private set; }

            public bool Visible { get; set; }

            public TaskbarRect? Region { get; set; }

            public int MonitorLeft { get; set; }

            public int MonitorTop { get; set; }

            public int MonitorRight { get; set; }

            public int MonitorBottom { get; set; }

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
