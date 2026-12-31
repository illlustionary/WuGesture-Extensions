// SPDX-License-Identifier: AGPL-3.0-only

namespace WuGesture.Extensions.TaskbarControl;

/// <summary>
/// 任务栏顶层窗口的轻量描述：窗口句柄与是否为主任务栏。
/// </summary>
/// <param name="Handle">任务栏顶层窗口句柄。</param>
/// <param name="IsPrimary">是否为 <c>Shell_TrayWnd</c> 主任务栏；<see langword="false"/> 表示 <c>Shell_SecondaryTrayWnd</c> 副任务栏。</param>
internal readonly record struct TaskbarWindow(IntPtr Handle, bool IsPrimary);

/// <summary>
/// 屏幕坐标系下的矩形区域（像素）：窗口矩形、显示器 <c>rcMonitor</c> 矩形或窗口相对坐标的裁剪区域。
/// </summary>
/// <param name="Left">左边界。</param>
/// <param name="Top">上边界。</param>
/// <param name="Right">右边界（不含）。</param>
/// <param name="Bottom">下边界（不含）。</param>
internal readonly record struct TaskbarRect(int Left, int Top, int Right, int Bottom)
{
    /// <summary>矩形宽度（像素）。</summary>
    public int Width => Right - Left;

    /// <summary>矩形高度（像素）。</summary>
    public int Height => Bottom - Top;
}

/// <summary>
/// 任务栏窗口的几何信息：窗口当前矩形与所属显示器的完整矩形（<c>rcMonitor</c>）。
/// </summary>
/// <param name="Window">任务栏窗口当前矩形。</param>
/// <param name="Monitor">任务栏窗口所属显示器的完整矩形。</param>
internal readonly record struct TaskbarBounds(TaskbarRect Window, TaskbarRect Monitor);

/// <summary>
/// 抽象任务栏窗口的实时枚举、系统自动隐藏状态只读查询、窗口几何/光标查询与窗口区域裁剪控制，
/// 便于核心逻辑脱离 Win32 做单元测试。实现不修改系统设置或注册表，不注入、不安装钩子。
/// </summary>
internal interface ITaskbarNative
{
    /// <summary>
    /// 实时枚举当前所有任务栏顶层窗口（主任务栏与副任务栏），包括当前被自动隐藏收起的窗口。
    /// 实现不得缓存句柄，以便 explorer 重启后仍能发现新窗口。
    /// </summary>
    IReadOnlyList<TaskbarWindow> FindTaskbarWindows();

    /// <summary>
    /// 直接校验指定句柄当前是否仍为任务栏顶层窗口（<c>Shell_TrayWnd</c> / <c>Shell_SecondaryTrayWnd</c>）。
    /// 用于兜底 <c>EnumWindows</c> 暂时枚举不到已知任务栏窗口的情况（例如 Windows 10 打开开始菜单期间），
    /// 避免误判窗口已消失而丢弃状态与已设置的裁剪区域。
    /// </summary>
    /// <param name="windowHandle">待校验的窗口句柄。</param>
    /// <param name="window">有效时输出对应的任务栏窗口描述。</param>
    /// <returns>句柄有效且类名匹配主/副任务栏时返回 <see langword="true"/>；否则返回 <see langword="false"/>。</returns>
    bool TryGetTaskbarWindow(IntPtr windowHandle, out TaskbarWindow window);

    /// <summary>
    /// 只读查询系统当前是否开启 Windows「自动隐藏任务栏」（<c>SHAppBarMessage(ABM_GETSTATE)</c> 含 <c>ABS_AUTOHIDE</c>）。
    /// 不修改任何系统设置或注册表。
    /// </summary>
    bool IsAutoHideEnabled();

    /// <summary>
    /// 查询指定任务栏窗口当前矩形及其所属显示器的完整矩形（<c>rcMonitor</c>）。
    /// 仅做只读查询，不移动窗口。
    /// </summary>
    /// <param name="windowHandle">任务栏窗口句柄。</param>
    /// <param name="bounds">成功时输出窗口矩形与所属显示器矩形。</param>
    /// <returns>句柄有效且查询成功时返回 <see langword="true"/>；否则返回 <see langword="false"/>。</returns>
    bool TryGetTaskbarBounds(IntPtr windowHandle, out TaskbarBounds bounds);

    /// <summary>
    /// 设置或清除指定任务栏窗口的裁剪区域（<c>SetWindowRgn</c>）。
    /// 区域使用窗口相对坐标；传入 <see langword="null"/> 时清除区域、完整显示窗口。
    /// 不改变窗口位置、宽高与可见性（窗口始终保持可见），explorer 仍可自由移动该窗口。
    /// </summary>
    /// <param name="windowHandle">任务栏窗口句柄。</param>
    /// <param name="region">窗口相对坐标的裁剪区域；<see langword="null"/> 表示清除区域。</param>
    /// <returns>设置成功时返回 <see langword="true"/>；否则返回 <see langword="false"/>。</returns>
    bool SetTaskbarWindowRegion(IntPtr windowHandle, TaskbarRect? region);

    /// <summary>
    /// 只读检查指定任务栏窗口当前是否已应用与 <paramref name="region"/> 完全一致的裁剪区域
    /// （<c>GetWindowRgn</c> + <c>GetRgnBox</c>），用于发现 explorer 自行重置或清除区域后补设。
    /// </summary>
    /// <param name="windowHandle">任务栏窗口句柄。</param>
    /// <param name="region">期望的窗口相对坐标裁剪区域。</param>
    /// <returns>当前区域存在且包围盒与期望区域完全一致时返回 <see langword="true"/>。</returns>
    bool IsTaskbarWindowRegionApplied(IntPtr windowHandle, TaskbarRect region);

    /// <summary>
    /// 只读查询 Windows 徽标键（左/右 Win）当前是否处于按下状态，或自上次查询以来是否被按过
    /// （<c>GetAsyncKeyState</c> 的最高位与最低位），用于在 explorer 滑出任务栏前提前清除裁剪区域；
    /// 最低位可捕获由触发角等在同一批 <c>SendInput</c> 中瞬间按下又抬起的模拟 Win 键。
    /// 不安装全局钩子、不修改任何状态。
    /// </summary>
    bool IsWindowsKeyPressed();

    /// <summary>
    /// 读取当前鼠标光标的屏幕坐标（像素）。
    /// </summary>
    /// <returns>光标屏幕坐标；查询失败时返回远离任何显示器范围的坐标，避免被误判为贴边。</returns>
    (int X, int Y) GetCursorPosition();
}
