# 任务栏控制（TaskbarControl）

| 项 | 值 |
| --- | --- |
| 插件 ID | `wugesture.taskbar-control` |
| 版本 | `1.0.1` |
| 最低宿主版本 | `1.18.0` |
| 契约版本 `apiVersion` | `1` |
| 许可 | AGPL-3.0-only |
| 作者 | illlustionary |

## 功能简介

完全隐藏、显示或切换 Windows 任务栏。隐藏时同时处理主任务栏（`Shell_TrayWnd`）与多显示器下的所有副任务栏（`Shell_SecondaryTrayWnd`），任务栏及底部残留区域随之消失；显示时一并恢复。动作可由手势、边缘操作触发，也可在宿主设置页的「扩展」页手动点击执行。

## 动作表

| 动作 ID | 显示名 | 行为 | 幂等说明 |
| --- | --- | --- | --- |
| `hide` | 隐藏任务栏 | 实时枚举全部任务栏窗口并调用 `ShowWindow(SW_HIDE)` 完全隐藏，直到执行显示动作或宿主退出。 | 任务栏已隐藏时重复执行仍返回成功，不报错。 |
| `show` | 显示任务栏 | 实时枚举全部任务栏窗口并调用 `ShowWindow(SW_SHOW)` 恢复显示。 | 任务栏本就可见时重复执行仍返回成功，不报错。 |
| `toggle` | 切换任务栏 | 主任务栏可见时隐藏全部任务栏，主任务栏不可见时显示全部任务栏；主任务栏窗口不存在时按「任一任务栏窗口可见则隐藏，否则显示」判断。 | 重复执行在隐藏/显示之间交替，天然幂等。 |

动作 ID 一经发布不得改名或复用。找不到任何任务栏窗口（例如 explorer 未运行）时，三个动作均通过抛出 `InvalidOperationException`（消息包含「未找到任务栏窗口」）表达失败，由宿主 `ExtensionManager.TryExecute` 转为失败结果并提示（手势/边缘走 `GestureActionFailed` / `EdgeActionFailed`，扩展页走 `extension-action-result`）。

## 建议手势绑定

- **隐藏任务栏**：`hide` —— 适合绑单击/双指等最常用手势，一键进入专注或全屏观感。
- **显示任务栏**：`show` —— 适合与隐藏动作成对出现的手势，确保随时可恢复。
- **切换任务栏**：`toggle` —— 适合只占一个手势位置，在显示与隐藏之间来回切换。

手势、边缘操作与扩展页按钮都走同一执行链路；动作不依赖手势上下文。

## 宿主扩展页手动执行

宿主「设置 → 扩展」页为每个动作提供「执行」按钮，走入站消息 `invoke-extension-action`（与手势/边缘操作相同的 `ExtensionRuntime.TryExecute` 链路）。手动执行时 `ExtensionActionContext.TargetWindow` 为 `IntPtr.Zero`，`CursorX/CursorY` 为当前光标坐标；本插件不读取目标窗口，`TargetWindow` 为 0 时同样正常工作。

- 执行成功时静默（宿主不弹提示）；业务失败或异常时，动作抛出异常交由宿主 `ExtensionManager.TryExecute` 捕获并转为失败结果（`success=false`）：扩展页收到 `extension-action-result`（`error = 扩展动作执行失败：<base message>`）并展示失败原因，手势/边缘操作走 `GestureActionFailed` / `EdgeActionFailed` 提示链路。
- 动作入口内 `catch` 只用 `Debug.WriteLine` 记录，随后 `throw;` 重新抛出，不吞掉异常；`Dispose` 恢复任务栏不抛异常。
- `ExtensionActionContext.ShowToast` 在 v1 三条入口（手势、边缘操作、扩展页手动执行）均传 `null`（字段保留给后续版本），本插件不依赖它做失败反馈或成功提示。

## 安装目录

**后续版本（v1.0.1 起，新 zip 结构）**：发布包 `wugesture.taskbar-control-<版本>.zip` 根目录只有一个 `wugesture.taskbar-control/` 顶层文件夹，内含 `WuGesture.Extensions.TaskbarControl.dll`、`extension.json`、`README.md`。直接把 zip 解压到扩展根目录即可，无需手动创建子目录：

- 标准安装：`%AppData%\WuGesture\extensions\`
- 便携模式：`<程序目录>\extensions\`

解压后即为 `...\extensions\wugesture.taskbar-control\`，目录内直接包含上述三个文件。

**已发布的 v1.0.0（旧结构例外）**：`wugesture.taskbar-control-1.0.0.zip` 根目录直接是 `WuGesture.Extensions.TaskbarControl.dll`、`extension.json`、`README.md` 三个文件，没有顶层文件夹；需手动解压到下列 `<id>` 目录：

- 标准安装：`%AppData%\WuGesture\extensions\wugesture.taskbar-control\`
- 便携模式：`<程序目录>\extensions\wugesture.taskbar-control\`

**安装目录名必须等于扩展 ID `wugesture.taskbar-control`，不是插件工程目录名 `TaskbarControl`。** 否则宿主清单校验会判定 `id` 与文件夹名不一致（`manifestInvalid`）而拒绝加载。

## 系统影响

- 仅调用 Win32 窗口 API 的 `EnumWindows`、`GetClassName`、`IsWindowVisible`、`ShowWindow` 对任务栏顶层窗口做隐藏/显示，不发送 `SendMessage` 等可能阻塞的调用。
- 不修改注册表、工作区、系统设置或组策略；不注入其他进程、不安装全局钩子、不加载驱动、不联网上报。
- 不需要管理员权限。
- 每次动作都实时枚举任务栏窗口，不缓存窗口句柄，explorer.exe 重启后仍能正常工作。

## 恢复方法

以下任一方式都会调用插件的 `Dispose`/动作使任务栏恢复显示：

1. 执行「显示任务栏」（`show`）或「切换任务栏」（`toggle`）动作。
2. 在宿主扩展页禁用或重载该扩展。
3. 退出宿主（正常退出、托盘退出或 `--exit`）。

插件只在「任务栏确由本实例隐藏过」时于 `Dispose` 中恢复，且只恢复一次、释放过程不抛异常；从未隐藏过任务栏时不会多余地调用显示。

## 已知限制

- **不做自动隐藏与贴边唤出拦截**：不接管鼠标贴边唤出、不拦截显示桌面/开始菜单等触发的任务栏显示；这些属于 v1 范围之外的行为。
- **Win 键唤起等系统交互不在支持范围**：按 Win 键、Win+X、Win+A 等系统热键触发的任务栏/弹出面板可能无法正常显示，需要先执行「显示任务栏」或「切换任务栏」。
- **explorer 重启后需重新执行**：任务栏窗口随 explorer 重建且默认可见，原隐藏状态随之失效；恢复 explorer 后请重新执行 `hide` 或 `toggle`。插件每次实时枚举，不会因句柄失效而报错。
- **多显示器同时处理**：隐藏/显示会同时作用于主任务栏与所有副任务栏，不支持只隐藏某一个显示器的任务栏。
- 若其他程序或系统将任务栏重新显示，插件不会自动再次隐藏，需再次执行 `hide` 或 `toggle`。
- 仅在 Windows 10/11 桌面版验证；Windows Server、精简版或替换了任务栏外壳的环境可能不存在 `Shell_TrayWnd`，动作会以失败结束（宿主提示「未找到任务栏窗口」）。

## 发行说明

- 每个版本的发行说明取自附注标签（形如 `taskbar-control-v1.1.0`）的标签正文，发布在 GitHub Release（中文）。
- 发版前的说明草稿与留档保存在本地 `release-notes/taskbar-control-v<版本>.md`（被 `.gitignore` 忽略，不入库）；草稿由 `scripts/draft-release-notes.ps1 -Plugin TaskbarControl -NextVersion <版本>` 生成，人工改写后须完整交用户审核确认，再运行 `scripts/tag-release.ps1 -Plugin TaskbarControl -Version <版本>` 打标签推送（详见 `docs/扩展开发指南.md` §10.4）。
- 首个已发布版本 v1.0.0 的说明已补写为本地留档 `release-notes/taskbar-control-v1.0.0.md`（不入库）；其发行 zip 为旧结构（根目录直接是三个文件）。

## 最低宿主版本

`minHostVersion: 1.18.0`（契约 `apiVersion: 1`；扩展页手动执行 `invoke-extension-action` / `extension-action-result` 自宿主 1.18.0 起提供，宿主 PR-3 已落地，提交 `e86ef59`）。

## 许可

AGPL-3.0-only，Copyright (C) 2026 illlustionary。仓库根目录 `LICENSE` 为 AGPL-3.0 全文（仓库级许可）；本插件未复用第三方代码，只通过 `ProjectReference` 引用宿主 SDK 工程（`WuGesture.Extensibility`，同为 AGPL-3.0-only），不复制 SDK 源码、不打包 SDK dll。
