// SPDX-License-Identifier: AGPL-3.0-only

using System.Diagnostics;
using WuGesture.Extensibility;

namespace WuGesture.Extensions.Hello;

/// <summary>
/// 扩展入口：实现 <see cref="IWuGestureExtension"/>，提供公共无参构造函数，
/// 类名与命名空间必须与 extension.json 的 <c>entryType</c> 一致。
/// 动作失败通过抛出异常表达，由宿主捕获并转换为失败结果。
/// </summary>
public sealed class HelloExtension : IWuGestureExtension
{
    public IEnumerable<IExtensionAction> GetActions() =>
    [
        new HelloAction(),
    ];

    /// <summary>
    /// 示例动作：写入一条调试日志，无副作用且幂等。
    /// 动作可能由手势、边缘操作或宿主扩展页手动执行，必须可重复调用且幂等，
    /// 且 <see cref="ExtensionActionContext.TargetWindow"/> 可能为 <see cref="IntPtr.Zero"/>。
    /// </summary>
    private sealed class HelloAction : IExtensionAction
    {
        public string Id => "hello";

        public string DisplayName => "示例动作";

        public string? Description => "示例：写入一条调试日志。";

        /// <summary>
        /// 执行示例动作。入口内可捕获异常做记录或清理，但必须重新抛出，
        /// 由宿主（<c>ExtensionManager.TryExecute</c>）捕获并转换为失败结果。
        /// </summary>
        /// <param name="context">动作执行上下文。</param>
        public void Execute(ExtensionActionContext context)
        {
            try
            {
                // 示例：输出一条调试日志；TargetWindow 在扩展页手动执行时为 IntPtr.Zero。
                Debug.WriteLine(
                    $"[Hello] 动作 hello 执行：TargetWindow=0x{context.TargetWindow.ToInt64():X}, 光标=({context.CursorX}, {context.CursorY})");
            }
            catch (Exception exception)
            {
                // 只记录日志，随后重新抛出，由宿主捕获并转换为失败结果；不在此吞掉异常。
                Debug.WriteLine($"[Hello] 动作 hello 执行异常：{exception}");
                throw;
            }
        }
    }
}
