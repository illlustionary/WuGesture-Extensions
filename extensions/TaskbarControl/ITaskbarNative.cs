// SPDX-License-Identifier: AGPL-3.0-only

namespace WuGesture.Extensions.TaskbarControl;

/// <summary>
/// 任务栏顶层窗口的轻量描述：窗口句柄与是否为主任务栏。
/// </summary>
/// <param name="Handle">任务栏顶层窗口句柄。</param>
/// <param name="IsPrimary">是否为 <c>Shell_TrayWnd</c> 主任务栏；<see langword="false"/> 表示 <c>Shell_SecondaryTrayWnd</c> 副任务栏。</param>
internal readonly record struct TaskbarWindow(IntPtr Handle, bool IsPrimary);

/// <summary>
/// 抽象任务栏窗口的实时枚举、可见性查询与显隐操作，便于核心逻辑脱离 Win32 做单元测试。
/// </summary>
internal interface ITaskbarNative
{
    /// <summary>
    /// 实时枚举当前所有任务栏顶层窗口（主任务栏与副任务栏），包括当前被隐藏的窗口。
    /// 实现不得缓存句柄，以便 explorer 重启后仍能工作。
    /// </summary>
    IReadOnlyList<TaskbarWindow> FindTaskbarWindows();

    /// <summary>
    /// 返回指定任务栏窗口当前是否可见。
    /// </summary>
    /// <param name="windowHandle">任务栏窗口句柄。</param>
    bool IsVisible(IntPtr windowHandle);

    /// <summary>
    /// 隐藏指定任务栏窗口。
    /// </summary>
    /// <param name="windowHandle">任务栏窗口句柄。</param>
    void HideWindow(IntPtr windowHandle);

    /// <summary>
    /// 显示指定任务栏窗口。
    /// </summary>
    /// <param name="windowHandle">任务栏窗口句柄。</param>
    void ShowWindow(IntPtr windowHandle);
}
