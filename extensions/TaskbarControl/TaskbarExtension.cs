// SPDX-License-Identifier: AGPL-3.0-only

using System.Diagnostics;
using WuGesture.Extensibility;

namespace WuGesture.Extensions.TaskbarControl;

/// <summary>
/// 任务栏控制扩展入口：提供「隐藏任务栏」「显示任务栏」「切换任务栏」三个动作。
/// 类名与命名空间必须与 extension.json 的 <c>entryType</c> 一致，并提供公共无参构造函数。
/// 动作失败通过抛出异常表达，由宿主捕获并转换为失败结果（<c>success = false</c> 与错误消息）。
/// </summary>
public sealed class TaskbarExtension : IWuGestureExtension, IDisposable
{
    private readonly TaskbarController _controller;

    /// <summary>
    /// 供宿主反射创建实例的公共无参构造函数。
    /// </summary>
    public TaskbarExtension()
        : this(new TaskbarController())
    {
    }

    /// <summary>
    /// 注入自定义控制器，仅供单元测试使用。
    /// </summary>
    /// <param name="controller">任务栏控制器。</param>
    internal TaskbarExtension(TaskbarController controller)
    {
        ArgumentNullException.ThrowIfNull(controller);
        _controller = controller;
    }

    /// <summary>
    /// 返回扩展提供的动作；动作 ID <c>hide</c>、<c>show</c>、<c>toggle</c> 一经发布不得改名或复用。
    /// </summary>
    /// <returns>动作集合。</returns>
    public IEnumerable<IExtensionAction> GetActions()
    {
        return
        [
            new TaskbarAction(
                "hide",
                "隐藏任务栏",
                "完全隐藏主任务栏与所有副任务栏，直到执行显示动作或宿主退出。",
                _controller,
                static controller => controller.Hide()),
            new TaskbarAction(
                "show",
                "显示任务栏",
                "显示主任务栏与所有副任务栏；任务栏本就可见时重复执行同样成功。",
                _controller,
                static controller => controller.Show()),
            new TaskbarAction(
                "toggle",
                "切换任务栏",
                "按主任务栏当前可见性隐藏或显示任务栏；主任务栏不存在时按任一任务栏窗口的可见性判断。",
                _controller,
                static controller => controller.Toggle()),
        ];
    }

    /// <summary>
    /// 恢复由本扩展隐藏的任务栏。宿主在禁用、重载或退出时调用；可重复调用且不抛异常。
    /// </summary>
    public void Dispose()
    {
        _controller.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// 单个任务栏动作：动作入口捕获业务失败与异常时只记录日志，随后重新抛出，
    /// 由宿主捕获并转换为失败结果；动作本身不直接向用户反馈。
    /// </summary>
    private sealed class TaskbarAction : IExtensionAction
    {
        private readonly TaskbarController _controller;
        private readonly Func<TaskbarController, TaskbarOperationResult> _operation;

        public TaskbarAction(
            string id,
            string displayName,
            string description,
            TaskbarController controller,
            Func<TaskbarController, TaskbarOperationResult> operation)
        {
            _controller = controller;
            _operation = operation;
            Id = id;
            DisplayName = displayName;
            Description = description;
        }

        public string Id { get; }

        public string DisplayName { get; }

        public string? Description { get; }

        /// <summary>
        /// 执行任务栏操作。业务失败或原生调用异常通过抛出异常表达，由宿主
        /// （<c>ExtensionManager.TryExecute</c>）捕获后转换为失败结果；入口内仅记录日志，不吞掉异常。
        /// </summary>
        /// <param name="context">动作执行上下文；本动作不依赖 <see cref="ExtensionActionContext.TargetWindow"/>。</param>
        /// <exception cref="InvalidOperationException">任务栏操作返回失败结果时抛出，消息保留原始失败原因。</exception>
        public void Execute(ExtensionActionContext context)
        {
            try
            {
                // 动作可能由手势、边缘操作或宿主扩展页手动执行；手动执行时 TargetWindow 为 IntPtr.Zero，
                // 本扩展不依赖手势上下文，始终操作全部任务栏窗口。
                var result = _operation(_controller);
                if (!result.Success)
                {
                    throw new InvalidOperationException(result.Error ?? "任务栏操作失败");
                }
            }
            catch (Exception exception)
            {
                // 记录动作 Id 与异常后重新抛出，由宿主捕获并转换为失败结果；不在此吞掉异常。
                Debug.WriteLine($"[TaskbarControl] 动作 {Id} 执行异常：{exception}");
                throw;
            }
        }
    }
}
