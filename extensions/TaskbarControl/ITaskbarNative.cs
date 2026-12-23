// SPDX-License-Identifier: AGPL-3.0-only

namespace WuGesture.Extensions.TaskbarControl;

/// <summary>
/// 任务栏顶层窗口的轻量描述：窗口句柄与是否为主任务栏。
/// </summary>
/// <param name="Handle">任务栏顶层窗口句柄。</param>
/// <param name="IsPrimary">是否为 <c>Shell_TrayWnd</c> 主任务栏；<see langword="false"/> 表示 <c>Shell_SecondaryTrayWnd</c> 副任务栏。</param>
internal readonly record struct TaskbarWindow(IntPtr Handle, bool IsPrimary);

/// <summary>
/// 屏幕坐标系下的矩形区域（像素）：窗口矩形或显示器 <c>rcMonitor</c> 矩形。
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
/// 抽象任务栏窗口的实时枚举、系统自动隐藏状态只读查询、窗口几何/光标查询与窗口位置移动，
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
    /// 将指定任务栏窗口移动到屏幕坐标 (<paramref name="left"/>, <paramref name="top"/>)，
    /// 保持窗口大小与 Z 序不变，且不激活窗口、不向窗口发送 <c>WM_WINDOWPOSCHANGING</c>
    /// （以便 explorer 不会立即把窗口重置回原位）。
    /// </summary>
    /// <param name="windowHandle">任务栏窗口句柄。</param>
    /// <param name="left">目标窗口左边界（屏幕坐标）。</param>
    /// <param name="top">目标窗口上边界（屏幕坐标）。</param>
    /// <returns>移动成功时返回 <see langword="true"/>；否则返回 <see langword="false"/>。</returns>
    bool MoveTaskbarWindow(IntPtr windowHandle, int left, int top);

    /// <summary>
    /// 读取当前鼠标光标的屏幕坐标（像素）。
    /// </summary>
    /// <returns>光标屏幕坐标；查询失败时返回远离任何显示器范围的坐标，避免被误判为贴边。</returns>
    (int X, int Y) GetCursorPosition();
}
