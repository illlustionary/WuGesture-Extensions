// SPDX-License-Identifier: AGPL-3.0-only

using System.Runtime.InteropServices;

namespace WuGesture.Extensions.TaskbarControl;

/// <summary>
/// 基于 Win32 窗口 API 的默认 <see cref="ITaskbarNative"/> 实现。
/// 仅使用只读枚举/状态查询与窗口级区域操作（<c>EnumWindows</c>、<c>GetClassName</c>、<c>GetWindowRect</c>、
/// <c>MonitorFromWindow</c>、<c>GetMonitorInfoW</c>、<c>SetWindowRgn</c>、<c>CreateRectRgn</c>、<c>DeleteObject</c>、
/// <c>SHAppBarMessage(ABM_GETSTATE)</c>），不发送可能阻塞的窗口消息、不注入 DLL、不安装钩子、
/// 不写注册表/系统设置、不联网、不要求管理员权限。
/// </summary>
internal sealed class Win32TaskbarNative : ITaskbarNative
{
    private const string PrimaryTaskbarClassName = "Shell_TrayWnd";
    private const string SecondaryTaskbarClassName = "Shell_SecondaryTrayWnd";
    private const int ClassNameCapacity = 256;

    private const uint AbmGetState = 0x00000004;
    private const ulong AbsAutoHide = 0x00000001;
    private const uint MonitorDefaultToNearest = 2;

    private const int ClipInset = 2;
    private const int CollapsedThicknessThreshold = 4;

    private static readonly uint AppBarDataSize = (uint)Marshal.SizeOf<APPBARDATA>();
    private static readonly uint MonitorInfoSize = (uint)Marshal.SizeOf<MONITORINFO>();

    // 静态字段持有回调委托引用，防止枚举期间被 GC 回收导致回调地址失效。
    private static readonly EnumWindowsProc EnumWindowsCallbackDelegate = EnumWindowsCallback;

    /// <inheritdoc />
    public IReadOnlyList<TaskbarWindow> FindTaskbarWindows()
    {
        var windows = new List<TaskbarWindow>();
        var stateHandle = GCHandle.Alloc(windows);
        try
        {
            // EnumWindows 按 Z 序枚举所有顶层窗口，包括当前被隐藏或收起在屏幕外的窗口。
            _ = EnumWindowsNative(EnumWindowsCallbackDelegate, GCHandle.ToIntPtr(stateHandle));
        }
        finally
        {
            stateHandle.Free();
        }

        return windows;
    }

    /// <inheritdoc />
    public bool IsAutoHideEnabled()
    {
        var data = new APPBARDATA { cbSize = AppBarDataSize };
        var state = SHAppBarMessageNative(AbmGetState, ref data);
        return (state.ToUInt64() & AbsAutoHide) != 0;
    }

    /// <inheritdoc />
    public bool IsTaskbarCollapsed(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero || !GetWindowRectNative(windowHandle, out var rect))
        {
            return false;
        }

        var windowWidth = rect.Right - rect.Left;
        var windowHeight = rect.Bottom - rect.Top;
        if (windowWidth <= 0 || windowHeight <= 0)
        {
            return false;
        }

        var monitorHandle = MonitorFromWindowNative(windowHandle, MonitorDefaultToNearest);
        if (monitorHandle == IntPtr.Zero)
        {
            return false;
        }

        var monitorInfo = new MONITORINFO { cbSize = MonitorInfoSize };
        if (!GetMonitorInfoNative(monitorHandle, ref monitorInfo))
        {
            return false;
        }

        // 与显示器工作区求交集，取任务栏在屏幕内的可见厚度：
        // 宽 >= 高视为水平任务栏（上/下边缘），比较交集高度；否则视为垂直任务栏（左/右边缘），比较交集宽度。
        var workArea = monitorInfo.rcWork;
        var visibleLeft = Math.Max(rect.Left, workArea.Left);
        var visibleTop = Math.Max(rect.Top, workArea.Top);
        var visibleRight = Math.Min(rect.Right, workArea.Right);
        var visibleBottom = Math.Min(rect.Bottom, workArea.Bottom);
        var visibleWidth = Math.Max(0, visibleRight - visibleLeft);
        var visibleHeight = Math.Max(0, visibleBottom - visibleTop);
        var visibleThickness = windowWidth >= windowHeight ? visibleHeight : visibleWidth;
        return visibleThickness <= CollapsedThicknessThreshold;
    }

    /// <inheritdoc />
    public bool ClipTaskbar(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero || !GetWindowRectNative(windowHandle, out var rect))
        {
            return false;
        }

        var windowWidth = rect.Right - rect.Left;
        var windowHeight = rect.Bottom - rect.Top;
        if (windowWidth <= ClipInset * 2 || windowHeight <= ClipInset * 2)
        {
            // 窗口过小（例如 explorer 重建期间的瞬间尺寸）时跳过，避免创建无效区域。
            return false;
        }

        var region = CreateRectRgnNative(
            ClipInset,
            ClipInset,
            windowWidth - ClipInset,
            windowHeight - ClipInset);
        if (region == IntPtr.Zero)
        {
            return false;
        }

        // SetWindowRgn 成功时区域所有权归系统，之后由系统释放；失败时区域仍归调用方，必须自行 DeleteObject。
        if (SetWindowRgnNative(windowHandle, region, true) == 0)
        {
            _ = DeleteObjectNative(region);
            return false;
        }

        return true;
    }

    /// <inheritdoc />
    public void RestoreTaskbar(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero)
        {
            return;
        }

        // 传入 IntPtr.Zero 清除窗口区域，窗口恢复完整矩形；原区域由系统释放。
        _ = SetWindowRgnNative(windowHandle, IntPtr.Zero, true);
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

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    // 说明：托管方法名统一带 Native 后缀以避免与 <see cref="ITaskbarNative"/> 成员重名，
    // 因此每个 DllImport 都必须显式用 EntryPoint 指向对应 DLL 的真实导出函数名；
    // 漏写时运行时会按托管方法名查找（如 EnumWindowsNative）并抛出 EntryPointNotFoundException。
    // 说明：EnumWindows 的唯一回调参数是托管委托，LibraryImport 源生成器不支持直接封送委托；
    // 同时多个函数跨 user32/gdi32/shell32 三个 DLL，统一保留 DllImport 并局部抑制 SYSLIB1054。
#pragma warning disable SYSLIB1054 // 见上方说明：回调委托封送限制与跨多 DLL 的显式入口点映射，统一保留 DllImport。
    [DllImport("user32.dll", EntryPoint = "EnumWindows", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindowsNative(EnumWindowsProc enumFunc, IntPtr lParam);

    // user32.dll 只导出 GetClassNameW / GetClassNameA：EntryPoint 写基名，由 CharSet.Unicode
    // 按 DllImport 规则解析到 GetClassNameW（ExactSpelling 保持默认 false）。
    [DllImport("user32.dll", EntryPoint = "GetClassName", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassNameNative(IntPtr windowHandle, [Out] char[] className, int maxCount);

    [DllImport("user32.dll", EntryPoint = "GetWindowRect", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRectNative(IntPtr windowHandle, out RECT rect);

    [DllImport("user32.dll", EntryPoint = "MonitorFromWindow", ExactSpelling = true)]
    private static extern IntPtr MonitorFromWindowNative(IntPtr windowHandle, uint flags);

    // user32.dll 只导出 GetMonitorInfoW / GetMonitorInfoA，显式指向 Unicode 版本并关闭后缀搜索。
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoNative(IntPtr monitorHandle, ref MONITORINFO monitorInfo);

    [DllImport("user32.dll", EntryPoint = "SetWindowRgn", ExactSpelling = true, SetLastError = true)]
    private static extern int SetWindowRgnNative(
        IntPtr windowHandle,
        IntPtr regionHandle,
        [MarshalAs(UnmanagedType.Bool)] bool redraw);

    [DllImport("gdi32.dll", EntryPoint = "CreateRectRgn", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr CreateRectRgnNative(int left, int top, int right, int bottom);

    [DllImport("gdi32.dll", EntryPoint = "DeleteObject", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObjectNative(IntPtr gdiObject);

    // shell32.dll 的 SHAppBarMessage 导出名无 A/W 后缀；ABM_GETSTATE 仅只读查询任务栏自动隐藏状态。
    [DllImport("shell32.dll", EntryPoint = "SHAppBarMessage", ExactSpelling = true, SetLastError = true)]
    private static extern UIntPtr SHAppBarMessageNative(uint message, ref APPBARDATA data);
#pragma warning restore SYSLIB1054
}
