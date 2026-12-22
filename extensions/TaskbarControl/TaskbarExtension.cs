// SPDX-License-Identifier: MIT

using System.Diagnostics;
using WuGesture.Extensibility;

namespace WuGesture.Extensions.TaskbarControl;

/// <summary>
/// 任务栏控制扩展入口：提供「隐藏任务栏」「显示任务栏」「切换任务栏」三个动作。
/// 类名与命名空间必须与 extension.json 的 <c>entryType</c> 一致，并提供公共无参构造函数。
/// </summary>
public sealed class TaskbarExtension : IWuGestureExtension, IDisposable
{
    private const int ToastDurationMs = 3000;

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
    /// 单个任务栏动作：动作入口统一捕获业务失败与异常，通过宿主提示回调反馈，不向宿主抛出。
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

        public void Execute(ExtensionActionContext context)
        {
            try
            {
                // 动作可能由手势、边缘操作或宿主扩展页手动执行；手动执行时 TargetWindow 为 IntPtr.Zero，
                // 本扩展不依赖手势上下文，始终操作全部任务栏窗口。
                var result = _operation(_controller);
                if (!result.Success)
                {
                    ReportFailure(context, result.Error ?? "任务栏操作失败");
                }
            }
            catch (Exception exception)
            {
                // 动作不得把异常抛给宿主：记录调试日志并通过提示反馈用户。
                Debug.WriteLine($"[TaskbarControl] 动作 {Id} 执行异常：{exception}");
                ReportFailure(context, "任务栏操作失败：" + exception.Message);
            }
        }

        private void ReportFailure(ExtensionActionContext? context, string message)
        {
            Debug.WriteLine($"[TaskbarControl] 动作 {Id} 执行失败：{message}");
            try
            {
                context?.ShowToast?.Invoke(message, ToastDurationMs);
            }
            catch (Exception exception)
            {
                // 宿主提示回调自身出错时同样只记录，不影响宿主流程。
                Debug.WriteLine($"[TaskbarControl] 提示回调异常：{exception.Message}");
            }
        }
    }
}
