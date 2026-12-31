// SPDX-License-Identifier: AGPL-3.0-only

using System.Reflection;
using System.Runtime.InteropServices;
using WuGesture.Extensions.TaskbarControl;
using Xunit;

namespace WuGesture.Extensions.Tests;

/// <summary>
/// 默认 Win32 原生实现的回归测试：校验 <see cref="Win32TaskbarNative"/> 的所有 <c>DllImport</c>
/// 入口点在各自声明的 DLL（user32.dll / gdi32.dll / shell32.dll）中真实存在且映射正确，
/// 并冒烟验证真实只读调用（枚举、自动隐藏状态查询、光标查询、Win 键查询、窗口/显示器矩形查询）可正常工作且不抛异常，
/// 防止入口点名写错（例如仅带 <c>Native</c> 后缀的托管方法名）在运行时才以
/// <see cref="EntryPointNotFoundException"/> 暴露。测试只读，不移动任何真实任务栏窗口。
/// </summary>
public sealed class Win32TaskbarNativeTests
{
    private static readonly (string MethodName, string DllName, string ExportName)[] ExpectedImports =
    [
        ("EnumWindowsNative", "user32.dll", "EnumWindows"),
        ("GetClassNameNative", "user32.dll", "GetClassNameW"),
        ("GetWindowRectNative", "user32.dll", "GetWindowRect"),
        ("MonitorFromWindowNative", "user32.dll", "MonitorFromWindow"),
        ("GetMonitorInfoNative", "user32.dll", "GetMonitorInfoW"),
        ("SetWindowRgnNative", "user32.dll", "SetWindowRgn"),
        ("GetWindowRgnNative", "user32.dll", "GetWindowRgn"),
        ("GetAsyncKeyStateNative", "user32.dll", "GetAsyncKeyState"),
        ("GetCursorPosNative", "user32.dll", "GetCursorPos"),
        ("CreateRectRgnNative", "gdi32.dll", "CreateRectRgn"),
        ("GetRgnBoxNative", "gdi32.dll", "GetRgnBox"),
        ("DeleteObjectNative", "gdi32.dll", "DeleteObject"),
        ("SHAppBarMessageNative", "shell32.dll", "SHAppBarMessage"),
    ];

    [Fact]
    public void AllDllImportEntryPointsExistInDeclaredLibraries()
    {
        var dllImportMethods = typeof(Win32TaskbarNative)
            .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Select(method => (Method: method, DllImport: method.GetCustomAttribute<DllImportAttribute>()))
            .Where(item => item.DllImport is not null)
            .ToArray();

        Assert.NotEmpty(dllImportMethods);

        // 所有 DllImport 方法都必须显式登记在预期映射中，避免新增入口点漏测。
        Assert.Equal(
            ExpectedImports.Select(import => import.MethodName).OrderBy(name => name, StringComparer.Ordinal),
            dllImportMethods.Select(item => item.Method.Name).OrderBy(name => name, StringComparer.Ordinal));

        var loadedLibraries = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var (method, dllImport) in dllImportMethods)
            {
                var attribute = dllImport!;
                if (!loadedLibraries.TryGetValue(attribute.Value, out var libraryHandle))
                {
                    libraryHandle = NativeLibrary.Load(attribute.Value);
                    loadedLibraries[attribute.Value] = libraryHandle;
                }

                // 未显式指定 EntryPoint 时运行时会按托管方法名查找；否则按 EntryPoint 并结合
                // ExactSpelling / CharSet 规则推导实际候选导出名。
                var entryPoint = string.IsNullOrEmpty(attribute.EntryPoint) ? method.Name : attribute.EntryPoint;
                var candidates = GetEntryPointCandidates(entryPoint, attribute);
                var resolved = candidates.FirstOrDefault(candidate => NativeLibrary.TryGetExport(libraryHandle, candidate, out _));

                Assert.False(
                    string.IsNullOrEmpty(resolved),
                    $"{method.Name} 的入口点候选 {string.Join(" / ", candidates)} 均不存在于 {attribute.Value}。");

                var expected = ExpectedImports.Single(import => import.MethodName == method.Name);
                Assert.True(
                    string.Equals(expected.DllName, attribute.Value, StringComparison.OrdinalIgnoreCase),
                    $"{method.Name} 声明在 {attribute.Value}，预期为 {expected.DllName}。");
                Assert.Equal(expected.ExportName, resolved);
            }

            // 关键导出显式列出，确保新方案依赖的窗口区域裁剪、区域校验、Win 键预判与光标查询入口不会漏测。
            foreach (var exportName in new[] { "SetWindowRgn", "GetWindowRgn", "GetRgnBox", "CreateRectRgn", "DeleteObject", "GetAsyncKeyState", "GetCursorPos", "GetMonitorInfoW", "GetClassNameW" })
            {
                Assert.Contains(ExpectedImports, import => string.Equals(import.ExportName, exportName, StringComparison.Ordinal));
            }
        }
        finally
        {
            foreach (var libraryHandle in loadedLibraries.Values)
            {
                NativeLibrary.Free(libraryHandle);
            }
        }
    }

    [Fact]
    public void FindTaskbarWindowsReturnsNonNullListWithoutThrowing()
    {
        // 只读取并枚举任务栏窗口，不调用 SetTaskbarWindowRegion，避免影响运行测试的桌面环境。
        var native = new Win32TaskbarNative();
        IReadOnlyList<TaskbarWindow>? windows = null;

        var exception = Record.Exception(() => windows = native.FindTaskbarWindows());

        Assert.Null(exception);
        Assert.NotNull(windows);
        Assert.All(windows!, window => Assert.NotEqual(IntPtr.Zero, window.Handle));
    }

    [Fact]
    public void IsAutoHideEnabledReturnsBoolWithoutThrowing()
    {
        // 只读查询 ABM_GETSTATE；不断言具体值，避免受 CI / 桌面环境影响。
        var native = new Win32TaskbarNative();
        bool? result = null;

        var exception = Record.Exception(() => result = native.IsAutoHideEnabled());

        Assert.Null(exception);
        Assert.NotNull(result);
    }

    [Fact]
    public void GetCursorPositionDoesNotThrow()
    {
        // 只读查询当前光标位置；不断言具体坐标，避免受 CI / 桌面环境影响。
        var native = new Win32TaskbarNative();
        (int X, int Y)? position = null;

        var exception = Record.Exception(() => position = native.GetCursorPosition());

        Assert.Null(exception);
        Assert.NotNull(position);
    }

    [Fact]
    public void IsWindowsKeyPressedReturnsBoolWithoutThrowing()
    {
        // 只读查询左/右 Win 键状态（含「自上次查询以来按过」低位）；不断言具体值，避免受桌面环境影响。
        var native = new Win32TaskbarNative();
        bool? result = null;

        var exception = Record.Exception(() => result = native.IsWindowsKeyPressed());

        Assert.Null(exception);
        Assert.NotNull(result);
    }

    [Fact]
    public void TryGetTaskbarWindowRecognizesDiscoveredWindowsAndRejectsZeroHandle()
    {
        // 仅对真实找到的任务栏窗口做只读类名校验；没有任务栏窗口（如无桌面会话）时直接通过。
        var native = new Win32TaskbarNative();
        var windows = native.FindTaskbarWindows();

        Assert.False(native.TryGetTaskbarWindow(IntPtr.Zero, out _));
        foreach (var window in windows)
        {
            var recognized = native.TryGetTaskbarWindow(window.Handle, out var cached);

            Assert.True(recognized, $"无法识别任务栏窗口 0x{window.Handle.ToInt64():X}。");
            Assert.Equal(window.Handle, cached.Handle);
            Assert.Equal(window.IsPrimary, cached.IsPrimary);
        }
    }

    [Fact]
    public void TryGetTaskbarBoundsForDiscoveredWindowsReturnsTrueWithNonZeroRectangle()
    {
        // 仅对真实找到的任务栏窗口做只读矩形查询；没有任务栏窗口（如无桌面会话）时直接通过。
        var native = new Win32TaskbarNative();
        var windows = native.FindTaskbarWindows();

        foreach (var window in windows)
        {
            var found = native.TryGetTaskbarBounds(window.Handle, out var bounds);

            Assert.True(found, $"无法查询任务栏窗口 0x{window.Handle.ToInt64():X} 的矩形。");
            Assert.True(bounds.Window.Right > bounds.Window.Left, $"任务栏窗口 0x{window.Handle.ToInt64():X} 宽度应为正。");
            Assert.True(bounds.Window.Bottom > bounds.Window.Top, $"任务栏窗口 0x{window.Handle.ToInt64():X} 高度应为正。");
            Assert.True(bounds.Monitor.Right > bounds.Monitor.Left, $"显示器矩形宽度应为正：{bounds.Monitor}。");
            Assert.True(bounds.Monitor.Bottom > bounds.Monitor.Top, $"显示器矩形高度应为正：{bounds.Monitor}。");
        }
    }

    /// <summary>
    /// 按 <c>DllImport</c> 语义列出运行时会尝试的实际导出名：<c>ExactSpelling = true</c> 只用入口点名；
    /// 否则按 <c>CharSet</c> 追加后缀（Unicode 为 <c>W</c>，Ansi/未指定为 <c>A</c>，Auto 两者皆试），
    /// 并保留不带后缀的名称作为回退。
    /// </summary>
    /// <param name="entryPoint">入口点基名（<c>EntryPoint</c> 或托管方法名）。</param>
    /// <param name="dllImport">该方法的 <see cref="DllImportAttribute"/>。</param>
    /// <returns>按尝试顺序排列的候选导出名。</returns>
    private static string[] GetEntryPointCandidates(string entryPoint, DllImportAttribute dllImport)
    {
        if (dllImport.ExactSpelling)
        {
            return [entryPoint];
        }

        return dllImport.CharSet switch
        {
            CharSet.Unicode => [entryPoint + "W", entryPoint],
            CharSet.Auto => [entryPoint + "W", entryPoint + "A", entryPoint],
            _ => [entryPoint + "A", entryPoint],
        };
    }
}
