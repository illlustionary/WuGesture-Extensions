// SPDX-License-Identifier: AGPL-3.0-only

using System.Runtime.InteropServices;

namespace WuGesture.Extensions.TaskbarControl;

/// <summary>
/// 基于 Win32 窗口 API 的默认 <see cref="ITaskbarNative"/> 实现。
/// 仅使用只读查询与窗口级位置调整（<c>EnumWindows</c>、<c>GetClassName</c>、<c>GetWindowRect</c>、
/// <c>MonitorFromWindow</c>、<c>GetMonitorInfoW</c>、<c>SetWindowPos</c>、<c>GetCursorPos</c>、
/// <c>SHAppBarMessage(ABM_GETSTATE)</c>），不注入 DLL、不安装钩子、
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

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoSendChanging = 0x0400;

    // 移动任务栏窗口时保持大小与 Z 序、不激活窗口，并关闭 WM_WINDOWPOSCHANGING 通知：
    // 缺少 SWP_NOSENDCHANGING 时 explorer 会立即把窗口重置回原位，偏移失效。
    private const uint MoveWindowFlags = SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpNoSendChanging;

    // 光标查询失败时返回的坐标：落在任何显示器范围之外，不会被边缘判定命中。
    private const int CursorQueryFailedCoordinate = int.MaxValue;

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
    public bool TryGetTaskbarBounds(IntPtr windowHandle, out TaskbarBounds bounds)
    {
        bounds = default;
        if (windowHandle == IntPtr.Zero || !GetWindowRectNative(windowHandle, out var rect))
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

        bounds = new TaskbarBounds(
            new TaskbarRect(rect.Left, rect.Top, rect.Right, rect.Bottom),
            new TaskbarRect(
                monitorInfo.rcMonitor.Left,
                monitorInfo.rcMonitor.Top,
                monitorInfo.rcMonitor.Right,
                monitorInfo.rcMonitor.Bottom));
        return true;
    }

    /// <inheritdoc />
    public bool MoveTaskbarWindow(IntPtr windowHandle, int left, int top)
    {
        if (windowHandle == IntPtr.Zero)
        {
            return false;
        }

        // 目标位置为屏幕坐标绝对值，宽高传 0 由 SWP_NOSIZE 忽略。
        return SetWindowPosNative(windowHandle, IntPtr.Zero, left, top, 0, 0, MoveWindowFlags);
    }

    /// <inheritdoc />
    public (int X, int Y) GetCursorPosition()
    {
        if (!GetCursorPosNative(out var point))
        {
            return (CursorQueryFailedCoordinate, CursorQueryFailedCoordinate);
        }

        return (point.X, point.Y);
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
    private struct POINT
    {
        public int X;
        public int Y;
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
    // 同时多个函数跨 user32/shell32 两个 DLL，统一保留 DllImport 并局部抑制 SYSLIB1054。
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

    [DllImport("user32.dll", EntryPoint = "MonitorFromWindow", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr MonitorFromWindowNative(IntPtr windowHandle, uint flags);

    // user32.dll 只导出 GetMonitorInfoW / GetMonitorInfoA，显式指向 Unicode 版本并关闭后缀搜索。
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoNative(IntPtr monitorHandle, ref MONITORINFO monitorInfo);

    // SetWindowPos 导出名无 A/W 后缀；ExactSpelling 避免按 CharSet 追加不存在的后缀。
    [DllImport("user32.dll", EntryPoint = "SetWindowPos", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPosNative(
        IntPtr windowHandle,
        IntPtr insertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint flags);

    // GetCursorPos 导出名无 A/W 后缀；返回当前光标屏幕坐标。
    [DllImport("user32.dll", EntryPoint = "GetCursorPos", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPosNative(out POINT point);

    // shell32.dll 的 SHAppBarMessage 导出名无 A/W 后缀；ABM_GETSTATE 仅只读查询任务栏自动隐藏状态。
    [DllImport("shell32.dll", EntryPoint = "SHAppBarMessage", ExactSpelling = true, SetLastError = true)]
    private static extern UIntPtr SHAppBarMessageNative(uint message, ref APPBARDATA data);
#pragma warning restore SYSLIB1054
}
