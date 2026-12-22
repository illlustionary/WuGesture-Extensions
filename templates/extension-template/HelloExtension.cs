// SPDX-License-Identifier: MIT

using WuGesture.Extensibility;

namespace WuGesture.Extensions.Hello;

/// <summary>
/// 扩展入口：实现 <see cref="IWuGestureExtension"/>，提供公共无参构造函数，
/// 类名与命名空间必须与 extension.json 的 <c>entryType</c> 一致。
/// </summary>
public sealed class HelloExtension : IWuGestureExtension
{
    public IEnumerable<IExtensionAction> GetActions() =>
    [
        new HelloAction(),
    ];

    /// <summary>
    /// 示例动作：通过宿主提示回调显示一条问候。
    /// 动作可能由手势、边缘操作或宿主扩展页手动执行，必须可重复调用且幂等，
    /// 且 <see cref="ExtensionActionContext.TargetWindow"/> 可能为 <see cref="IntPtr.Zero"/>。
    /// </summary>
    private sealed class HelloAction : IExtensionAction
    {
        public string Id => "hello";

        public string DisplayName => "示例动作";

        public string? Description => "示例：通过宿主提示显示一条问候。";

        public void Execute(ExtensionActionContext context)
        {
            // 动作入口必须自行捕获异常，不得把异常抛给宿主。
            try
            {
                context?.ShowToast?.Invoke("你好，来自 WuGesture 示例扩展！", 2000);
            }
            catch (Exception)
            {
                // 异常只记录日志；模板未接入日志，保持静默。
            }
        }
    }
}
