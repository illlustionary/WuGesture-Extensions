// SPDX-License-Identifier: AGPL-3.0-only

namespace WuGesture.Extensions.TaskbarControl;

/// <summary>
/// 任务栏操作结果：<see cref="Success"/> 为 <see langword="false"/> 时 <see cref="Error"/> 给出中文失败原因。
/// </summary>
/// <param name="Success">操作是否成功。</param>
/// <param name="Error">失败原因；成功时为 <see langword="null"/>。</param>
internal readonly record struct TaskbarOperationResult(bool Success, string? Error)
{
    /// <summary>
    /// 成功结果（无错误信息）。
    /// </summary>
    public static TaskbarOperationResult Ok => new(true, null);

    /// <summary>
    /// 创建带失败原因的结果。
    /// </summary>
    /// <param name="error">中文失败原因。</param>
    public static TaskbarOperationResult Fail(string error) => new(false, error);
}
