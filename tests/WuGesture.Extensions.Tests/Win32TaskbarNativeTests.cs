// SPDX-License-Identifier: AGPL-3.0-only

using System.Reflection;
using System.Runtime.InteropServices;
using WuGesture.Extensions.TaskbarControl;
using Xunit;

namespace WuGesture.Extensions.Tests;

/// <summary>
/// 默认 Win32 原生实现的回归测试：校验 <see cref="Win32TaskbarNative"/> 的所有 <c>DllImport</c>
/// 入口点真实存在于 <c>user32.dll</c>，并冒烟验证真实枚举调用可正常工作，
/// 防止入口点名写错（例如仅带 <c>Native</c> 后缀的托管方法名）在运行时才以
/// <see cref="EntryPointNotFoundException"/> 暴露。
/// </summary>
public sealed class Win32TaskbarNativeTests
{
    private static readonly string[] ExpectedResolvedExports = ["EnumWindows", "GetClassNameW", "IsWindowVisible", "ShowWindow"];

    [Fact]
    public void AllDllImportEntryPointsExistInUser32()
    {
        var dllImportMethods = typeof(Win32TaskbarNative)
            .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Select(method => (Method: method, DllImport: method.GetCustomAttribute<DllImportAttribute>()))
            .Where(item => item.DllImport is not null)
            .ToArray();

        Assert.NotEmpty(dllImportMethods);

        var user32 = NativeLibrary.Load("user32.dll");
        try
        {
            var resolvedExports = new List<string>();
            foreach (var (method, dllImport) in dllImportMethods)
            {
                Assert.Equal("user32.dll", dllImport!.Value);

                // 未显式指定 EntryPoint 时运行时会按托管方法名查找，这里按同样规则取入口点基名。
                var entryPoint = string.IsNullOrEmpty(dllImport.EntryPoint) ? method.Name : dllImport.EntryPoint;
                var candidates = GetEntryPointCandidates(entryPoint, dllImport);
                var resolved = candidates.FirstOrDefault(candidate => NativeLibrary.TryGetExport(user32, candidate, out _));

                Assert.False(
                    string.IsNullOrEmpty(resolved),
                    $"{method.Name} 的入口点候选 {string.Join(" / ", candidates)} 均不存在于 user32.dll。");
                resolvedExports.Add(resolved!);
            }

            Assert.Equal(
                ExpectedResolvedExports.OrderBy(name => name, StringComparer.Ordinal),
                resolvedExports.OrderBy(name => name, StringComparer.Ordinal));
        }
        finally
        {
            NativeLibrary.Free(user32);
        }
    }

    [Fact]
    public void FindTaskbarWindowsReturnsNonNullListWithoutThrowing()
    {
        // 只读取并枚举任务栏窗口，不调用 Hide/Show，避免影响运行测试的桌面环境。
        var native = new Win32TaskbarNative();
        IReadOnlyList<TaskbarWindow>? windows = null;

        var exception = Record.Exception(() => windows = native.FindTaskbarWindows());

        Assert.Null(exception);
        Assert.NotNull(windows);
        Assert.All(windows!, window => Assert.NotEqual(IntPtr.Zero, window.Handle));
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
