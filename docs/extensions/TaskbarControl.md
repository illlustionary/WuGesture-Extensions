# TaskbarControl（任务栏控制）专项文档

> 插件目录：`extensions/TaskbarControl/` · 插件 ID：`wugesture.taskbar-control` · 当前版本：**1.1.4** · `minHostVersion`：`1.18.0` · `apiVersion`：`1` · 许可：AGPL-3.0-only
> 适用范围：**仅 Windows 10**（需先在系统设置开启「自动隐藏任务栏」）；Windows 11 无需安装，直接使用系统自带自动隐藏。
>
> **文档分层**：通用开发规范见 [`../扩展开发指南.md`](../扩展开发指南.md)；面向用户的安装、动作、系统影响与限制见 [`../../extensions/TaskbarControl/README.md`](../../extensions/TaskbarControl/README.md)。本文只记录 TaskbarControl 专属的机制设计、实现要点、专项测试、排障、手工验收与版本历史。

## 1. 插件定位与机制设计

### 1.1 定位与前置条件

- 面向 **Windows 10** 的自动隐藏任务栏，消除收起状态下残留的 2px 白线。代码**不做 OS 版本守卫**，靠插件 `README.md` 与 `extension.json` 的 `description` 提示仅适用于 Windows 10、Windows 11 无需安装。
- `Hide()` 只调用 `SHAppBarMessage(ABM_GETSTATE)` **只读**检查 `ABS_AUTOHIDE`，不修改系统设置或注册表；未开启时返回失败消息「未开启 Windows 任务栏自动隐藏：请先在 设置 → 个性化 → 任务栏 中开启“自动隐藏任务栏”后再试」，不移动任何任务栏窗口、不启动线程。`Show()` 不需要检查自动隐藏。
- 不做 OS 版本判断，也不替用户开启自动隐藏；失败通过动作层抛 `InvalidOperationException` 交给宿主统一提示。

### 1.2 方案取舍（为什么不用 `SW_HIDE` / `SetWindowRgn`）

- **放弃 1.0.x 的 `ShowWindow(SW_HIDE)`**：把任务栏当普通顶层窗口隐藏，会导致按 Win 键无法唤出任务栏，并在 Windows 11 / 任务栏 XAML 渲染上出现图标上移、托盘空白等错乱。
- **放弃 1.1.0 的 `SetWindowRgn` 区域裁剪**：`CreateRectRgn(2, 2, w - 2, h - 2)` 会切掉任务栏底部运行标注、在图标周围产生空隙，且展开/收起时区域恢复不可靠。
- **1.1.1 起改为窗口位置偏移**：系统自带自动隐藏负责「隐藏/滑出」，插件只在窗口稳定收起时用 `SetWindowPos` 把整个任务栏窗口沿贴靠边缘向外移出「可见厚度」像素（Win10 底部任务栏 `top` 862 → 864，窗口完全离屏），白线自然消失；展开时位置完全由 explorer 接管，不裁剪窗口、不改任务栏内容或形状，也不存在「恢复区域」问题。已不再使用 `gdi32.dll` 与 `SetWindowRgn`。

### 1.3 常驻隐藏模式与 20ms 后台监视线程

- `Hide()` 进入隐藏模式后立即同步执行一次 `ApplyHiddenTickLocked()`（首次 tick 仅观察并开始累计稳定计数，连续稳定后才移出），再启动后台线程（`IsBackground = true`，名称 `TaskbarControl.Monitor`，`DefaultPollIntervalMs = 20`，通过 `ManualResetEventSlim.Wait(20)` 定时唤醒）。
- `Show()` 与 `Dispose()` 停止线程：先持锁置 `_hiddenMode = false` 并取走线程/停止信号，**释放锁后**再 `Set()` 信号并 `Join(1000)`（不持锁等待，避免与线程抢同一把 `_gate` 锁造成死锁）。
- 线程循环内捕获所有异常只写 `Debug.WriteLine`，异常不逃逸；线程与动作/`Dispose` 共用 `_gate` 锁保护 `_windowStates`、`_hiddenMode`、`_disposed` 等全部状态。

### 1.4 实时枚举、不缓存句柄与 explorer 重启

每个 tick 调用 `FindTaskbarWindows()` 实时枚举 `Shell_TrayWnd`（主任务栏）与 `Shell_SecondaryTrayWnd`（所有副任务栏），不缓存窗口句柄。每轮先按本次枚举到的存活句柄清理已消失键的 `_windowStates`（基准/稳定性/冷却/偏移记录一并丢弃），避免 explorer 重启后旧句柄被复用导致误操作；新任务栏句柄在后续 tick 连续稳定收起后被移出。

### 1.5 几何判定：贴靠边缘、可见厚度与自适应收起阈值

- `TryGetTaskbarBounds` 读取 `GetWindowRect` 与 `MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST)` 的 `GetMonitorInfoW` **完整显示器矩形 `rcMonitor`**（不使用 `rcWork`，也不求窗口与工作区交集）。
- `TryGetDockedEdge`：窗口宽或高 ≤ 0 → 不贴边；**窗口宽 ≥ 高视为水平任务栏**，先判 `window.Top <= monitor.Top`（顶部，厚度 `max(0, window.Bottom - monitor.Top)`），再判 `window.Bottom >= monitor.Bottom`（底部，厚度 `max(0, monitor.Bottom - window.Top)`）；否则视为垂直任务栏，先判 `window.Left <= monitor.Left`（左侧，厚度 `max(0, window.Right - monitor.Left)`），再判 `window.Right >= monitor.Right`（右侧，厚度 `max(0, monitor.Right - window.Left)`）；都不满足为未贴边（按展开处理）。
- **自适应收起阈值**：贴靠边缘且 `0 < thickness <= max(2, 短边 / 4)` 视为「收起」（水平任务栏用窗口高、垂直用窗口宽，整除；如窗口高 40px 阈值 10px、高 50px 阈值 12px）；`thickness == 0` 视为已完全移出；`thickness > 阈值` 或未贴边视为「展开」。不再使用固定 4px 阈值。

### 1.6 稳定判定、固定基准与绝对移出

- **稳定判定**：窗口矩形连续 `StableTickCount = 3` 个 tick **精确一致**（Left/Top/Width/Height 完全相等，不使用容差；慢速动画每 tick 位移 ≤2px 也不视为稳定）才视为稳定。位置变化（动画中间帧）重置稳定计数、本轮不采样不移出。位置等价容差 `PositionTolerance = 2` 像素**仅**用于「当前位置 ≈ 基准/移出位置」（容忍 DPI/舍入）。
- **触发条件**：仅在「稳定收起、基准已固定（本轮采集或复用）、不在展开冷却期、光标不在该屏幕边缘、当前位置不在移出位置附近」时执行一次绝对坐标移动。
- **固定基准**：`TaskbarBaseline(OriginalLeft, OriginalTop, WindowWidth, WindowHeight, Monitor, Edge, OriginalThickness)` 采集稳定收起时的原位置、宽高、显示器矩形、贴靠边与可见厚度；目标由**基准**绝对计算：顶部 `originalTop - originalThickness`、底部 `originalTop + originalThickness`、左侧 `originalLeft - originalThickness`、右侧 `originalLeft + originalThickness`（不再用当前 rect/thickness 逐 tick 递推）。
- **移动调用**：`MoveTaskbarWindow` → `SetWindowPos(hwnd, IntPtr.Zero, left, top, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOSENDCHANGING)`（绝对屏幕坐标，宽高传 0 由 `SWP_NOSIZE` 忽略）。**`SWP_NOSENDCHANGING`（0x0400）必须带**：它阻止向窗口发送 `WM_WINDOWPOSCHANGING`；缺少时 explorer 会立即把窗口重置回原位，偏移失效。
- **记录与基准失效**：移动成功后记录 `TaskbarMove(targetLeft, targetTop)` 并保持基准不变；基准不被后续 tick 或动画中间帧覆盖，仅在句柄消失、窗口宽高变化、显示器矩形变化、贴靠边变化，或当前位置既不在移出位置也不在基准附近且窗口已稳定收起（explorer 稳定重置收起位置）时丢弃并重新采集。
- **不重复移动**：当前位置更接近（或等距于）移出位置时不重复移动；厚度为 0（已完全离屏）保持不动；基准与移出位置在 2px 容差内重叠时按曼哈顿距离取更近者。

### 1.7 展开（Win 键 / 开始菜单）与冷却

厚度超过自适应阈值或未贴边时进入展开分支：清稳定计数并进入/刷新 `ExpandCooldownTicks = 10` 个 tick 的展开冷却期（20ms 下约 200ms，期内不采样、不移出）。若存在偏移记录，仅当当前位置仍在移出位置容差内时才写回基准原位置，否则只删除偏移记录、不移动窗口（explorer 已接管位置）。基准在窗口宽高、显示器矩形、贴靠边未变时保留供下次收起复用。实测 Win 键展开到完整任务栏 `top = 824` 正常显示、关闭后动画回 `top = 862`，冷却结束且连续稳定后按保留基准再移出 2px 到 `top = 864`。

### 1.8 鼠标贴边交接

每轮只调用一次 `GetCursorPosition()`（`GetCursorPos`）。`IsCursorAtEdge`：顶部 `cursorY <= monitor.Top`、底部 `cursorY >= monitor.Bottom - 1`、左侧 `cursorX <= monitor.Left`、右侧 `cursorX >= monitor.Right - 1`，另一轴需落在显示器范围内（`[monitor.Left, monitor.Right]` / `[monitor.Top, monitor.Bottom]`）。光标位于任务栏对应屏幕边缘时，若该窗口有偏移记录则 `MoveTaskbarWindow` 移回基准原位置并删除记录，本轮不重新偏移、清稳定计数，交给 explorer 原生自动隐藏展开；光标仍贴边时无记录不再移动；光标离开后需重新连续稳定 3 个 tick（且不在冷却期）才按保留基准再次移出隐藏白线。

### 1.9 动作语义与幂等

- `hide`：已释放失败；已处于隐藏模式时幂等成功并同步刷新一次（已移出窗口不重复移动，可发现 explorer 重启后的新窗口）；未进入时先 `IsAutoHideEnabled()`，未开启失败；进入时置 `_hiddenMode = true`，执行 `ApplyHiddenTickLocked()` + `StartMonitorLocked()`；若同步刷新抛异常则回滚 `_hiddenMode = false`、尽力把已移出窗口移回基准原位置（失败只写 `Debug.WriteLine`）后原样 `throw;`。
- `show`：已释放失败；置 `_hiddenMode = false`、取走线程与停止信号，持锁调用 `RestoreAllOffsetWindowsLocked()`：仅恢复「仍存在且当前位置仍在记录移出位置容差（2px）内」的窗口到基准原位置，已自行展开或位置已变化的不移动；清空全部 `_windowStates` 并返回首个异常；无偏移记录时直接清空状态、不枚举；再在锁外 `StopMonitorThread` 等待线程退出；恢复异常在锁外重新抛出。未处于隐藏模式、无任务栏窗口时同样成功。
- `toggle`：在锁内读取 `_hiddenMode` 后释放锁，再转调 `Hide()` 或 `Show()`（避免在可重入锁内等待线程退出死锁）；未开自动隐藏时进入方向的切换同样失败。
- 三个动作都不读取 `TargetWindow`（手动执行 / 边缘操作 `IntPtr.Zero` 时同样正常），成功静默，`Description` 固定返回 `null`（能力说明统一由 `extension.json` 顶层 `description` 承担），不调用 `ShowToast`。

### 1.10 `Dispose` 恢复

持锁置 `_disposed = true`、记录 `shouldRestore = HasMovedWindowLocked()`、`_hiddenMode = false` 并取走线程/信号；无偏移记录时直接清空 `_windowStates` 且不枚举（从未移出过时 `Dispose` 不枚举、不移动）；锁外停止线程（异常只写 `Debug.WriteLine`）；仅当存在偏移记录时才恢复，恢复内部自 `try/catch`（失败仅 `Debug.WriteLine` 并清空全部状态），重复 `Dispose` 直接返回、不抛异常。释放后 `Hide/Show/Toggle` 均返回 `Fail("任务栏控制已释放，请重新加载扩展")`，动作层转为 `InvalidOperationException`。

### 1.11 Win32 合规边界与 P/Invoke 细节

- **只使用窗口级 Win32 API**：共 8 个 `DllImport` 入口，分布于 2 个 DLL——`user32.dll`：`EnumWindows`、`GetClassNameW`、`GetWindowRect`、`MonitorFromWindow`、`GetMonitorInfoW`、`SetWindowPos`、`GetCursorPos`；`shell32.dll`：`SHAppBarMessage`（仅 `ABM_GETSTATE` 只读）。不引用 `gdi32.dll`，不调用 `SetWindowRgn`/`CreateRectRgn`/`DeleteObject`；不注入 DLL、不安装钩子（含 `SetWinEventHook`）、不写注册表/系统设置、不联网、不需要管理员权限、不调用可能阻塞的 `SendMessage`。
- **为什么不注入 / 不钩子**：注入 DLL 或安装全局/线程钩子属于 `AGENTS.md` §5 明确禁止的侵入式操作，会侵入 explorer 进程并带来稳定性与许可风险。行为思路仅借鉴 task-homie「隐藏自动隐藏任务栏残留像素、处理任务栏展开/收起状态」，独立实现、无代码复用，明确不采用其注入 DLL/线程钩子做法。
- **P/Invoke 细节**：
  - 托管方法名统一带 `Native` 后缀，因此每个 `DllImport` 都显式写 `EntryPoint` 指向真实导出名（漏写会在运行时抛 `EntryPointNotFoundException`）。
  - `EnumWindows` 回调委托保存在 `static readonly` 字段，防止枚举期间委托被 GC 回收；用 `GCHandle` 把 `List<TaskbarWindow>` 传给回调并在 `finally` 中释放。
  - 回调委托无法由 `LibraryImport` 源生成器直接封送，且函数跨 user32/shell32 两个 DLL，因此统一保留 `DllImport` 并局部 `#pragma warning disable SYSLIB1054` / `#pragma warning restore SYSLIB1054`（仓库当前唯一一处局部抑制）。
  - `GetClassName` 用 `EntryPoint = "GetClassName"` + `CharSet.Unicode` 解析到 `GetClassNameW`，固定容量 256 字符缓冲；`GetMonitorInfoW` 显式入口点 + `ExactSpelling = true`；`SetWindowPos`、`GetCursorPos`、`SHAppBarMessage` 无 A/W 后缀，使用 `ExactSpelling = true`；`SHAppBarMessage` 用 `UIntPtr` 接收状态位；`APPBARDATA`/`MONITORINFO` 的 `cbSize` 由 `Marshal.SizeOf<T>()` 计算。
  - `GetCursorPos` 失败返回 `(int.MaxValue, int.MaxValue)`（远离任何显示器，不会被边缘判定命中）。

### 1.12 构造轻量与可测试性

- `TaskbarController()` 构造时不访问窗口或系统设置；`TaskbarController(ITaskbarNative, int pollIntervalMs = DefaultPollIntervalMs)`（默认 20ms）为 `internal` 供测试注入假实现与长/短轮询间隔；`TaskbarExtension(TaskbarController)` 同样 `internal`；`RefreshForTest()` 在隐藏模式下确定性触发一次与后台线程相同的 `ApplyHiddenTickLocked()`。真实入口 `TaskbarExtension()` 只 new 控制器。
- 业务失败仅「未开启自动隐藏」或「扩展已释放」两类（抛 `InvalidOperationException`，消息保留原始原因）；原生异常（如枚举/移动抛自定义异常）经 `catch` 记录后原样 `throw;`。

## 2. 文件职责与关键实现要点

### 2.1 文件职责

| 文件 | 职责 |
| --- | --- |
| `extensions/TaskbarControl/extension.json` | 清单：`id: wugesture.taskbar-control`、`version: 1.1.4`、`keywords: ["任务栏", "自动隐藏", "Windows 10"]`、`apiVersion: 1`、`minHostVersion: 1.18.0`、`license: AGPL-3.0-only`、入口 `WuGesture.Extensions.TaskbarControl.TaskbarExtension`；`description` 写明仅 Windows 10、需开启自动隐藏、Windows 11 无需安装 |
| `extensions/TaskbarControl/WuGesture.Extensions.TaskbarControl.csproj` | `net10.0-windows`、`AssemblyName/RootNamespace`、`ProjectReference` 引用 `$(WuGestureSdkProject)`（`<Private>false</Private>`）、复制 `extension.json`/`README.md` 到输出、`InternalsVisibleTo` 测试工程 |
| `TaskbarExtension.cs` | 入口类型（`IWuGestureExtension` + `IDisposable`）：公共无参构造（真实控制器）与 `internal` 构造（测试注入）；`GetActions()` 返回 `hide`/`show`/`toggle` 三个私有 `TaskbarAction`，`Description` 返回 `null`；`Dispose()` 转发给控制器并 `GC.SuppressFinalize`；动作内 `try/catch`：`!result.Success` 抛 `InvalidOperationException(result.Error)`，`catch` 只 `Debug.WriteLine` 后 `throw;`，不调用 `ShowToast` |
| `TaskbarController.cs` | 核心逻辑（常驻隐藏模式 + 窗口位置偏移 + 稳定判定/固定基准）：`Hide`/`Show`/`Toggle`/`Dispose`；`_gate` 锁、`_hiddenMode`、`_disposed`、`_monitorThread` + `_monitorStopSignal`；`_windowStates` 每句柄状态（`TaskbarBaseline` 固定基准快照、`TaskbarMove(Left, Top)` 移出位置、上一次窗口矩形/连续稳定计数、展开冷却计数）；常量 `AutoHideDisabledMessage`、`DefaultPollIntervalMs = 20`、`StableTickCount = 3`、`ExpandCooldownTicks = 10`、`PositionTolerance = 2`；`RefreshForTest()`、`ApplyHiddenTickLocked()`、`HandleExpandedLocked()`、`UpdateStability()`、`ComputeMoveTarget()`、`RestoreAllOffsetWindowsLocked()`；纯函数 `TryGetDockedEdge` / `IsCursorAtEdge` / `IsNearPosition` / `IsSameWindowRect` / `IsAtMovedPosition` / `PositionDistance` |
| `ITaskbarNative.cs` | `TaskbarWindow(IntPtr Handle, bool IsPrimary)`、`TaskbarRect(Left, Top, Right, Bottom)`（含 `Width`/`Height`）、`TaskbarBounds(TaskbarRect Window, TaskbarRect Monitor)` 与 `internal interface ITaskbarNative`：`FindTaskbarWindows()`、`IsAutoHideEnabled()`、`TryGetTaskbarBounds(IntPtr, out TaskbarBounds)`、`MoveTaskbarWindow(IntPtr, int left, int top)`、`GetCursorPosition()` |
| `Win32TaskbarNative.cs` | 默认 Win32 实现：`EnumWindows` + `GetClassNameW` 识别 `Shell_TrayWnd` / `Shell_SecondaryTrayWnd`；`SHAppBarMessage(ABM_GETSTATE)` 只读检测；`GetWindowRect` + `MonitorFromWindow` + `GetMonitorInfoW` 返回窗口矩形与 `rcMonitor`；`SetWindowPos` 移动窗口；`GetCursorPos` 读取光标屏幕坐标 |
| `TaskbarOperationResult.cs` | `internal readonly record struct TaskbarOperationResult(bool Success, string? Error)`，工厂 `Ok` / `Fail(string)`，中文失败原因 |
| `README.md` | 面向用户的功能、动作表、建议手势绑定、扩展页手动执行、安装目录、系统影响、恢复方法、已知限制、`minHostVersion`、许可、发行说明 |
| `tests/WuGesture.Extensions.Tests/TaskbarControllerTests.cs` | 37 项控制器单测（见 §3） |
| `tests/WuGesture.Extensions.Tests/Win32TaskbarNativeTests.cs` | 5 项原生只读测试（见 §3） |

### 2.2 可复用模式（供新插件参考）

- **外部依赖抽象为内部接口**：把 Win32/时间/文件/进程等不可控依赖收拢到一个 `internal interface`（如 `ITaskbarNative`），核心逻辑只依赖接口；公共无参构造使用真实实现，`internal` 构造接受注入。
- **结果类型转异常**：核心逻辑返回 `TaskbarOperationResult`（`Success` + 中文 `Error`）；动作边界把失败翻译为 `InvalidOperationException(result.Error ?? "任务栏操作失败")`，`catch` 记录 `Debug.WriteLine` 后 `throw;`；`Dispose` 路径完全吞异常（仅 `Debug.WriteLine`）。
- **入口薄、控制器厚**：入口类只做契约适配（动作元数据、异常记录与传播）；状态与同步逻辑集中在控制器，便于测试。
- **只读前置检查 + 可操作错误消息**：对系统开关只查不改，前置条件不满足时直接失败，错误消息给出中文设置路径。
- **后台监视 + 锁 + 幂等释放**：后台线程（`IsBackground = true`）+ 停止信号 + 超时 `Join` + 同一把锁 + 所有权标记（`_hiddenMode` / `_windowStates`）+ 先清状态再尽力恢复 + 释放不抛异常；不持锁等待线程退出；线程循环捕获所有异常不逃逸。
- **用位置偏移代替改变系统控件形状**：对会被系统动画改写的窗口，先判定位置连续稳定再采样基准，展开后加冷却期，并用固定基准而非实时 rect 逐 tick 递推目标，避免基准漂移。
- **`InternalsVisibleTo` 开放测试**：插件工程只对测试程序集开放 `internal`，不把内部类型变成 `public` API。

## 3. 专项测试覆盖点（42 项：控制器 37 + 原生 5）

`TaskbarControllerTests.cs`（37 项）：

| # | 测试方法 | 覆盖点 |
| --- | --- | --- |
| 1 | `HideAndToggleWhenAutoHideDisabledFailWithGuidanceAndMoveNothing` | 未开启自动隐藏时 `Hide()`、`Toggle()` 均失败、错误含「自动隐藏」指引；不移动任何窗口、不进入隐藏模式；`RefreshForTest()` 也不移动 |
| 2 | `DefaultPollIntervalConstantIs20Milliseconds` | 默认轮询间隔常量为 `20`（`TaskbarController.DefaultPollIntervalMs`） |
| 3 | `HideMovesCollapsedBottomTaskbarsOutByTwoPixelsAndLeavesExpandedUntouched` | 收起的主/副底部任务栏（可见厚度 2px）经 `Hide()` + 2 次同步刷新连续稳定 3 个 tick 后按基准向下移出 2px 到 `top = monitor.Bottom`（完全离屏）；已展开的副任务栏不移动 |
| 4 | `HideMovesCollapsedTaskbarsOutwardAlongTopLeftAndRightEdges` | 顶部/左侧/右侧收起任务栏连续稳定后分别沿各自贴靠边缘按基准向外移出可见厚度像素 |
| 5 | `RepeatedHideIsIdempotentAndDoesNotMoveAgain` | 连续两次 `Hide()` 均成功，已移出的窗口不重复移动 |
| 6 | `ExpandedWindowClearsOffsetRecordWithoutMovingAndRehidesAfterCollapse` | 展开（Win 键/开始菜单）时刷新只删偏移记录、不移动；冷却期 10 个 tick 内不重新移出；冷却结束且稳定后按保留基准重新移出；再次收起重新稳定后仍从保留基准移出到同一目标 |
| 7 | `CursorAtScreenEdgeRestoresOffsetWindowWithoutReoffsetAndReoffsetsAfterLeaving` | 上/下/左/右四种边缘：光标到达屏幕边缘时把偏移窗口移回基准原位置并删记录、本轮不重新偏移、清稳定计数；仍贴边不再移动（交 explorer 原生展开）；光标离开后需重新连续稳定 3 个 tick 才再移出 |
| 8 | `ExplorerRestartPrunesVanishedHandleAndDiscoversAndOffsetsNewWindows` | explorer 重启后清理已消失句柄的窗口状态；旧句柄被复用于展开窗口时不误移；新主/副任务栏窗口连续稳定 3 个 tick 后被移出 |
| 9 | `ShowRestoresOnlyWindowsStillAtMovedPositionAndIsIdempotent` | `Show()` 只把仍处移出位置（容差内）的窗口移回基准原位置（已展开或位置已变化的不移动）；再次 `Show()` 幂等不重复移动 |
| 10 | `ShowWhenNotHiddenAndWithoutWindowsSucceeds` | 未处于隐藏模式且无任务栏窗口时 `Show()` 成功、不枚举不移动；隐藏模式下无任务栏窗口 `Show()` 同样成功 |
| 11 | `ShowStopsBackgroundMonitor` | `Show()` 停止后台监视线程，之后状态变化不再触发移动 |
| 12 | `ToggleSwitchesBetweenHiddenModeAndNormalMode` | `Toggle()` 正常→隐藏模式（移出）→退出隐藏模式（移回原位、停止监视）→再次切换重新进入并移出 |
| 13 | `DisposeInHiddenModeRestoresMovedWindowsStopsMonitorAndRejectsActions` | 隐藏模式下 `Dispose()` 把移出窗口移回原位、停止监视；可重复释放不抛；释放后 `Hide/Show/Toggle` 均失败并带错误消息 |
| 14 | `DisposeWhenMoveThrowsSwallowsExceptionAndIsIdempotent` | 释放恢复时移动抛异常被吞、只尝试一次；再次 `Dispose` 不重试不抛 |
| 15 | `DisposeWithoutHideDoesNotEnumerateOrMove` | 从未进入隐藏模式时 `Dispose` 不枚举、不移动（`EnumerateCalls == 0`） |
| 16 | `HideWhenSynchronousTickThrowsRollsBackHiddenModeAndRethrows` | 进入隐藏模式时同步刷新抛异常：隐藏模式回滚、不移动；故障解除后可重新进入并连续稳定后移出 |
| 17 | `HideWithoutWindowSucceedsAndMovesWindowThatAppearsLater` | 隐藏时无任务栏窗口仍成功；稍后出现的新窗口经 3 次刷新稳定后被移出 |
| 18 | `BackgroundMonitorSyncsStateChangesAtShortInterval` | 短轮询间隔下后台线程自动同步：首次稳定移出、展开→只删记录不移动、再收起经冷却与稳定后重新移出、explorer 重启的新句柄→自动移出 |
| 19 | `GetActionsExposesStableIdsDisplayNamesAndNullDescriptions` | 动作 ID `hide/show/toggle`、中文显示名；动作 `Description` 均为 `null`（说明统一放在 `extension.json` 顶层 `description`） |
| 20 | `HideActionWithZeroTargetWindowEntersHiddenModeAndMovesCollapsedOnly` | `TargetWindow == IntPtr.Zero` 时 `hide` 动作正常进入隐藏模式，稳定后只移出收起任务栏且不抛异常 |
| 21 | `ShowAndToggleActionsSucceedWithoutThrowing` | `TargetWindow == IntPtr.Zero` 时 `show` 成功不抛；`toggle` 两次分别在进入隐藏模式（稳定后移出）与退出（移回基准原位）间切换 |
| 22 | `HideAndToggleActionsWhenAutoHideDisabledThrowInvalidOperationExceptionWithMessage` | 未开启自动隐藏时 `hide`/`toggle` 动作抛 `InvalidOperationException`，消息含「自动隐藏」，不移动 |
| 23 | `ActionsAfterDisposeThrowInvalidOperationExceptionWithDisposedMessage` | 释放后三个动作均抛 `InvalidOperationException`，消息含「已释放」 |
| 24 | `ActionWhenEnumerationThrowsPropagatesSameException` | 枚举抛 `InvalidOperationException("枚举失败")` 时动作不吞异常，原样抛出同一异常实例（`Assert.Same`） |
| 25 | `ActionWhenNativeThrowsCustomExceptionPropagatesSameException` | 原生实现抛自定义异常类型时动作原样传播同一异常实例（`Assert.Same`） |
| 26 | `DisposeExtensionAfterHideRestoresTaskbar` | 入口 `TaskbarExtension.Dispose` 重复调用只恢复一次且不抛 |
| 27 | `DefaultConstructorExposesEntryContractAndThreeActions` | 存在公共无参构造；实现 `IWuGestureExtension` 与 `IDisposable`；默认构造 + 未隐藏时释放不访问真实任务栏 |
| 28 | `BaselineIsNotOverwrittenByIntermediateFramesAndRepeatedCyclesDoNotDrift` | 展开/收起与动画中间帧（厚度 3~6px）不会覆盖固定基准；多次展开→收起循环始终移出到 `(0, monitor.Bottom)`；恢复始终回到最初基准原位置 862 不漂移 |
| 29 | `UnstableAnimationFramesAreNeitherSampledNorMoved` | 每个 tick 位置都在变化的动画中间帧既不移动也不采样；稳定在厚度 4px 位置连续 3 个完全一致 tick 后才采样基准并移出，恢复回到该稳定位置 |
| 30 | `ExpandedWindowWithChangedPositionOnlyClearsRecordWithoutPullingBack` | 展开时窗口位置已变：只删除偏移记录不移动窗口（不拉回）；随后 `Show` 也不再移动已展开窗口 |
| 31 | `HighResidualThicknessAboveFourIsStillCollapsedAndMovedOut` | 窗口高度 50px 时自适应阈值 12px，收起残留厚度 5px（>4px）仍判为收起并移出到 `monitor.Bottom`；恢复回到 859 |
| 32 | `BaselineInvalidatedWhenWindowSizeChangesAndRecollectedAfterStableCollapse` | 窗口高度 40→50 变化后基准失效并丢弃旧记录，重新稳定收起后按新基准移出到 864，恢复回到新基准原位置 859 |
| 33 | `BaselineInvalidatedWhenMonitorRectChangesAndRecollectedAfterStableCollapse` | 显示器矩形变为 1920x1080 后基准失效，重新稳定收起后按新基准移出到 1080，恢复回到新基准原位置 1078 |
| 34 | `BaselineInvalidatedWhenDockedEdgeChangesAndRecollectedAfterStableCollapse` | 贴靠边从底部变为顶部后基准失效，重新稳定收起后按新基准移出到 -40，恢复回到新基准原位置 -38 |
| 35 | `StableCollapsedPositionResetByExplorerReCollectsBaseline` | explorer 稳定把收起位置重置到远离旧基准/移出位置的新位置后，基准被丢弃并按新位置重新采集（移出到 `monitor.Bottom`），恢复回到新基准原位置 856 |
| 36 | `CursorAtEdgeHandoffThenLeaveRequiresNewStabilityBeforeRehiding` | 光标贴边交接移回基准原位并清稳定计数；光标离开后前 2 次刷新不移动，第 3 次刷新达到稳定后才再次移出 |
| 37 | `SlowSlidingCollapsedAnimationIsNotSampledUntilRectIsExactlyStable` | 慢速收起动画每 tick 仅位移 2px（厚度 4/6/8/10px 仍 ≤ 收起阈值）连续多个 tick 不采样不移出（容差不影响稳定性判定）；矩形完全一致连续 3 个 tick 后才按基准移出到 `monitor.Bottom`，恢复回到稳定位置 854 |

`Win32TaskbarNativeTests.cs`（5 项）：

| # | 测试方法 | 覆盖点 |
| --- | --- | --- |
| 1 | `AllDllImportEntryPointsExistInDeclaredLibraries` | 反射遍历所有 `DllImport` 方法并强制登记在预期映射中；校验每个入口点在声明的 DLL 中真实存在且导出名正确：user32（`EnumWindows`、`GetClassNameW`、`GetWindowRect`、`MonitorFromWindow`、`GetMonitorInfoW`、`SetWindowPos`、`GetCursorPos`）、shell32（`SHAppBarMessage`）；并显式断言 `SetWindowPos`、`GetCursorPos`、`GetMonitorInfoW`、`GetClassNameW` 在预期映射中 |
| 2 | `FindTaskbarWindowsReturnsNonNullListWithoutThrowing` | 对真实窗口只读枚举冒烟：不抛异常、返回非 null 列表、句柄非 0（不调用 `MoveTaskbarWindow`，以免影响测试桌面） |
| 3 | `IsAutoHideEnabledReturnsBoolWithoutThrowing` | `SHAppBarMessage(ABM_GETSTATE)` 只读查询可调用、不抛异常（不断言具体值，避免受 CI/桌面环境影响） |
| 4 | `GetCursorPositionDoesNotThrow` | `GetCursorPos` 只读查询当前光标可调用、不抛异常（不断言具体坐标） |
| 5 | `TryGetTaskbarBoundsForDiscoveredWindowsReturnsTrueWithNonZeroRectangle` | 对真实发现的每个任务栏窗口只读查询窗口矩形与显示器 `rcMonitor` 矩形，宽高均为正（无任务栏窗口时直接通过）；不移动任何真实任务栏窗口 |

## 4. TaskbarControl 专项 FAQ 与排障

- **为什么不裁剪窗口区域（`SetWindowRgn`）？** 见 §1.2：1.1.0 的区域裁剪会切掉底部运行标注、产生空隙且恢复不可靠；1.1.1 起改为窗口位置偏移，不裁剪窗口、不改任务栏内容或形状，已不再使用 `gdi32.dll` 与 `SetWindowRgn`。
- **如何避免 explorer 动画中间帧导致反复采样 / 基准漂移？** 见 §1.5–§1.6：稳定性要求矩形连续 3 个 tick 完全一致（不使用容差），容差 2px 仅用于位置等价判断；基准固定后不被中间帧覆盖，目标始终由基准绝对计算，仅在句柄消失、宽高/显示器/贴靠边变化或 explorer 稳定重置收起位置时重采。
- **鼠标贴边如何展开？** 见 §1.8：光标到达任务栏对应屏幕边缘时把偏移窗口移回基准原位置并删除记录、本轮不重新偏移、清稳定计数，交 explorer 原生展开；光标离开后需重新连续稳定 3 个 tick（且不在冷却期）才再次移出。
- **按 Win 键 / 打开开始菜单时如何处理？** 见 §1.7：清稳定计数并进入/刷新 10 tick 冷却期；仅当当前位置仍在移出位置容差内才写回基准原位置，否则只删除记录、不移动窗口，由 explorer 接管展开；不会把展开的任务栏误拉回原位。
- **20ms 轮询开销多大？** 仅在隐藏模式期间存在一条后台线程，每 20ms 唤醒一次做实时枚举、`GetWindowRect`/`GetMonitorInfoW` 几何与自适应阈值计算、稳定性/冷却计数、一次 `GetCursorPos`，只有状态变化时才调用 `SetWindowPos`；空闲时几乎全是只读查询，开销极小但非零。退出隐藏模式、`show`、禁用/重载/退出（`Dispose`）即停止。轮询间隔取 20ms 为兼顾贴边交接与收起后重新隐藏的响应速度；代价是收起需连续稳定 3 个 tick、展开后需 10 tick 冷却期，期间理论上仍可能看到残留边线。
- **`SWP_NOSENDCHANGING` 有什么作用？** 见 §1.6：缺少它时 explorer 会立即把任务栏窗口重置回原位，偏移失效；完整标志为 `SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOSENDCHANGING`。
- **按 Win 键无法唤出任务栏 / 任务栏图标上移、托盘空白？** 旧版 1.0.x 的 `ShowWindow(SW_HIDE)` 方案已废弃（1.1.0 的 `SetWindowRgn` 区域裁剪亦已废弃）；请确认已加载 1.1.1 或更新版本（当前 1.1.4）且未残留旧版本文件。若 1.1.4 仍出现图标/开始按钮偏移，检查是否处于稳定性判定前的动画中间帧或展开冷却期，并记录窗口 `top` 序列。
- **执行 `hide`/`toggle` 报「未开启 Windows 任务栏自动隐藏…」？** 插件只读检测自动隐藏，不会替用户修改设置；按提示在系统设置开启「自动隐藏任务栏」后重试。失败时不移动任何任务栏窗口、不启动监视线程。
- **Windows 11 能用本插件吗？** 不需要：Windows 11 默认自动隐藏任务栏已无残留白线，直接使用系统自带自动隐藏即可；本插件仅面向 Windows 10，不做 OS 版本守卫（且 `SetWindowPos + SWP_NOSENDCHANGING` 偏移行为在 Win11 不受支持）。若已在 Win11 安装，执行 `show`、禁用或卸载即可恢复。
- **插件是否修改系统设置 / 注册表？** 否：自动隐藏仅通过 `SHAppBarMessage(ABM_GETSTATE)` 只读检测；只对任务栏窗口做可逆的位置偏移（`SetWindowPos`），不裁剪窗口、不改变任务栏形状或内容，不改注册表、组策略、任务栏布局或自动隐藏开关。
- **为什么不注入 DLL / 不装钩子？** 见 §1.11：属于 `AGENTS.md` §5 明确禁止的侵入式操作；只用窗口级 Win32 API 实现收起时窗口移出与展开时交还 explorer，独立实现、无第三方代码复用。
- **`Dispose` 未被调用 / 任务栏未恢复？** 通用排查顺序见 [`../扩展开发指南.md`](../扩展开发指南.md) §13.10；本插件专属要点：入口 `TaskbarExtension.Dispose` 转发到 `_controller.Dispose()`；所有权标记为 `_hiddenMode` 与每句柄 `_windowStates`（基准快照、移出位置、稳定性追踪、展开冷却）；`Dispose` 仅在存在偏移记录（`HasMovedWindowLocked()`）时枚举恢复，无偏移记录时直接清空状态、不枚举不移动；恢复时只把「仍存在且当前位置仍在移出位置容差（2px）内」的窗口移回基准原位置，单个失败不中断其余恢复，最后清空全部 `_windowStates`。若进程被强杀 / 崩溃，任务栏窗口可能停留在移出位置：重新加载扩展并执行一次 `show`，或重启 `explorer.exe` 即可恢复；鼠标移到任务栏边缘时 explorer 也会把它移回展开。
- **验证 `Dispose` 恢复的单测**：`DisposeInHiddenModeRestoresMovedWindowsStopsMonitorAndRejectsActions`、`DisposeWhenMoveThrowsSwallowsExceptionAndIsIdempotent`、`DisposeWithoutHideDoesNotEnumerateOrMove`、`DisposeExtensionAfterHideRestoresTaskbar`（见 §3）。

## 5. 手工验收清单（Windows 10 实机）

> 通用验收项（安装加载、Debug 宿主版本 0.0.0、扩展缺失、清单错误回归、zip 结构等）见 [`../扩展开发指南.md`](../扩展开发指南.md) §9.4。以下为 TaskbarControl 专项场景，需在 **Windows 10 开启系统「自动隐藏任务栏」** 且使用 Release 宿主的环境下执行。

- [ ] **前置条件（未开自动隐藏）**：在 Windows 10 且未开启「设置 → 个性化 → 任务栏 → 自动隐藏任务栏」时执行 `hide`/`toggle`：动作失败，扩展页 `extension-action-result` 的 `success=false`，`error` 为「扩展动作执行失败：未开启 Windows 任务栏自动隐藏：请先在 设置 → 个性化 → 任务栏 中开启“自动隐藏任务栏”后再试」；任务栏窗口没有任何位移。
- [ ] **隐藏模式基本行为**：开启系统自动隐藏后（任务栏自动收起，通常仍有残留白线）执行 `hide`：进入隐藏模式，窗口连续稳定收起 3 个 tick（约 60ms）后按固定基准沿底边向下移出基准可见厚度（通常 2px，`top` 862 → 864，完全离屏），残留白线消失；窗口未被裁剪、形状与内容未被修改，也未被 `SW_HIDE` 隐藏。
- [ ] **Win 键 / 开始菜单展开与收起**：隐藏模式下按 Win 键或打开开始菜单：任务栏完整显示（位置由 explorer 接管，底部运行标注正常、无裁切、无空隙、无图标上移/托盘空白）；关闭后动画回 `top = 862` 附近，经 10 tick 冷却期（约 200ms）且连续稳定后按保留基准再移出 2px 恢复隐藏。
- [ ] **反复隐藏 / 展开不漂移**：连续多次展开→收起（含快速连按 Win 键制造动画中间帧）：基准不被中间帧覆盖，始终移出到同一目标位置，`show` 后恢复回到最初基准原位置，任务栏图标与开始按钮不偏移。
- [ ] **鼠标贴边展开**：隐藏模式下把鼠标移到任务栏所在屏幕边缘，已偏移的任务栏窗口被移回原位置并交 explorer 原生自动隐藏展开（完整显示）；光标仍贴边时不重复移动；鼠标离开、任务栏收起并重新连续稳定 3 个 tick 后再次移出隐藏白线。
- [ ] **手势 / 边缘绑定与扩展页手动执行**：绑定手势或边缘操作执行 `hide`/`show`/`toggle`，行为与扩展页「执行」按钮一致；`TargetWindow == IntPtr.Zero` 下正常；多显示器同步验证副任务栏（`Shell_SecondaryTrayWnd`）随主任务栏一起移出/恢复。
- [ ] **退出恢复**：隐藏模式下正常退出宿主（含托盘退出 / `--exit`），`Dispose` 停止监视线程并把仍处于移出位置的任务栏窗口移回原位，任务栏恢复完整显示、系统自动隐藏行为不受影响。
- [ ] **禁用 / 重载恢复**：隐藏模式下在宿主设置 →「扩展」页禁用或重载扩展，任务栏自动恢复原位；禁用后重启宿主保持 `disabled`、不执行动作。
- [ ] **explorer 重启**：隐藏模式下重启 `explorer.exe`，后台线程清理旧句柄的偏移记录、自动发现新的主/副任务栏窗口并移出收起状态的残留白线；旧句柄被复用时不会误移，不报错。
- [ ] **多显示器 / 高 DPI / 任务栏位于上、左、右边缘**：分别记录主/副任务栏在各边缘的移出方向与厚度；高 DPI（如窗口高 50px、残留 5px）按自适应阈值 `max(2, 短边 / 4)` 仍判为收起；不同 DPI 显示器间位置等价判断容差 2px 生效、稳定性仍要求矩形完全一致。
- [ ] **稳定性 / 冷却时序与 `SWP_NOSENDCHANGING`**：记录连续 3 个 tick 稳定后移出、展开后 10 tick 冷却期内不重新移出、`SetWindowPos + SWP_NOSENDCHANGING` 偏移被 explorer 接受等实际表现；异常时按需微调阈值或轮询间隔（改动须同步 §1、测试与 README）。
- [ ] **Windows 11 不适用确认**：勿在 Windows 11 安装本插件（系统自带自动隐藏已无残留白线，且不支持窗口偏移行为）；如已安装仅需执行 `show` 或禁用/卸载即可恢复（插件不做 OS 版本守卫）。

## 6. 版本历史摘要（1.0.0 → 1.1.4）

| 版本 | 关键变化 |
| --- | --- |
| 1.0.0 | 首个发布：隐藏 / 显示 / 切换任务栏（`ShowWindow(SW_HIDE)` 方案）；发行 zip 为旧结构（根目录直接是三个文件） |
| 1.0.1 | 新 zip 结构生效（自带 `<id>/` 顶层文件夹）；修复 P/Invoke 入口点映射 |
| 1.1.0 | 常驻隐藏模式重构：放弃 `SW_HIDE`，改为只读检测系统自动隐藏 + 后台监视 + `SetWindowRgn` 2px 区域裁剪（该裁剪方案后在 1.1.1 废弃）；明确仅 Windows 10、需开启自动隐藏 |
| 1.1.1 | 窗口位置偏移替代区域裁剪：`SetWindowPos + SWP_NOSENDCHANGING` 沿贴靠边缘向外移出可见厚度像素、约 20ms 轮询、鼠标贴边交接、展开仅删除记录、`Show`/`Dispose` 只移回仍处移出位置的窗口 |
| 1.1.2 | 商店适配：清单新增可选 `keywords`，发版 CI 派生全局 `catalog.json`；Windows 10 行为与 1.1.1 相同 |
| 1.1.3 | 元数据精简：`hide`/`show`/`toggle` 不再单独设置 `Description`（返回 `null`），说明统一由 `extension.json` 顶层 `description` 承担；行为与 1.1.2 相同 |
| 1.1.4 | 窗口偏移基准稳定性修复：稳定判定（连续 3 tick 矩形完全一致）+ 固定基准 + 自适应收起阈值 `max(2, 短边 / 4)` + 10 tick 展开冷却，位置容差 2px；修复反复隐藏/展开后图标与开始按钮偏移；动作 ID、显示名与错误消息不变，无破坏性变更；共 42 项测试 |

## 7. 相关文档

- 用户安装、动作表、系统影响、恢复方法与已知限制：[`extensions/TaskbarControl/README.md`](../../extensions/TaskbarControl/README.md)
- 通用开发规范（契约、清单、生命周期、动作规范、测试、打包发版、安全红线、AI 协作）：[`docs/扩展开发指南.md`](../扩展开发指南.md)
- 插件源码与测试：`extensions/TaskbarControl/`、`tests/WuGesture.Extensions.Tests/`
- 仓库约束与发版纪律：[`AGENTS.md`](../../AGENTS.md)
