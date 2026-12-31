// SPDX-License-Identifier: AGPL-3.0-only

using System.Diagnostics;

namespace WuGesture.Extensions.TaskbarControl;

/// <summary>
/// 诊断日志：始终调用 <see cref="Debug.WriteLine(string)"/>；仅当环境变量
/// <c>WUGESTURE_TASKBAR_CONTROL_LOG</c> 已设置时，额外以 UTF-8 追加写入本地文本文件，
/// 便于在 Release 宿主中追查任务栏位置变化、展开/收起、裁剪区域设置/补设/清除与光标贴边驻留。
/// 环境变量为 <c>1</c> / <c>true</c> / <c>on</c> 时写入 <c>%TEMP%\wugesture-taskbar-control.log</c>，
/// 其他非空值按文件路径处理（相对路径解析为绝对路径）。默认未设置时不产生任何文件或 I/O。
/// 写入失败一律吞掉，不得影响任务栏控制逻辑；不联网上报，不读取或修改其他进程数据。
/// </summary>
internal static class TaskbarDiagnosticLog
{
    /// <summary>启用诊断文件日志的环境变量名。</summary>
    internal const string EnvironmentVariableName = "WUGESTURE_TASKBAR_CONTROL_LOG";

    // 单个日志文件大小上限（1 MiB）：超过后清空重建，避免长时间开启诊断占满磁盘。
    private const long MaxLogFileBytes = 1024 * 1024;

    private static readonly object Sync = new();
    private static readonly string? LogFilePath = ResolveLogFilePath();

    /// <summary>
    /// 写入一条诊断日志：始终输出到调试跟踪，启用环境变量时同时追加到本地文件。
    /// 本方法绝不抛异常。
    /// </summary>
    /// <param name="message">日志正文（不含前缀）。</param>
    public static void Write(string message)
    {
        Debug.WriteLine($"[TaskbarControl] {message}");

        var path = LogFilePath;
        if (path is null)
        {
            return;
        }

        try
        {
            lock (Sync)
            {
                var directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                if (File.Exists(path) && new FileInfo(path).Length >= MaxLogFileBytes)
                {
                    File.WriteAllText(path, string.Empty);
                }

                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [TaskbarControl] {message}{Environment.NewLine}";
                File.AppendAllText(path, line);
            }
        }
        catch (Exception exception)
        {
            // 诊断日志写入失败不得影响任务栏控制逻辑。
            Debug.WriteLine($"[TaskbarControl] 写入诊断日志失败：{exception.Message}");
        }
    }

    /// <summary>
    /// 解析环境变量指定的诊断日志文件路径；未设置或无效时返回 <see langword="null"/>。
    /// </summary>
    /// <returns>日志文件的绝对路径；未启用时为 <see langword="null"/>。</returns>
    private static string? ResolveLogFilePath()
    {
        try
        {
            var value = Environment.GetEnvironmentVariable(EnvironmentVariableName);
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            var trimmed = value.Trim();
            if (string.Equals(trimmed, "1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "on", StringComparison.OrdinalIgnoreCase))
            {
                return Path.Combine(Path.GetTempPath(), "wugesture-taskbar-control.log");
            }

            return Path.GetFullPath(trimmed);
        }
        catch
        {
            return null;
        }
    }
}
