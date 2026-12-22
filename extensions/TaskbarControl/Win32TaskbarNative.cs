// SPDX-License-Identifier: AGPL-3.0-only

using System.Runtime.InteropServices;

namespace WuGesture.Extensions.TaskbarControl;

/// <summary>
/// 基于 Win32 窗口 API 的默认 <see cref="ITaskbarNative"/> 实现。
/// 仅使用 <c>EnumWindows</c> / <c>GetClassName</c> / <c>IsWindowVisible</c> / <c>ShowWindow</c>，
/// 不发送可能阻塞的窗口消息、不写注册表、不联网、不要求管理员权限。
/// </summary>
internal sealed class Win32TaskbarNative : ITaskbarNative
{
    private const string PrimaryTaskbarClassName = "Shell_TrayWnd";
    private const string SecondaryTaskbarClassName = "Shell_SecondaryTrayWnd";
    private const int ClassNameCapacity = 256;
    private const int SwHide = 0;
    private const int SwShow = 5;

    // 静态字段持有回调委托引用，防止枚举期间被 GC 回收导致回调地址失效。
    private static readonly EnumWindowsProc EnumWindowsCallbackDelegate = EnumWindowsCallback;

    /// <inheritdoc />
    public IReadOnlyList<TaskbarWindow> FindTaskbarWindows()
    {
        var windows = new List<TaskbarWindow>();
        var stateHandle = GCHandle.Alloc(windows);
        try
        {
            // EnumWindows 按 Z 序枚举所有顶层窗口，包括当前被隐藏的窗口。
            _ = EnumWindowsNative(EnumWindowsCallbackDelegate, GCHandle.ToIntPtr(stateHandle));
        }
        finally
        {
            stateHandle.Free();
        }

        return windows;
    }

    /// <inheritdoc />
    public bool IsVisible(IntPtr windowHandle)
    {
        return IsWindowVisibleNative(windowHandle);
    }

    /// <inheritdoc />
    public void HideWindow(IntPtr windowHandle)
    {
        // ShowWindow 的返回值表示此前的可见状态而非成功与否，这里不关心。
        _ = ShowWindowNative(windowHandle, SwHide);
    }

    /// <inheritdoc />
    public void ShowWindow(IntPtr windowHandle)
    {
        _ = ShowWindowNative(windowHandle, SwShow);
    }

    private static bool EnumWindowsCallback(IntPtr windowHandle, IntPtr lParam)
    {
        if (GCHandle.FromIntPtr(lParam).Target is not List<TaskbarWindow> windows)
        {
            return true;
        }

        var className = GetWindowClassName(windowHandle);
        if (string.Equals(className, PrimaryTaskbarClassName, StringComparison.Ordinal))
        {
            windows.Add(new TaskbarWindow(windowHandle, IsPrimary: true));
        }
        else if (string.Equals(className, SecondaryTaskbarClassName, StringComparison.Ordinal))
        {
            windows.Add(new TaskbarWindow(windowHandle, IsPrimary: false));
        }

        // 返回 true 继续枚举其余顶层窗口。
        return true;
    }

    private static string? GetWindowClassName(IntPtr windowHandle)
    {
        var buffer = new char[ClassNameCapacity];
        var length = GetClassNameNative(windowHandle, buffer, buffer.Length);
        return length > 0 ? new string(buffer, 0, length) : null;
    }

    private delegate bool EnumWindowsProc(IntPtr windowHandle, IntPtr lParam);

    // 说明：托管方法名统一带 Native 后缀以避免与 <see cref="ITaskbarNative"/> 成员重名，
    // 因此每个 DllImport 都必须显式用 EntryPoint 指向 user32.dll 的真实导出函数名；
    // 漏写时运行时会按托管方法名查找（如 EnumWindowsNative）并抛出 EntryPointNotFoundException。
    // 说明：EnumWindows 的唯一回调参数是托管委托，LibraryImport 源生成器不支持直接封送委托，
    // 因此这里沿用 DllImport 并在局部抑制 SYSLIB1054。
#pragma warning disable SYSLIB1054 // 见上方说明：EnumWindows 回调委托无法由 LibraryImport 源生成器封送。
    [DllImport("user32.dll", EntryPoint = "EnumWindows", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindowsNative(EnumWindowsProc enumFunc, IntPtr lParam);

    // user32.dll 只导出 GetClassNameW / GetClassNameA：EntryPoint 写基名，由 CharSet.Unicode
    // 按 DllImport 规则解析到 GetClassNameW（ExactSpelling 保持默认 false）。
    [DllImport("user32.dll", EntryPoint = "GetClassName", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassNameNative(IntPtr windowHandle, [Out] char[] className, int maxCount);

    [DllImport("user32.dll", EntryPoint = "IsWindowVisible")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisibleNative(IntPtr windowHandle);

    [DllImport("user32.dll", EntryPoint = "ShowWindow")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowNative(IntPtr windowHandle, int command);
#pragma warning restore SYSLIB1054
}
