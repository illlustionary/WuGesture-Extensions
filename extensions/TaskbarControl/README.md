# 任务栏控制（TaskbarControl）

| 项 | 值 |
| --- | --- |
| 插件 ID | `wugesture.taskbar-control` |
| 版本 | `1.1.4` |
| 最低宿主版本 | `1.18.0` |
| 契约版本 `apiVersion` | `1` |
| 适用系统 | **仅 Windows 10**（需先在系统设置开启「自动隐藏任务栏」）；Windows 11 无需安装本插件 |
| 许可 | AGPL-3.0-only |
| 作者 | illlustionary |

> 开发/设计文档：[`docs/extensions/TaskbarControl.md`](../../docs/extensions/TaskbarControl.md)（机制设计、文件职责、专项测试、手工验收与版本历史）；通用开发规范见 [`docs/扩展开发指南.md`](../../docs/扩展开发指南.md)。

## 功能简介

面向 **Windows 10** 的自动隐藏任务栏，进入「常驻隐藏模式」后消除自动隐藏收起状态下任务栏残留的白线：窗口连续稳定收起后，按固定基准把任务栏窗口沿其贴靠的屏幕边缘向外移出采集时的「可见厚度」像素（Windows 10 底部任务栏收起时即把窗口顶边再向下移 2px：`top` 862 → 864，至完全离屏），不裁剪窗口、不改任务栏内容或形状；任务栏展开时交还 explorer 原生显示，收起稳定且冷却结束后再次移出。

- **前提**：先在 Windows「设置 → 个性化 → 任务栏」中开启「自动隐藏任务栏」。插件只通过 `SHAppBarMessage(ABM_GETSTATE)` 只读检测是否已开启（`ABS_AUTOHIDE`），**不会修改系统设置或注册表**；未开启时 `hide`/`toggle` 失败并给出开启指引。
- **Windows 11 无需安装**：Windows 11 默认的自动隐藏任务栏已无残留白线，直接使用系统自带自动隐藏即可；本插件仅适用于 Windows 10，代码中不做 OS 版本守卫，靠文档与 `extension.json` 的 `description` 提示。
- **隐藏方式（窗口位置偏移 + 固定基准）**：不再调用 `ShowWindow(SW_HIDE)`（旧版 1.0.x 方案会导致 Win 键无法唤出任务栏、Windows 11/任务栏 XAML 渲染错乱如图标上移、托盘空白），也不再使用 1.1.0 的窗口区域裁剪（见下方「版本说明」）。进入隐藏模式后启动轻量后台监视线程（约 **20ms** 轮询），每次实时枚举主任务栏（`Shell_TrayWnd`）与多显示器下的所有副任务栏（`Shell_SecondaryTrayWnd`），并用 `GetWindowRect` + `MonitorFromWindow` + `GetMonitorInfoW`（显示器完整矩形 `rcMonitor`）计算任务栏贴靠的屏幕边缘与在屏幕内的**可见厚度**，同时追踪每个窗口的矩形是否连续稳定：
  - 底部任务栏厚度 = `monitor.Bottom - rect.Top`，顶部 = `rect.Bottom - monitor.Top`，左侧 = `rect.Right - monitor.Left`，右侧 = `monitor.Right - rect.Left`；窗口宽 ≥ 高视为水平任务栏（先判顶部、再判底部），否则视为垂直任务栏（先判左侧、再判右侧）。
  - **自适应收起阈值**：贴靠边缘且可见厚度 `> 0 && <= max(2, 短边 / 4)` 视为自动隐藏的「收起」状态，其中水平任务栏用窗口高、垂直任务栏用窗口宽（整除），例如窗口高 40px 时阈值 10px、高 50px 时阈值 12px；`thickness == 0` 视为已完全移出；厚度超过该阈值或未贴边视为「展开」。不再使用固定 4px 阈值，高 DPI 下收起残留 5px 等场景仍判为收起。
  - **稳定判定**：窗口矩形连续 `StableTickCount = 3` 个 tick 完全一致（Left/Top/Width/Height 精确相等，不使用容差）才视为「稳定」；位置比较容差 `PositionTolerance = 2` 仅用于「当前位置 ≈ 基准/移出位置」的等价判断（容忍 DPI/坐标舍入）。慢速动画（每 tick 位移 ≤2px）不会提前被判为稳定；位置变化（动画中间帧）会重置稳定计数，本轮既不采样也不移动。
  - **固定基准与移出**：仅在「稳定收起、基准已固定（本轮采集或复用）、不在展开冷却期、光标不在该屏幕边缘、当前位置不在移出位置附近」时采集/复用**固定基准快照**（收起时的原位置、宽高、显示器矩形、贴靠边与可见厚度），按基准计算绝对目标位置（基准原位置沿贴靠边向外 ± 基准可见厚度，例如 `top` 862 → 864），调用 `SetWindowPos`（`SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOSENDCHANGING`）移出并记录移出位置。基准一旦固定，后续 tick 及动画中间帧不会重新采样覆盖，只在句柄消失、窗口宽高变化、显示器矩形变化、贴靠边变化，或当前位置远离基准/移出位置且窗口稳定收起（explorer 稳定重置收起位置）时丢弃并重新采集。已处于移出位置不重复移动；移动后厚度为 0（已完全离屏）时保持不动。
  - **展开（厚度超过自适应阈值或未贴边）**：清稳定计数并进入/刷新展开冷却（`ExpandCooldownTicks = 10`，20ms 轮询下约 200ms，冷却期内不采样、不移出）；若存在偏移记录，仅当当前位置仍在移出位置容差内时才写回基准原位置，否则说明 explorer 已接管位置，只删除偏移记录、不移动窗口。基准在宽高/显示器/贴靠边未变时保留，供下次收起复用（实测 Win 键展开到完整任务栏 `top = 824` 正常显示、关闭后动画回 `top = 862`，冷却结束且连续稳定后插件按保留基准再移出 2px 到 `top = 864`）。
- **鼠标贴边交接**：轮询同时读取 `GetCursorPos`；光标到达任务栏对应的屏幕边缘（底部：`cursor.Y >= monitor.Bottom - 1` 且 x 在显示器范围内；顶部：`cursor.Y <= monitor.Top`；左侧：`cursor.X <= monitor.Left`；右侧：`cursor.X >= monitor.Right - 1`，另一轴同样需落在显示器范围内）时，若存在偏移记录则把窗口移回基准原位置并删除记录，本轮不重新偏移、清稳定计数，交给 explorer 原生自动隐藏展开；光标离开后需重新连续稳定 3 个 tick（且不在冷却期）才再次移出隐藏白线。
- **Win 键 / 开始菜单**：任务栏随系统自动隐藏由 explorer 正常滑出并完整显示（底部运行标注等完整可见）；展开后进入冷却期，收起稳定且冷却结束后由插件按保留基准再次移出隐藏白线。
- 动作可由手势、边缘操作触发，也可在宿主「设置 → 扩展」页手动点击执行。
- **版本说明**：1.1.0 的「窗口区域裁剪（`SetWindowRgn` 向内缩 2px）」方案已废弃——它会切掉任务栏底部运行标注、产生空隙且恢复不可靠；1.1.1 改为上面的窗口位置偏移方案（逻辑上等同于把收起状态的任务栏整体移出屏幕 2px）；1.1.3 为已发布的元数据精简体（动作不再单独显示描述，能力说明统一由 `extension.json` 顶层 `description` 承担）；1.1.4 为窗口偏移基准稳定性修复（稳定判定 + 固定基准 + 自适应阈值 + 展开冷却，动作 ID、显示名与错误消息不变）。

## 动作表

| 动作 ID | 显示名 | 行为 | 幂等说明 |
| --- | --- | --- | --- |
| `hide` | 隐藏任务栏 | 进入常驻隐藏模式：只读检测系统自动隐藏是否开启，未开启则失败；开启则进入隐藏模式，同步观察一次（收起状态连续稳定后按固定基准向外移出可见厚度像素），并启动后台监视线程持续处理展开/收起（含 10 tick 冷却）、光标贴边交接与 explorer 重启。 | 已处于隐藏模式时重复执行仍返回成功，并同步刷新一次（不重复移动已移出的窗口）；未开启自动隐藏时返回失败。 |
| `show` | 显示任务栏 | 退出隐藏模式：停止后台监视线程，把仍处于移出位置（容差内）的任务栏窗口移回基准原位置（已自行展开或位置已变化的不移动），清空全部窗口状态（基准、稳定性、冷却与偏移记录）。 | 未处于隐藏模式、无任务栏窗口时重复执行仍返回成功；已释放的实例返回失败。 |
| `toggle` | 切换任务栏 | 处于隐藏模式时等价于 `show`；否则等价于 `hide`（未开启系统自动隐藏时同样失败）。 | 重复执行在隐藏模式与普通模式之间交替。 |

动作 ID 一经发布不得改名或复用。动作的业务失败仅有以下两类原因，均通过抛出 `InvalidOperationException`（业务失败）或原样传播原生异常交给宿主 `ExtensionManager.TryExecute` 转为失败结果（`success=false` + 错误信息；手势/边缘走 `GestureActionFailed` / `EdgeActionFailed`，扩展页走 `extension-action-result`）：

1. **未开启 Windows 任务栏自动隐藏**：错误消息为「未开启 Windows 任务栏自动隐藏：请先在 设置 → 个性化 → 任务栏 中开启“自动隐藏任务栏”后再试」；此时不移动任何任务栏窗口、不启动监视线程。
2. **扩展已释放**：错误消息为「任务栏控制已释放，请重新加载扩展」。

动作成功时静默；不依赖 `TargetWindow`（手动执行 `IntPtr.Zero` 正常）；不调用 `ShowToast`（v1 三条入口恒为 `null`）。

## 建议手势绑定

- **隐藏任务栏**：`hide` —— 适合绑单击/双指等最常用手势；需先在系统设置开启任务栏自动隐藏。
- **显示任务栏**：`show` —— 适合与隐藏动作成对出现的手势，退出隐藏模式并把仍移出的任务栏移回原位。
- **切换任务栏**：`toggle` —— 适合只占一个手势位置，在隐藏模式与显示之间来回切换。

手势、边缘操作与扩展页按钮都走同一执行链路；动作不依赖手势上下文。

## 宿主扩展页手动执行

宿主「设置 → 扩展」页为每个动作提供「执行」按钮，走入站消息 `invoke-extension-action`（与手势/边缘操作相同的 `ExtensionRuntime.TryExecute` 链路）。手动执行时 `ExtensionActionContext.TargetWindow` 为 `IntPtr.Zero`，`CursorX/CursorY` 为当前光标坐标；本插件不读取目标窗口，`TargetWindow` 为 0 时同样正常工作。

- 执行成功时静默（宿主不弹提示）；业务失败或异常时，动作抛出异常交由宿主 `ExtensionManager.TryExecute` 捕获并转为失败结果（`success=false`）：扩展页收到 `extension-action-result`（`error = 扩展动作执行失败：<base message>`）并展示失败原因，手势/边缘操作走 `GestureActionFailed` / `EdgeActionFailed` 提示链路。
- 动作入口内 `catch` 只用 `Debug.WriteLine` 记录，随后 `throw;` 重新抛出，不吞掉异常；`Dispose` 恢复任务栏不抛异常。
- `ExtensionActionContext.ShowToast` 在 v1 三条入口（手势、边缘操作、扩展页手动执行）均传 `null`（字段保留给后续版本），本插件不依赖它做失败反馈或成功提示。

## 安装目录

**新 zip 结构（自 v1.0.1 起，1.1.x 同）**：发布包 `wugesture.taskbar-control-<版本>.zip` 根目录只有一个 `wugesture.taskbar-control/` 顶层文件夹，内含 `WuGesture.Extensions.TaskbarControl.dll`、`extension.json`、`README.md`（不含 SDK dll）。直接把 zip 解压到扩展根目录即可，无需手动创建子目录：

- 标准安装：`%AppData%\WuGesture\extensions\`
- 便携模式：`<程序目录>\extensions\`

解压后即为 `...\extensions\wugesture.taskbar-control\`，目录内直接包含上述三个文件。

**已发布的 v1.0.0（旧结构例外）**：`wugesture.taskbar-control-1.0.0.zip` 根目录直接是 `WuGesture.Extensions.TaskbarControl.dll`、`extension.json`、`README.md` 三个文件，没有顶层文件夹；需手动解压到下列 `<id>` 目录：

- 标准安装：`%AppData%\WuGesture\extensions\wugesture.taskbar-control\`
- 便携模式：`<程序目录>\extensions\wugesture.taskbar-control\`

**升级说明**：从 1.1.0 升级到 1.1.1 直接用新 zip 覆盖解压到原安装目录并重载扩展（或重启宿主）即可，无需先执行 `show` 或清理旧文件；宿主重载/退出时会先调用旧实例的 `Dispose`，把仍处于移出位置的窗口移回原位。从 `1.1.1` 升级到 `1.1.2` 行为无变化（仅清单 `keywords` 与发版派生 `catalog.json` 的商店适配），同样覆盖解压到原安装目录并重载扩展即可。从 `1.1.2` 升级到 `1.1.3`：动作不再单独显示描述（隐藏/显示/切换三项动作的 `Description` 返回 `null`，能力说明统一由 `extension.json` 的顶层 `description` 承担），动作 ID、显示名与全部行为不变。从 `1.1.3` 升级到 `1.1.4`：窗口偏移机制改为「稳定判定 + 固定基准 + 自适应阈值 + 展开冷却」（修复反复隐藏/展开后任务栏图标与开始按钮偏移的问题——仅在窗口连续稳定收起后按固定基准移出、动画中间帧与展开冷却期不干预、位置等价容差 2px 且稳定性要求矩形完全一致、高 DPI 自适应收起阈值），动作 ID、显示名、错误消息与既有公开行为不变；覆盖解压到原安装目录并重载扩展即可。

**安装目录名必须等于扩展 ID `wugesture.taskbar-control`，不是插件工程目录名 `TaskbarControl`。** 否则宿主清单校验会判定 `id` 与文件夹名不一致（`manifestInvalid`）而拒绝加载。

## 系统影响

- **只使用窗口级 Win32 API**：
  - `user32.dll`：`EnumWindows`、`GetClassName`（Unicode，解析为 `GetClassNameW`）、`GetWindowRect`、`MonitorFromWindow`、`GetMonitorInfoW`（仅读 `rcMonitor`）、`SetWindowPos`（仅移动任务栏窗口位置）、`GetCursorPos`；
  - `shell32.dll`：`SHAppBarMessage`（仅 `ABM_GETSTATE` 只读查询自动隐藏状态）。
  - 不再使用 `gdi32.dll`（无 `CreateRectRgn` / `DeleteObject`），也不再调用 `SetWindowRgn`：不裁剪窗口区域、不改变任务栏内容或形状。
- **不改动系统设置**：不修改注册表、组策略、任务栏布局或自动隐藏开关；`ABM_GETSTATE` 仅只读检测。只对任务栏窗口做位置偏移，属于可逆的窗口级操作。
- **`SWP_NOSENDCHANGING` 的必要性**：移动任务栏窗口时必须带 `SWP_NOSENDCHANGING` 标志（不向窗口发送 `WM_WINDOWPOSCHANGING`）；缺少它时 explorer 会立即把窗口重置回原位，偏移失效。完整标志为 `SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOSENDCHANGING`（保持大小与 Z 序、不激活窗口）。
- **不注入、不钩子、不联网、不需要管理员权限**：不注入 DLL、不安装钩子（包括 `SetWinEventHook`）、不加载驱动、不调用可能阻塞的 `SendMessage`、不联网上报；默认以当前用户权限运行。
- **后台监视线程**：仅在隐藏模式期间存在（退出隐藏模式、执行 `show` 或调用 `Dispose` 时停止并带超时等待退出），为后台线程，不阻止宿主进程退出；约 20ms 轮询一次，每次做轻量枚举、几何计算、稳定性/冷却计数与必要时的窗口位置移动，常驻开销极小。
- **不缓存句柄**：每次轮询实时枚举，`explorer.exe` 重启后清理已消失句柄的窗口状态（基准、稳定性、冷却与偏移记录），并自动发现、移出新的任务栏窗口（避免句柄复用误操作）。
- 未开启自动隐藏时不会进入隐藏模式，也不做任何移动调用。

## 恢复方法

以下任一方式都会停止监视线程并把仍处于移出位置的任务栏窗口移回原位，使任务栏恢复正常：

1. 执行「显示任务栏」（`show`）动作；处于隐藏模式时执行「切换任务栏」（`toggle`）同样等价于退出隐藏模式。
2. 在宿主扩展页禁用或重载该扩展。
3. 退出宿主（正常退出、托盘退出或 `--exit`）。

`Dispose()` 幂等且绝不抛异常：停止后台线程（带超时等待），将仍处于移出位置（容差内）的窗口移回基准原位置并清空全部窗口状态（基准、稳定性、冷却与偏移记录；已展开或位置已变化的窗口不移动；内部异常只写调试日志）；从未进入隐藏模式、无偏移记录时不做多余枚举或恢复。若宿主进程被强制结束或崩溃而来不及调用 `Dispose`，任务栏窗口可能暂时停留在移出位置：重新加载扩展并执行一次 `show`，或重启 `explorer.exe` 即可恢复；鼠标移到任务栏边缘时 explorer 也会把它移回展开。

## 已知限制

- **仅适用于 Windows 10**：不做 OS 版本代码守卫；Windows 11 请直接使用系统自带自动隐藏（默认自动隐藏已无残留白线，无需安装本插件，且 Windows 11 不支持本插件的 `SetWindowPos + SWP_NOSENDCHANGING` 偏移行为）。
- **需要系统已开启任务栏自动隐藏**：未开启时 `hide`/`toggle` 失败并提示开启方法；插件不会自动替你开启。
- **常驻轮询开销**：隐藏模式期间后台线程约 20ms 轮询一次（实时枚举 + 几何判定 + 稳定性/冷却计数 + 光标贴边检测），开销极小但并非常驻零开销；退出隐藏模式或释放后停止。
- **稳定性/冷却带来短暂延迟**：窗口收起需连续稳定 3 个 tick（约 60ms）后才移出；展开后需经过 10 个 tick 冷却期（约 200ms）且重新稳定后才再次移出，期间理论上仍可能看到残留边线；属于避免与 explorer 动画抢位置、防止基准漂移的固有限制。
- **依赖 `SetWindowPos + SWP_NOSENDCHANGING` 行为**：该行为在 Windows 10 上验证，Windows 11 不支持；若 explorer 更新改变位置接管方式，偏移可能失效。
- **鼠标贴边与多显示器/高 DPI 仍待 Windows 10 实机确认**：贴边交接、高 DPI 缩放（已改用自适应收起阈值；位置等价判断容差 2px，稳定性要求矩形完全一致）、多显示器、任务栏位于屏幕上/左/右边缘等场景需按实机表现微调；多显示器下主任务栏与所有副任务栏统一处理，不支持只隐藏某一个显示器的任务栏。
- **Win 键/开始菜单展开时自动显示**：按 Win 键、打开开始菜单等使任务栏滑出时进入展开分支（通常仅删除偏移记录；当前位置仍在移出位置时才写回基准），由 explorer 完整显示；展开后进入冷却期，收起稳定且冷却结束后恢复隐藏。
- **不再出现旧版 `ShowWindow(SW_HIDE)` 方案的渲染错乱**（图标上移、托盘空白、Win 键无法唤出）；如仍遇到相关现象，请确认运行的是 1.1.1 或更新版本（当前 1.1.4）且未加载旧版本。
- Windows Server、精简版或替换了任务栏外壳的环境可能不存在任务栏窗口：已开启系统自动隐藏时 `hide`/`show` 仍成功（无窗口可移动/恢复），不会因找不到窗口报错；未开启自动隐藏时仍按上述规则失败并提示。

## 发行说明

- 每个版本的发行说明取自附注标签（形如 `taskbar-control-v1.1.1`）的标签正文，发布在 GitHub Release（中文）。
- 发版前的说明草稿与留档保存在本地 `release-notes/taskbar-control-v<版本>.md`（被 `.gitignore` 忽略，不入库）；草稿由 `scripts/draft-release-notes.ps1 -Plugin TaskbarControl -NextVersion <版本>` 生成，人工改写后须完整交用户审核确认，再运行 `scripts/tag-release.ps1 -Plugin TaskbarControl -Version <版本>` 打标签推送（详见 `docs/扩展开发指南.md` §10.4）。
- 已发布版本：v1.0.0（发行 zip 为旧结构，根目录直接是三个文件）、v1.0.1（新 zip 结构自该版本起生效，修复 P/Invoke 入口点映射）、v1.1.0（常驻隐藏模式重构，废弃 `ShowWindow(SW_HIDE)`；其窗口区域裁剪方案已在 1.1.1 废弃）、v1.1.1（2026-12-23 09:37 发布，修复版本：窗口位置偏移——收起时沿贴靠边缘向外移出可见厚度像素、约 20ms 后台监视、鼠标贴边交接、展开时仅删除记录交还 explorer）、v1.1.2（2026-12-23 12:52 发布，商店适配：`extension.json` 新增 `keywords` 供宿主扩展页标签展示，发版 workflow 自动派生 `catalog.json` 供插件商店浏览/安装；Windows 10 行为与 1.1.1 相同）、v1.1.3（2026-12-23 发布，元数据精简：隐藏/显示/切换三项动作不再单独显示描述，能力说明统一由 `extension.json` 顶层 `description` 承担；Windows 10 行为与 1.1.2 相同）。
- 当前代码版本为 `1.1.4`（窗口偏移基准稳定性修复：稳定判定 + 固定基准 + 自适应阈值 + 展开冷却——窗口矩形连续 3 个 tick 完全一致才视为稳定收起，按固定基准沿贴靠边缘向外移出可见厚度，动画中间帧与展开冷却期不采样、不移出，位置等价判定容差 2px，高 DPI 自适应收起阈值 `max(2, 短边 / 4)`；修复反复隐藏/展开后任务栏图标与开始按钮偏移的问题；动作 ID、显示名与错误消息不变，无破坏性变更；共 42 项测试）。

## 最低宿主版本

`minHostVersion: 1.18.0`（契约 `apiVersion: 1`；扩展页手动执行 `invoke-extension-action` / `extension-action-result` 自宿主 1.18.0 起提供，宿主 PR-3 已落地，提交 `e86ef59`）。

## 许可

AGPL-3.0-only，Copyright (C) 2026 illlustionary。仓库根目录 `LICENSE` 为 AGPL-3.0 全文（仓库级许可）；本插件未复用第三方代码，只通过 `ProjectReference` 引用宿主 SDK 工程（`WuGesture.Extensibility`，同为 AGPL-3.0-only），不复制 SDK 源码、不打包 SDK dll。行为思路参考见根目录 `THIRD-PARTY-NOTICES.md`（仅思路借鉴，未复制代码）。
