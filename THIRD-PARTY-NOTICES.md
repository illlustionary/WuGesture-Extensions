# Third-Party Notices

本仓库以 **AGPL-3.0-only** 发布（根目录 `LICENSE` 为 AGPL-3.0 全文，与宿主 `LICENSE.txt` 一致）；宿主 `WuGesture`、SDK `WuGesture.Extensibility` 与本仓库统一为 AGPL-3.0-only。SDK 通过引用宿主仓库中的工程使用，本仓库不复制宿主内部源码。

本仓库当前**未复用任何第三方代码**。下列项目仅在行为与产品思路层面提供参考，相关功能均由本仓库按公开的 Win32 API 与 `WuGesture.Extensibility` 契约独立实现。

若后续确需复用（包括改写）第三方代码，只允许与 AGPL-3.0-only 兼容的 **MIT / BSD-2-Clause / Apache-2.0** 许可代码，并须先在本文件登记来源、许可、被复用的文件/函数，保留原版权声明、许可全文与免责声明；**EPL-2.0** 属弱 copyleft，与 AGPL/GPL 系许可不兼容，其代码一律不得引入（见 `AGENTS.md` 第 2、9 节）。

## task-homie — BSD-2-Clause
- 来源：https://github.com/ihameed/task-homie
- 版权：Copyright (c) Imran Hameed（年份见原仓库 LICENSE）
- 复用范围：仅借鉴自动隐藏任务栏残留像素隐藏与任务栏展开/收起状态处理的思路，独立实现，无代码复用（当前 1.1.7 实现为区域裁剪：任务栏窗口始终可见且不被移动，收起稳定时用 `SetWindowRgn` 只裁掉屏幕内残留厚度，鼠标贴边驻留、Win 键预判或 explorer 展开时清除区域交还 explorer；1.1.6 曾试验 `SWP_HIDEWINDOW`/`SWP_SHOWWINDOW` 窗口隐藏、1.1.1～1.1.5 曾用窗口位置偏移、1.1.0 曾用四周区域裁剪，均已废弃）。未采用其注入 DLL/线程钩子的做法（违反 `AGENTS.md` 第 5 节）；未复制或改写其代码、注释与命名。
- 许可全文：见原仓库根目录 `LICENSE`（https://github.com/ihameed/task-homie）

## Buttery Taskbar — MIT
- 来源：https://github.com/CrypticButter/ButteryTaskbar
- 版权：Copyright (c) Luis Thiam-Nye（年份见原仓库 LICENSE）
- 复用范围：仅思路参考，无代码复用。早期版本曾借鉴「任务栏随开始菜单显示/隐藏、Win 键唤出」的交互思路；1.1.x 起不再使用 `ShowWindow(SW_HIDE)` 的同步隐藏方式（1.1.0 为四周区域裁剪、1.1.1～1.1.5 为窗口位置偏移、1.1.6 为 `SWP_HIDEWINDOW`/`SWP_SHOWWINDOW` 窗口可见性控制、1.1.7 为只裁屏幕内残留厚度的区域裁剪），仅保留项目登记，未复制或改写其代码、注释或命名。
- 许可全文：见原仓库根目录 `LICENSE`（https://github.com/CrypticButter/ButteryTaskbar）

## Buttery Taskbar 2 — EPL-2.0（未借鉴代码，未复制代码）
- 来源：https://github.com/LuisThiamNye/ButteryTaskbar2
- 版权：Copyright (c) Jai（年份见原仓库 LICENSE）
- 复用范围：无。该项目以 EPL-2.0 发布，属弱 copyleft，与 AGPL/GPL 系许可不兼容；本仓库未借鉴、未复制其任何代码，也不得引入其代码、注释或命名。
- 许可全文：见原仓库根目录 `LICENSE`（https://github.com/LuisThiamNye/ButteryTaskbar2）
