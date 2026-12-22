// SPDX-License-Identifier: AGPL-3.0-only

namespace WuGesture.Extensions.TaskbarControl;

/// <summary>
/// 任务栏顶层窗口的轻量描述：窗口句柄与是否为主任务栏。
/// </summary>
/// <param name="Handle">任务栏顶层窗口句柄。</param>
/// <param name="IsPrimary">是否为 <c>Shell_TrayWnd</c> 主任务栏；<see langword="false"/> 表示 <c>Shell_SecondaryTrayWnd</c> 副任务栏。</param>
internal readonly record struct TaskbarWindow(IntPtr Handle, bool IsPrimary);

/// <summary>
/// 抽象任务栏窗口的实时枚举、系统自动隐藏状态查询、收起判定与窗口区域裁剪/恢复，
/// 便于核心逻辑脱离 Win32 做单元测试。实现均为只读查询或窗口级区域操作，不修改系统设置或注册表。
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
    /// 按窗口矩形与所在显示器工作区的交集厚度判断指定任务栏窗口当前是否处于自动隐藏的「收起」状态。
    /// </summary>
    /// <param name="windowHandle">任务栏窗口句柄。</param>
    bool IsTaskbarCollapsed(IntPtr windowHandle);

    /// <summary>
    /// 将指定任务栏窗口的窗口区域向内裁剪，裁掉自动隐藏收起时的残留边线/白条。
    /// 成功后区域所有权归系统，调用方无需也不得释放区域句柄。
    /// </summary>
    /// <param name="windowHandle">任务栏窗口句柄。</param>
    /// <returns>成功设置窗口区域时返回 <see langword="true"/>；窗口过小、句柄无效或系统调用失败时返回 <see langword="false"/>。</returns>
    bool ClipTaskbar(IntPtr windowHandle);

    /// <summary>
    /// 清除指定任务栏窗口的裁剪区域，恢复完整显示。
    /// </summary>
    /// <param name="windowHandle">任务栏窗口句柄。</param>
    void RestoreTaskbar(IntPtr windowHandle);
}
