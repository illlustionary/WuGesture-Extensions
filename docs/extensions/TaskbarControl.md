# TaskbarControl（任务栏控制）专项文档

> 插件目录：`extensions/TaskbarControl/` · 插件 ID：`wugesture.taskbar-control` · 当前版本：**1.1.7** · `minHostVersion`：`1.18.0` · `apiVersion`：`1` · 许可：AGPL-3.0-only
> 适用范围：**仅 Windows 10**（需先在系统设置开启「自动隐藏任务栏」）；Windows 11 无需安装，直接使用系统自带自动隐藏。
>
> **文档分层**：通用开发规范见 [`../扩展开发指南.md`](../扩展开发指南.md)；面向用户的安装、动作、系统影响与限制见 [`../../extensions/TaskbarControl/README.md`](../../extensions/TaskbarControl/README.md)。本文只记录 TaskbarControl 专属的机制设计、实现要点、专项测试、排障、手工验收与版本历史。

## 1. 插件定位与机制设计

### 1.1 定位与前置条件

- 面向 **Windows 10** 的自动隐藏任务栏，消除收起状态下残留的 2px 白线。代码**不做 OS 版本守卫**，靠插件 `README.md` 与 `extension.json` 的 `description` 提示仅适用于 Windows 10、Windows 11 无需安装。
- `Hide()` 只调用 `SHAppBarMessage(ABM_GETSTATE)` **只读**检查 `ABS_AUTOHIDE`，不修改系统设置或注册表；未开启时返回失败消息「未开启 Windows 任务栏自动隐藏：请先在 设置 → 个性化 → 任务栏 中开启“自动隐藏任务栏”后再试」，不裁剪任何任务栏窗口、不启动线程。`Show()` 不需要检查自动隐藏。
- 不做 OS 版本判断，也不替用户开启自动隐藏；失败通过动作层抛 `InvalidOperationException` 交给宿主统一提示。

### 1.2 方案取舍（为什么用 `SetWindowRgn` 只裁屏幕内残留厚度）

- **放弃 1.0.x 的 `ShowWindow(SW_HIDE)`**：把任务栏当普通顶层窗口隐藏，会导致按 Win 键无法唤出任务栏，并在 Windows 11 / 任务栏 XAML 渲染上出现图标上移、托盘空白等错乱。
- **放弃 1.1.0 的四周向内裁剪**：`CreateRectRgn(2, 2, w - 2, h - 2)` 会切掉任务栏底部运行标注、在图标周围产生空隙，且展开/收起时区域恢复不可靠。
- **放弃 1.1.1～1.1.5 的窗口位置偏移**：把整个任务栏窗口沿贴靠边缘向外移出可见厚度像素（`top` 1078 → 1080）。实测全屏 topmost 分层遮罩（宿主手势提示、音量/亮度 OSD、其他应用全屏覆盖层）显示/隐藏时，explorer 会把任务栏窗口从移出位置重置回基准收起位置 `(0,1078,1920,1128)`，露出底部 2px 白线；靠 `SetWindowPos` 轮询追着移出始终存在时间窗，无法彻底消除闪烁。
- **放弃 1.1.6 的 `SetWindowPos` + `SWP_HIDEWINDOW` / `SWP_SHOWWINDOW` 隐藏顶层窗口**：实测隐藏/显示任务栏顶层窗口会导致任务栏全白、图标消失、按 Win 键任务栏不出现、隐藏状态下切换任务栏后整体上移且无法复原、鼠标贴边无法唤出；根因是直接改变顶层窗口可见性使 explorer 的自动隐藏/滑出状态机脱节。
- **1.1.7 起改为 `SetWindowRgn` 只裁屏幕内残留厚度**：任务栏窗口始终保持可见，插件从不移动、缩放或隐藏窗口，窗口矩形由 explorer 自由管理。收起稳定时采集固定基准，用 `SetWindowRgn` 只裁掉窗口落在屏幕内的残留厚度（底部 `(0, thickness, w, h)`，顶部/左侧/右侧对称），不裁四周；explorer 重置窗口矩形回基准时区域仍在，不会露出残留白线。窗口矩形偏离收起基准、按 Win 键（只读预判 + 宽限期）或光标贴边驻留时清除区域交还 explorer 原生展开；每 tick 用 `GetWindowRgn` + `GetRgnBox` 校验区域是否被 explorer 重置并补设。不注入 DLL、不安装钩子、不修改系统设置。

### 1.3 常驻隐藏模式与 10ms 后台监视线程

- `Hide()` 进入隐藏模式后立即同步执行一次 `ApplyHiddenTickLocked()`（首次 tick 仅观察并开始累计稳定计数，连续稳定后才采集基准并设置裁剪区域），再启动后台线程（`IsBackground = true`，名称 `TaskbarControl.Monitor`，`DefaultPollIntervalMs = 10`，通过 `ManualResetEventSlim.Wait(10)` 定时唤醒）。
- `Show()` 与 `Dispose()` 停止线程：先持锁置 `_hiddenMode = false` 并取走线程/停止信号，**释放锁后**再 `Set()` 信号并 `Join(1000)`（不持锁等待，避免与线程抢同一把 `_gate` 锁造成死锁）。
- 线程循环内捕获所有异常只写诊断日志，异常不逃逸；线程与动作/`Dispose` 共用 `_gate` 锁保护 `_windowStates`、`_hiddenMode`、`_disposed` 等全部状态。

### 1.4 实时枚举、已知句柄兜底与 explorer 重启

每个 tick 调用 `FindTaskbarWindows()` 实时枚举 `Shell_TrayWnd`（主任务栏）与 `Shell_SecondaryTrayWnd`（所有副任务栏），并据此发现新窗口，不依赖持久缓存做发现。

- **枚举遗漏兜底（开始菜单场景）**：Windows 10 打开开始菜单期间，后台线程调用 `EnumWindows` 会暂时枚举不到 `Shell_TrayWnd`（实测枚举窗口总数减少且任务栏窗口不在列表中），但窗口句柄仍有效、`GetWindowRect` 可读到已展开的矩形且原裁剪区域仍保留在窗口上。每轮对不在本次枚举结果中的已知句柄调用 `TryGetTaskbarWindow(handle)`（`GetClassName` 校验类名仍为 `Shell_TrayWnd` / `Shell_SecondaryTrayWnd`）：仍有效时保留状态并把该缓存窗口加入本轮处理列表，继续正常检测展开并清除区域，避免误判消失而丢弃 `RegionApplied` 与基准；只有类名不匹配或句柄失效才视为真消失。
- **真消失清理**：句柄确实不再是任务栏窗口（如 explorer 重启后旧句柄失效）时清理其 `_windowStates`（基准/稳定性/驻留计数/Win 键宽限/裁剪记录一并丢弃），避免旧句柄被复用导致误操作；新任务栏句柄在后续 tick 连续稳定收起后被裁剪。
- **枚举实现**：`FindTaskbarWindows()` 使用 `EnumWindows` + `GetClassNameW` 精确匹配两个任务栏类名；`TryGetTaskbarWindow()` 复用同一类名匹配逻辑做单句柄校验。

### 1.5 几何判定：贴靠边缘、可见厚度与自适应收起阈值

- `TryGetTaskbarBounds` 读取 `GetWindowRect` 与 `MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST)` 的 `GetMonitorInfoW` **完整显示器矩形 `rcMonitor`**（不使用 `rcWork`，也不求窗口与工作区交集）。
- `TryGetDockedEdge`：窗口宽或高 ≤ 0 → 不贴边；**窗口宽 ≥ 高视为水平任务栏**，先判 `window.Top <= monitor.Top`（顶部，厚度 `max(0, window.Bottom - monitor.Top)`），再判 `window.Bottom >= monitor.Bottom`（底部，厚度 `max(0, monitor.Bottom - window.Top)`）；否则视为垂直任务栏，先判 `window.Left <= monitor.Left`（左侧，厚度 `max(0, window.Right - monitor.Left)`），再判 `window.Right >= monitor.Right`（右侧，厚度 `max(0, monitor.Right - window.Left)`）；都不满足为未贴边（按展开处理）。
- **自适应收起阈值**：贴靠边缘且 `0 < thickness <= max(2, 短边 / 4)` 视为「收起」（水平任务栏用窗口高、垂直用窗口宽，整除；如窗口高 40px 阈值 10px、高 50px 阈值 12px）；`thickness > 阈值` 或未贴边视为「展开」。隐藏期间窗口矩形由 explorer 自由改写，本插件不移动窗口、不改变窗口尺寸与可见性。

### 1.6 稳定判定、固定基准与区域裁剪

- **稳定判定**：窗口矩形连续 `StableTickCount = 3` 个 tick **精确一致**（Left/Top/Width/Height 完全相等，不使用容差；慢速动画每 tick 位移 ≤2px 也不视为稳定）才视为稳定。位置变化（动画中间帧）重置稳定计数，本轮不采样、不裁剪。
- **固定基准**：`TaskbarBaseline(OriginalLeft, OriginalTop, WindowWidth, WindowHeight, Monitor, Edge, OriginalThickness)` 采集稳定收起时的原位置、宽高、显示器矩形、贴靠边与可见厚度。基准一旦固定，后续 tick 与动画中间帧不覆盖；仅在句柄消失、窗口宽高变化、显示器矩形变化、贴靠边变化，或窗口稳定收起在不同于旧基准的新位置时丢弃并重新采集。
- **裁剪区域计算**（`GetCollapsedWindowRegion`）：只覆盖窗口在屏幕内的可见残留厚度，保留窗口其余部分（位于屏幕外，不会被绘制），不再四周向内裁剪：底部 `(0, thickness, w, h)`、顶部 `(0, 0, w, h - thickness)`、左侧 `(0, 0, w - thickness, h)`、右侧 `(thickness, 0, w, h)`；宽高或厚度无效时返回 `null`。
- **设置前校验与补设**（`ApplyRegionLocked`）：若 `state.RegionApplied == true` 且 `IsTaskbarWindowRegionApplied(handle, region)`（`GetWindowRgn` + `GetRgnBox` 比对包围盒）为真则不重复设置；若区域缺失或被 explorer 重置则重新调用 `SetTaskbarWindowRegion(handle, region)` 补设。`SetWindowRgn` 成功后区域句柄归系统所有，失败时由原生层 `DeleteObject` 释放并返回 `false`，控制器只写诊断日志、不置位 `RegionApplied`，下一 tick 重试。
- **组合区域句柄**：`IsTaskbarWindowRegionApplied` 用 `CreateRectRgn(0,0,0,0)` 创建探针区域，`GetWindowRgn` 复制当前窗口区域后读 `GetRgnBox`，最后 `finally` 删除探针；`GetWindowRgn` 返回 `0`（错误）或 `1`（`NULLREGION`）视为缺失。
- **触发条件（光标不在该屏幕边缘时）**：基准已存在且窗口矩形**精确等于基准收起矩形**（`IsExactBaselineRect`：Left/Top/Width/Height 完全相等）→ 首次精确观察即裁剪（不等稳定计数，且校验区域后按需补设），使展开/覆盖层重置后回到终点不再露出 2px 白线；基准已存在但矩形不等于基准、且连续稳定未满 3 个 tick（收起/展开动画中间帧）→ 先清除区域（若已裁剪）且不采样不裁剪；基准已存在且稳定收起在新位置（连续 3 个 tick 一致）→ 重新采集基准后再裁剪；基准未知时需连续稳定 3 个 tick 才采集基准并裁剪，期间清除可能残留的旧区域。
- **区域状态记录**：`TaskbarWindowState.RegionApplied` 标记窗口当前是否由本插件设置了裁剪区域（`SetWindowRgn` 成功且尚未清除）；仅对 `RegionApplied == true` 的句柄执行清除，避免重复调用。
- **覆盖层切换不再闪白线**：裁剪期间 explorer 仍按自己的逻辑移动窗口矩形（例如全屏遮罩/覆盖层显示或隐藏时把窗口重置回收起位置），但窗口保持裁剪、屏幕内残留厚度不可见，因此不会露出底部残留白线；插件不检测前台窗口或全屏、不识别具体应用。窗口矩形偏离收起基准（展开/收回动画帧）时立即清除裁剪区域，避免裁剪到动画中的任务栏。

### 1.7 展开（Win 键 / 开始菜单）、Win 键预判与宽限

- 厚度超过自适应阈值或未贴边时进入展开分支 `HandleExpandedLocked`：清稳定计数与光标驻留计数；若窗口当前已由本插件裁剪（`RegionApplied == true`），立即调用 `SetTaskbarWindowRegion(handle, null)` 清除裁剪区域恢复完整显示并交还 explorer（覆盖 Win 键、开始菜单、外壳滑出等展开场景）。展开保持期间不重复清除、不再裁剪。基准在宽高/显示器/贴靠边未变时保留，供下次收起匹配。
- **Win 键只读预判**：每轮读取左/右 Win 键的 `GetAsyncKeyState`，同时检查最高位 `0x8000`（当前按住）与最低位 `0x0001`（自上次查询以来按过）；最低位用于捕获宿主触发角等在同一批 `SendInput` 中瞬间按下又抬起的模拟 Win 键（10ms 轮询通常看不到其按下状态）。两个键都读取一次，避免短路求值让另一键的最低位置残留到下一 tick。
- 检测到 Win 键时立即清除已设置的裁剪区域并设置 `WinKeyGraceTicks = 15` 个 tick（10ms 下约 150ms）宽限期，覆盖 explorer 从收到 Win 键到开始滑出任务栏的动画起始时间；宽限期内即使窗口仍处于收起基准也不重新裁剪，宽限期满且仍在基准收起矩形时重新裁剪。
- **开始菜单展开**：开始菜单打开期间 `EnumWindows` 可能枚举不到任务栏窗口，此时依赖 §1.4 的已知句柄兜底继续处理缓存句柄：读到的矩形已展开（厚度超过阈值）或矩形偏离收起基准时立即清除裁剪区域，展开保持期间不重复清除；开始菜单关闭、任务栏收回精确基准后立即再次裁剪。若未做兜底，状态会被误删而区域残留，导致开始菜单与展开后的任务栏之间出现 2px 空隙。
- 实测（探针）：展开矩形 `(0,1030,1920,1080)`、收起基准 `(0,1078,1920,1128)`；开始菜单打开时 `EnumWindows` 返回列表缺少 `Shell_TrayWnd`，但按缓存句柄 `GetWindowRect` 仍可读到展开矩形，`GetWindowRgn` 仍返回原裁剪区域。

### 1.8 鼠标贴边显示

每轮只调用一次 `GetCursorPosition()`（`GetCursorPos`）。`IsCursorAtEdge`：顶部 `cursorY >= monitor.Top && cursorY < monitor.Top + tolerance`、底部 `cursorY >= monitor.Bottom - tolerance && cursorY < monitor.Bottom`、左侧 `cursorX >= monitor.Left && cursorX < monitor.Left + tolerance`、右侧 `cursorX >= monitor.Right - tolerance && cursorX < monitor.Right`，另一轴需落在显示器范围内（`[monitor.Left, monitor.Right)` / `[monitor.Top, monitor.Bottom)`）。

- **贴边容差**：`Math.Max(MinEdgeRevealTolerance = 2, 基准可见厚度 ?? 当前收起厚度)`，与 Windows 10 自动隐藏收起时残留的可见厚度对齐。实测 explorer 仅在光标位于底部 2px 内（`y >= 1078`，即收起基准/残留厚度区域）时，清除区域后才自动展开；高 DPI 下基准可见厚度更大（如 5px）时触区随之扩大。
- **驻留判定**：光标位于任务栏对应屏幕边缘需**连续停留达到 `CursorEdgeDwellTicks = 6` 个 tick（10ms 下约 60ms）**，才清除裁剪区域并交给 explorer 原生自动隐藏展开；驻留未满期间不清除，光标短暂掠过/手势起手划过屏幕边缘不会放出任务栏。驻留期间不采样、不裁剪。光标仍在贴边时保持当前状态、不重复清除。
- **离开后**：光标离开边缘时清零驻留计数；窗口仍处于收起基准矩形时首次精确观察即再次裁剪（若 explorer 尚在展开动画中，中间帧不裁剪；收回精确回到基准矩形后立即裁剪）。

### 1.9 动作语义与幂等

- `hide`：已释放失败；已处于隐藏模式时幂等成功并同步刷新一次（已裁剪窗口不重复设置区域，可发现 explorer 重启后的新窗口）；未进入时先 `IsAutoHideEnabled()`，未开启失败；进入时置 `_hiddenMode = true`，执行 `ApplyHiddenTickLocked()` + `StartMonitorLocked()`；若同步刷新抛异常则回滚 `_hiddenMode = false`、尽力调用 `RestoreAllAppliedRegionsLocked()` 清除已设置区域（失败只写诊断日志）后原样 `throw;`。
- `show`：已释放失败；置 `_hiddenMode = false`、取走线程与停止信号，持锁调用 `RestoreAllAppliedRegionsLocked()`：对每个 `RegionApplied == true` 的句柄调用 `SetTaskbarWindowRegion(handle, null)` 清除区域，成功则移除该窗口状态；失败只写诊断日志并保留裁剪记录以便后续重试（记录首个异常）；未由本插件裁剪的窗口状态直接移除、不调用原生层；无裁剪记录时直接清空状态、不枚举。再在锁外 `StopMonitorThread` 等待线程退出；恢复异常在锁外经 `ExceptionDispatchInfo` 重新抛出。未处于隐藏模式、无任务栏窗口时同样成功。
- `toggle`：在锁内读取 `_hiddenMode` 后释放锁，再转调 `Hide()` 或 `Show()`（避免在可重入锁内等待线程退出死锁）；未开自动隐藏时进入方向的切换同样失败。
- 三个动作都不读取 `TargetWindow`（手动执行 / 边缘操作 `IntPtr.Zero` 时同样正常），成功静默，`Description` 固定返回 `null`（能力说明统一由 `extension.json` 顶层 `description` 承担），不调用 `ShowToast`。

### 1.10 `Dispose` 恢复

持锁置 `_disposed = true`、记录 `shouldRestore = HasAppliedRegionLocked()`、`_hiddenMode = false` 并取走线程/信号；无裁剪记录时直接清空 `_windowStates` 且不枚举（从未进入隐藏模式时 `Dispose` 不枚举、不调用原生层）；锁外停止线程（异常只写诊断日志）；仅当存在裁剪记录时才在锁内恢复（`RestoreAllAppliedRegionsLocked()` 对每个 `RegionApplied` 句柄清除区域，内部异常只写诊断日志，`finally` 清空全部状态），重复 `Dispose` 直接返回、不抛异常。释放后 `Hide/Show/Toggle` 均返回 `Fail("任务栏控制已释放，请重新加载扩展")`，动作层转为 `InvalidOperationException`。

### 1.11 Win32 合规边界与 P/Invoke 细节

- **只使用窗口级 Win32 API**：共 13 个 `DllImport` 入口，分布于 3 个 DLL——`user32.dll`：`EnumWindows`、`GetClassNameW`、`GetWindowRect`、`MonitorFromWindow`、`GetMonitorInfoW`、`SetWindowRgn`（设置/清除区域，不移动/缩放/改可见性）、`GetWindowRgn`（只读校验）、`GetAsyncKeyState`（只读查询左/右 Win 键）、`GetCursorPos`；`gdi32.dll`：`CreateRectRgn`、`GetRgnBox`、`DeleteObject`；`shell32.dll`：`SHAppBarMessage`（仅 `ABM_GETSTATE` 只读）。不调用 `SetWindowPos`、`ShowWindow(SW_HIDE)`；不注入 DLL、不安装钩子（含 `SetWindowsHookEx` / `SetWinEventHook`）、不写注册表/系统设置、不联网、不需要管理员权限、不调用可能阻塞的 `SendMessage`。
- **为什么不注入 / 不钩子**：注入 DLL 或安装全局/线程钩子属于 `AGENTS.md` §5 明确禁止的侵入式操作，会侵入 explorer 进程并带来稳定性与许可风险。行为思路仅借鉴 task-homie「隐藏自动隐藏任务栏残留像素、处理任务栏展开/收起状态」，独立实现、无代码复用，明确不采用其注入 DLL/线程钩子做法。
- **P/Invoke 细节**：
  - 托管方法名统一带 `Native` 后缀，因此每个 `DllImport` 都显式写 `EntryPoint` 指向真实导出名（漏写会在运行时抛 `EntryPointNotFoundException`）。
  - `EnumWindows` 回调委托保存在 `static readonly` 字段，防止枚举期间委托被 GC 回收；用 `GCHandle` 把 `List<TaskbarWindow>` 传给回调并在 `finally` 中释放。
  - 回调委托无法由 `LibraryImport` 源生成器直接封送，且函数跨 user32/gdi32/shell32 三个 DLL，因此统一保留 `DllImport` 并局部 `#pragma warning disable SYSLIB1054` / `#pragma warning restore SYSLIB1054`（仓库当前唯一一处局部抑制）。
  - `GetClassName` 用 `EntryPoint = "GetClassName"` + `CharSet.Unicode` 解析到 `GetClassNameW`，固定容量 256 字符缓冲；`GetMonitorInfoW` 显式入口点 + `ExactSpelling = true`；`SetWindowRgn`、`GetWindowRgn`、`GetAsyncKeyState`、`GetCursorPos`、`CreateRectRgn`、`GetRgnBox`、`DeleteObject`、`SHAppBarMessage` 无 A/W 后缀，使用 `ExactSpelling = true`；`SHAppBarMessage` 用 `UIntPtr` 接收状态位；`APPBARDATA`/`MONITORINFO` 的 `cbSize` 由 `Marshal.SizeOf<T>()` 计算。
  - `SetTaskbarWindowRegion`：`null` 时调用 `SetWindowRgn(hwnd, IntPtr.Zero, true)` 清除区域；非空时先 `CreateRectRgn`，`SetWindowRgn` 失败才 `DeleteObject`（成功后区域句柄归系统所有）；句柄为 0 或区域无效直接返回 `false`。
  - `GetAsyncKeyState` 返回 `short`，同时检查 `0x8000` 与 `0x0001`，且左/右 Win 键都读取一次避免低位残留；`GetCursorPos` 失败返回 `(int.MaxValue, int.MaxValue)`（远离任何显示器，不会被边缘判定命中）。

### 1.12 构造轻量与可测试性

- `TaskbarController()` 构造时不访问窗口或系统设置；`TaskbarController(ITaskbarNative, int pollIntervalMs = DefaultPollIntervalMs)`（默认 10ms）为 `internal` 供测试注入假实现与长/短轮询间隔；`TaskbarExtension(TaskbarController)` 同样 `internal`；`RefreshForTest()` 在隐藏模式下确定性触发一次与后台线程相同的 `ApplyHiddenTickLocked()`。真实入口 `TaskbarExtension()` 只 new 控制器。
- 诊断日志由内部静态类 `TaskbarDiagnosticLog` 承担：始终 `Debug.WriteLine`；仅当环境变量 `WUGESTURE_TASKBAR_CONTROL_LOG` 非空时追加写入本地 UTF-8 文本文件（值为 `1`/`true`/`on` 时写 `%TEMP%\wugesture-taskbar-control.log`，其他值按路径解析；单文件上限 1 MiB，超限清空重建；写入异常全部吞掉，默认不产生文件或额外 I/O）。
- 业务失败仅「未开启自动隐藏」或「扩展已释放」两类（抛 `InvalidOperationException`，消息保留原始原因）；原生异常（如枚举/区域设置抛自定义异常）经 `catch` 记录后原样 `throw;`。

## 2. 文件职责与关键实现要点

### 2.1 文件职责

| 文件 | 职责 |
| --- | --- |
| `extensions/TaskbarControl/extension.json` | 清单：`id: wugesture.taskbar-control`、`version: 1.1.7`、`keywords: ["任务栏", "自动隐藏", "Windows 10"]`、`apiVersion: 1`、`minHostVersion: 1.18.0`、`license: AGPL-3.0-only`、入口 `WuGesture.Extensions.TaskbarControl.TaskbarExtension`；`description` 写明仅 Windows 10、需开启自动隐藏、Windows 11 无需安装 |
| `extensions/TaskbarControl/WuGesture.Extensions.TaskbarControl.csproj` | `net10.0-windows`、`AssemblyName/RootNamespace`、`ProjectReference` 引用 `$(WuGestureSdkProject)`（`<Private>false</Private>`）、复制 `extension.json`/`README.md` 到输出、`InternalsVisibleTo` 测试工程 |
| `TaskbarExtension.cs` | 入口类型（`IWuGestureExtension` + `IDisposable`）：公共无参构造（真实控制器）与 `internal` 构造（测试注入）；`GetActions()` 返回 `hide`/`show`/`toggle` 三个私有 `TaskbarAction`，`Description` 返回 `null`；`Dispose()` 转发给控制器并 `GC.SuppressFinalize`；动作内 `try/catch`：`!result.Success` 抛 `InvalidOperationException(result.Error)`，`catch` 只 `Debug.WriteLine` 后 `throw;`，不调用 `ShowToast` |
| `TaskbarController.cs` | 核心逻辑（常驻隐藏模式 + 区域裁剪 + 稳定判定/固定基准 + 已知句柄兜底 + 光标贴边驻留 + Win 键预判）：`Hide`/`Show`/`Toggle`/`Dispose`；`_gate` 锁、`_hiddenMode`、`_disposed`、`_monitorThread` + `_monitorStopSignal`；`_windowStates` 每句柄状态（`TaskbarBaseline` 固定基准快照、`LastRect`/`HasLastRect`、`StableTicks`、`EdgeDwellTicks`、`WinKeyGraceTicks`、`WasExpanded`、`RegionApplied`）；常量 `AutoHideDisabledMessage`、`DefaultPollIntervalMs = 10`、`CursorEdgeDwellTicks = 6`、`WinKeyGraceTicks = 15`、`MinEdgeRevealTolerance = 2`、`StableTickCount = 3`；`RefreshForTest()`、`ApplyHiddenTickLocked()`、`HandleExpandedLocked()`、`ApplyRegionLocked()`、`ClearRegionLocked()`、`GetCollapsedWindowRegion()`、`UpdateStability()`、`RestoreAllAppliedRegionsLocked()`、`HasAppliedRegionLocked()`；纯函数 `TryGetDockedEdge` / `IsCursorAtEdge` / `IsExactBaselineRect` / `IsSameWindowRect` / `DescribeWindowState` / `FormatRect` |
| `TaskbarDiagnosticLog.cs` | 可选诊断日志：始终 `Debug.WriteLine`；仅环境变量 `WUGESTURE_TASKBAR_CONTROL_LOG` 已设置时向本地 UTF-8 文本文件追加（`1`/`true`/`on` → `%TEMP%\wugesture-taskbar-control.log`，其他值按路径解析；单文件上限 1 MiB；写入失败吞掉不影响控制逻辑） |
| `ITaskbarNative.cs` | `TaskbarWindow(IntPtr Handle, bool IsPrimary)`、`TaskbarRect(Left, Top, Right, Bottom)`（含 `Width`/`Height`）、`TaskbarBounds(TaskbarRect Window, TaskbarRect Monitor)` 与 `internal interface ITaskbarNative`：`FindTaskbarWindows()`、`TryGetTaskbarWindow(IntPtr, out TaskbarWindow)`、`IsAutoHideEnabled()`、`TryGetTaskbarBounds(IntPtr, out TaskbarBounds)`、`SetTaskbarWindowRegion(IntPtr, TaskbarRect?)`、`IsTaskbarWindowRegionApplied(IntPtr, TaskbarRect)`、`IsWindowsKeyPressed()`、`GetCursorPosition()` |
| `Win32TaskbarNative.cs` | 默认 Win32 实现：`EnumWindows` + `GetClassNameW` 识别主/副任务栏并支持单句柄类名校验；`SHAppBarMessage(ABM_GETSTATE)` 只读检测；`GetWindowRect` + `MonitorFromWindow` + `GetMonitorInfoW` 返回窗口矩形与 `rcMonitor`；`SetWindowRgn` / `GetWindowRgn` / `CreateRectRgn` / `GetRgnBox` / `DeleteObject` 设置/校验/清除裁剪区域；`GetAsyncKeyState` 只读检测 Win 键（含瞬间按键低位）；`GetCursorPos` 读取光标屏幕坐标 |
| `TaskbarOperationResult.cs` | `internal readonly record struct TaskbarOperationResult(bool Success, string? Error)`，工厂 `Ok` / `Fail(string)`，中文失败原因 |
| `README.md` | 面向用户的功能、动作表、建议手势绑定、扩展页手动执行、安装目录、系统影响、恢复方法、已知限制、`minHostVersion`、许可、发行说明 |
| `tests/WuGesture.Extensions.Tests/TaskbarControllerTests.cs` | 44 项控制器单测（见 §3） |
| `tests/WuGesture.Extensions.Tests/Win32TaskbarNativeTests.cs` | 7 项原生只读/入口点测试（见 §3） |

### 2.2 可复用模式（供新插件参考）

- **外部依赖抽象为内部接口**：把 Win32/时间/文件/进程等不可控依赖收拢到一个 `internal interface`（如 `ITaskbarNative`），核心逻辑只依赖接口；公共无参构造使用真实实现，`internal` 构造接受注入。
- **结果类型转异常**：核心逻辑返回 `TaskbarOperationResult`（`Success` + 中文 `Error`）；动作边界把失败翻译为 `InvalidOperationException(result.Error ?? "任务栏操作失败")`，`catch` 记录 `Debug.WriteLine` 后 `throw;`；`Dispose` 路径完全吞异常（仅 `Debug.WriteLine`）。
- **入口薄、控制器厚**：入口类只做契约适配（动作元数据、异常记录与传播）；状态与同步逻辑集中在控制器，便于测试。
- **只读前置检查 + 可操作错误消息**：对系统开关只查不改，前置条件不满足时直接失败，错误消息给出中文设置路径。
- **后台监视 + 锁 + 幂等释放**：后台线程（`IsBackground = true`）+ 停止信号 + 超时 `Join` + 同一把锁 + 所有权标记（`_hiddenMode` / `_windowStates`）+ 先清状态再尽力恢复 + 释放不抛异常；不持锁等待线程退出；线程循环捕获所有异常不逃逸。
- **只裁残留厚度而不是移动/隐藏窗口**：对会被 explorer 动画与覆盖层切换反复改写矩形的系统窗口，先判定矩形连续稳定再采集固定基准，在收起基准处用 `SetWindowRgn` 只裁掉屏幕内残留厚度（不动矩形、不改可见性），需要显示时清除区域交还 explorer；每 tick 只读校验区域并在被系统重置后补设；枚举遗漏时按已知句柄校验继续处理，避免状态误删。
- **`InternalsVisibleTo` 开放测试**：插件工程只对测试程序集开放 `internal`，不把内部类型变成 `public` API。

## 3. 专项测试覆盖点（51 项：控制器 44 + 原生 7）

`TaskbarControllerTests.cs`（44 项）：

| # | 测试方法 | 覆盖点 |
| --- | --- | --- |
| 1 | `HideAndToggleWhenAutoHideDisabledFailWithGuidanceAndHideNothing` | 未开启自动隐藏时 `Hide()`、`Toggle()` 均失败、错误含「自动隐藏」指引；不裁剪任何窗口、不进入隐藏模式；`RefreshForTest()` 也不调用区域操作 |
| 2 | `DefaultPollIntervalConstantIs10Milliseconds` | 默认轮询间隔常量为 `10`（`TaskbarController.DefaultPollIntervalMs`） |
| 3 | `HideTrimsCollapsedBottomTaskbarsAfterStableTicksAndLeavesExpandedUntouched` | 收起的主/副底部任务栏（可见厚度 2px）经 `Hide()` + 2 次同步刷新连续稳定 3 个 tick 后设置裁剪区域；已展开的副任务栏不裁剪；窗口矩形保持基准收起矩形不变 |
| 4 | `HideTrimsCollapsedTaskbarsAlongTopLeftAndRightEdges` | 顶部/左侧/右侧/底部收起任务栏连续稳定后按对应边计算并设置裁剪区域，窗口矩形保持不变 |
| 5 | `RepeatedHideIsIdempotentAndDoesNotTrimAgain` | 连续两次 `Hide()` 均成功，已裁剪且区域仍一致的窗口不重复调用 |
| 6 | `ExpandedTrimmedWindowIsRestoredImmediatelyOnExplorerExpandAndRetrimmedAfterCollapse` | 裁剪状态下 explorer 展开窗口（矩形移到展开位置，模拟 Win 键/开始菜单）：立即清除区域并保持矩形；展开保持期间不重复清除/裁剪；收回精确回到基准收起矩形后立即再次裁剪 |
| 7 | `EnumerationMissWhileWindowStillExistsKeepsStateAndClearsRegionOnExpand` | 模拟开始菜单打开期间 `EnumWindows` 枚举遗漏但句柄仍有效且已展开：按缓存句柄继续处理，保留状态并清除区域；展开保持期间不重复清除；收回基准立即重新裁剪；枚举恢复后不重复裁剪，`Show()` 仍能清除区域 |
| 8 | `TrimmedWindowRectResetByOverlayDoesNotMoveWindowAndRetrimsAfterTransientFrame` | 裁剪状态下模拟全屏覆盖层切换使 explorer 重置窗口矩形回基准：区域保持、不露白线；矩形短暂处于收起动画帧（偏离基准）时清除区域；回到基准立即重新裁剪；`Show()` 才清除区域，矩形从未被改动 |
| 9 | `CursorAtScreenEdgeClearsRegionOnlyAfterDwellAndRetrimsAfterLeaving` | 上/下/左/右四种边缘：光标进入贴边触区后需连续驻留 `CursorEdgeDwellTicks` 个 tick 才清除区域（驻留未满不清除）；仍贴边时保持完整显示、不重复清除；光标离开且窗口仍在基准收起矩形时立即再次裁剪；矩形始终不变 |
| 10 | `BriefCursorTouchAtScreenEdgeDoesNotClearTrimmedTaskbar` | 光标短暂掠过屏幕边缘（驻留未达到 `CursorEdgeDwellTicks`）后离开：任务栏保持裁剪，不清除区域、矩形不变 |
| 11 | `HideDoesNotTrimTaskbarWhileCursorAtEdgeAndTrimsAfterLeaving` | 进入隐藏模式时光标正贴底边：任务栏保持完整显示、不裁剪、不采集基准；光标离开后稳定收起的任务栏采集基准并裁剪 |
| 12 | `CursorAtEdgeClearThenExplorerExpandsAndRetrimsAfterCollapse` | 光标贴边驻留达到阈值清除区域后 explorer 滑出展开（含动画中间帧）；展开保持显示；光标离开后收回动画中间帧（厚度 30/15/7px）均不裁剪；收回精确回到基准收起矩形时立即再次裁剪 |
| 13 | `CursorEdgeToleranceFollowsBaselineVisibleThickness` | 高 DPI/高窗口：高度 50、收起残留厚度 5px，贴边触区取基准可见厚度 5px；光标距底边 4px 驻留达到阈值后清除区域 |
| 14 | `BaselineIsNotOverwrittenByIntermediateFramesAndRepeatedCyclesDoNotMoveWindow` | 展开/收回动画中间帧不覆盖基准；多次展开→收起循环均精确回到同一基准矩形并再次裁剪；窗口矩形始终不变 |
| 15 | `UnstableAnimationFramesAreNotTrimmedUntilStableCollapse` | 每个 tick 位置都在变化的收起动画中间帧（厚度 3/7/9px）既不采样也不裁剪；稳定在厚度 5px 位置连续 3 个完全一致 tick 后才采集基准并裁剪；展开后回到该稳定基准立即裁剪；`Show()` 恢复后矩形从未被本插件移动 |
| 16 | `SlowSlidingCollapsedAnimationIsNotSampledUntilRectIsExactlyStable` | 慢速收起动画每 tick 仅位移 2px（厚度 4/6/8/10px 仍 ≤ 收起阈值）连续多个 tick 不采样、不裁剪；矩形完全一致连续 3 个 tick 后才采集基准并裁剪；展开后回到精确基准立即裁剪 |
| 17 | `HighResidualThicknessAboveFourIsStillCollapsedAndTrimmed` | 窗口高度 50px 时自适应阈值 12px，收起残留厚度 5px（>4px）仍判为收起并裁剪；`Show()` 后清除区域、矩形不变 |
| 18 | `BaselineInvalidatedWhenWindowSizeChangesAndRecollectedAfterStableCollapse` | 窗口高度 40→50 变化后基准失效并丢弃，展开时清除已裁剪区域；新尺寸下收起（残留 5px）需稳定 3 个 tick 后采集新基准并裁剪 |
| 19 | `BaselineInvalidatedWhenMonitorRectChangesAndRecollectedAfterStableCollapse` | 显示器矩形变为 1920x1080 后基准失效，展开时清除区域；新显示器下收起稳定 3 个 tick 后采集新基准并裁剪 |
| 20 | `BaselineInvalidatedWhenDockedEdgeChangesAndRecollectedAfterStableCollapse` | 贴靠边从底部变为顶部后基准失效，展开时清除区域；顶部收起（残留厚度 2px）稳定 3 个 tick 后采集新基准并裁剪 |
| 21 | `StableCollapsedPositionResetByExplorerRecollectsBaseline` | explorer 稳定把收起位置改到新位置（厚度 8px）：稳定 3 个 tick 后重采基准；展开时清除区域；收回精确回到新基准立即裁剪（旧基准不再匹配） |
| 22 | `ExplorerRestartPrunesVanishedHandleAndTrimsNewWindows` | explorer 重启后清理已消失句柄的状态（不尝试恢复已消失窗口）；旧句柄被复用于展开窗口时不裁剪/不清除；新主/副任务栏窗口连续稳定 3 个 tick 后被裁剪 |
| 23 | `ShowRestoresOnlyTrimmedWindowsAndIsIdempotent` | `Show()` 只对由本插件裁剪的窗口清除区域；再次 `Show()` 幂等不重复调用 |
| 24 | `ShowWhenNotHiddenAndWithoutWindowsSucceeds` | 未处于隐藏模式且无任务栏窗口时 `Show()` 成功、不枚举不调用区域操作；隐藏模式下无任务栏窗口 `Show()` 同样成功 |
| 25 | `ShowStopsBackgroundMonitor` | `Show()` 停止后台监视线程并清除区域，之后状态变化不再触发裁剪/清除 |
| 26 | `ToggleSwitchesBetweenHiddenModeAndNormalMode` | `Toggle()` 正常→隐藏模式（稳定后裁剪）→退出隐藏模式（清除区域、停止监视）→再次切换重新进入并裁剪 |
| 27 | `DisposeInHiddenModeClearsRegionsStopsMonitorAndRejectsActions` | 隐藏模式下 `Dispose()` 清除已设置区域、停止监视；可重复释放不抛；释放后 `Hide/Show/Toggle` 均失败并带错误消息 |
| 28 | `DisposeWhenRegionUpdateThrowsSwallowsExceptionAndIsIdempotent` | 释放恢复时区域调用抛异常被吞、只尝试一次；再次 `Dispose` 不重试不抛 |
| 29 | `DisposeWithoutHideDoesNotEnumerateOrTrim` | 从未进入隐藏模式时 `Dispose` 不枚举、不调用区域操作（`EnumerateCalls == 0`） |
| 30 | `HideWhenSynchronousTickThrowsRollsBackHiddenModeAndRethrows` | 进入隐藏模式时同步刷新抛异常：隐藏模式回滚、不调用区域操作；故障解除后可重新进入并连续稳定后裁剪 |
| 31 | `HideWithoutWindowSucceedsAndTrimsWindowThatAppearsLater` | 隐藏时无任务栏窗口仍成功；稍后出现的新窗口经 3 次刷新稳定后裁剪 |
| 32 | `RegionFailureIsRetriedOnNextTick` | 首次区域设置调用返回失败：窗口暂时保持完整显示、裁剪记录不置位；下一 tick 重试成功；成功后不再重复调用 |
| 33 | `WindowsKeyPressClearsRegionImmediatelyAndGracePreventsImmediateRetrim` | 检测到 Win 键按下不等 explorer 移动矩形立即清除区域；松开后在 `WinKeyGraceTicks` 宽限期内不重新裁剪；宽限期满且仍在收起基准时重新裁剪，矩形不变 |
| 34 | `RegionResetByExplorerIsDetectedAndReapplied` | 模拟 explorer 自行清除/重置窗口区域：下一 tick 只读校验发现区域缺失并补设；补设成功后不重复调用 |
| 35 | `BackgroundMonitorSyncsStateChangesAtShortInterval` | 短轮询间隔下后台线程自动同步：首次稳定裁剪、展开→清除、再收起→裁剪、explorer 重启的新句柄→自动裁剪；`Show()` 清除区域 |
| 36 | `GetActionsExposesStableIdsDisplayNamesAndNullDescriptions` | 动作 ID `hide/show/toggle`、中文显示名；动作 `Description` 均为 `null` |
| 37 | `HideActionWithZeroTargetWindowEntersHiddenModeAndTrimsCollapsedOnly` | `TargetWindow == IntPtr.Zero` 时 `hide` 动作正常进入隐藏模式，稳定后只裁剪收起任务栏且不抛异常 |
| 38 | `ShowAndToggleActionsSucceedWithoutThrowing` | `TargetWindow == IntPtr.Zero` 时 `show` 成功不抛；`toggle` 两次分别在进入隐藏模式（稳定后裁剪）与退出（清除区域）间切换 |
| 39 | `HideAndToggleActionsWhenAutoHideDisabledThrowInvalidOperationExceptionWithMessage` | 未开启自动隐藏时 `hide`/`toggle` 动作抛 `InvalidOperationException`，消息含「自动隐藏」，不调用区域操作 |
| 40 | `ActionsAfterDisposeThrowInvalidOperationExceptionWithDisposedMessage` | 释放后三个动作均抛 `InvalidOperationException`，消息含「已释放」 |
| 41 | `ActionWhenEnumerationThrowsPropagatesSameException` | 枚举抛 `InvalidOperationException("枚举失败")` 时动作不吞异常，原样抛出同一异常实例（`Assert.Same`） |
| 42 | `ActionWhenNativeThrowsCustomExceptionPropagatesSameException` | 原生实现抛自定义异常类型时动作原样传播同一异常实例（`Assert.Same`） |
| 43 | `DisposeExtensionAfterHideRestoresTaskbar` | 入口 `TaskbarExtension.Dispose` 重复调用只清除一次区域且不抛 |
| 44 | `DefaultConstructorExposesEntryContractAndThreeActions` | 存在公共无参构造；实现 `IWuGestureExtension` 与 `IDisposable`；默认构造 + 未隐藏时释放不访问真实任务栏 |

`Win32TaskbarNativeTests.cs`（7 项）：

| # | 测试方法 | 覆盖点 |
| --- | --- | --- |
| 1 | `AllDllImportEntryPointsExistInDeclaredLibraries` | 反射遍历所有 `DllImport` 方法并强制登记在预期映射中；校验每个入口点在声明的 DLL 中真实存在且导出名正确：user32（`EnumWindows`、`GetClassNameW`、`GetWindowRect`、`MonitorFromWindow`、`GetMonitorInfoW`、`SetWindowRgn`、`GetWindowRgn`、`GetAsyncKeyState`、`GetCursorPos`）、gdi32（`CreateRectRgn`、`GetRgnBox`、`DeleteObject`）、shell32（`SHAppBarMessage`），显式断言关键入口点在预期映射中 |
| 2 | `FindTaskbarWindowsReturnsNonNullListWithoutThrowing` | 对真实窗口只读枚举冒烟：不抛异常、返回非 null 列表、句柄非 0（不调用 `SetTaskbarWindowRegion`，以免影响测试桌面） |
| 3 | `IsAutoHideEnabledReturnsBoolWithoutThrowing` | `SHAppBarMessage(ABM_GETSTATE)` 只读查询可调用、不抛异常（不断言具体值，避免受 CI/桌面环境影响） |
| 4 | `GetCursorPositionDoesNotThrow` | `GetCursorPos` 只读查询当前光标可调用、不抛异常（不断言具体坐标） |
| 5 | `IsWindowsKeyPressedReturnsBoolWithoutThrowing` | `GetAsyncKeyState` 查询左/右 Win 键（含「自上次查询以来按过」低位）可调用、不抛异常（不断言具体值） |
| 6 | `TryGetTaskbarWindowRecognizesDiscoveredWindowsAndRejectsZeroHandle` | 对真实发现的每个任务栏窗口按句柄校验类名可识别并返回相同主/副标记；0 句柄返回 `false` |
| 7 | `TryGetTaskbarBoundsForDiscoveredWindowsReturnsTrueWithNonZeroRectangle` | 对真实发现的每个任务栏窗口只读查询窗口矩形与显示器 `rcMonitor` 矩形，宽高均为正（无任务栏窗口时直接通过）；不改变任何真实任务栏窗口 |

## 4. TaskbarControl 专项 FAQ 与排障

- **为什么用 `SetWindowRgn` 只裁残留厚度，而不是隐藏窗口或移出屏幕？** 见 §1.2：1.1.6 的 `SWP_HIDEWINDOW` 会导致任务栏全白、Win 键不出现、切换后上移无法复原；1.1.1～1.1.5 的移出屏幕方案会被 explorer 在全屏遮罩/覆盖层切换时重置回收起位置露出 2px 白线。任务栏窗口保持可见且矩形由 explorer 管理，只裁掉屏幕内残留厚度，既不会露白线，也不干扰 explorer 状态机。
- **为什么不再使用 1.1.0 的四周向内裁剪？** 四周内缩会切掉任务栏底部运行标注、在图标周围产生空隙；1.1.7 只裁掉屏幕内残留厚度那一条（如底部裁掉窗口顶部 `thickness` 行），窗口其余部分在屏幕外不被绘制，展开时清除区域完整显示。
- **手势/音量亮度遮罩或其他应用全屏遮挡时任务栏白线闪一下怎么办？** 见 §1.6：只要窗口处于裁剪状态，覆盖层切换导致 explorer 重置窗口矩形不会露出屏幕内残留厚度；每 tick 校验区域并在被 explorer 重置后补设。若仍异常可设置环境变量 `WUGESTURE_TASKBAR_CONTROL_LOG=1` 复现一次，查看 `%TEMP%\wugesture-taskbar-control.log` 中「位置变化」「已设置/补设任务栏窗口裁剪区域」「进入展开状态」「已清除任务栏窗口裁剪区域」记录定位路径。
- **鼠标贴边如何展开？** 见 §1.8：光标到达任务栏对应屏幕边缘贴边触区（底部为距底边 `max(2, 基准可见厚度)` 像素内）并连续停留达到 `CursorEdgeDwellTicks = 6` 个 tick（约 60ms）后清除裁剪区域，交给 explorer 原生自动隐藏展开；驻留未满期间不清除；光标离开且任务栏收回基准收起矩形后立即再次裁剪。
- **按 Win 键 / 触发角发 Win 键时如何处理？** 见 §1.7：手动按住由 `GetAsyncKeyState` 最高位捕获；宿主触发角在同一批 `SendInput` 中瞬间按下又抬起的模拟 Win 键由最低位 `0x0001` 捕获。检测到即清除区域并进入约 150ms 宽限期，避免 explorer 刚开始滑出时仍被裁剪；explorer 将任务栏滑出后（厚度超过自适应阈值或未贴边）同样立即清除区域（底部运行标注等完整可见）。
- **开始菜单打开时任务栏和开始菜单之间出现 2px 空隙？** 见 §1.4/§1.7：Windows 10 开始菜单打开期间 `EnumWindows` 会暂时枚举不到 `Shell_TrayWnd`，旧逻辑误判窗口消失并丢弃 `RegionApplied`/基准，导致展开后的任务栏仍保留顶部 2px 裁剪。1.1.7 对已知句柄用 `GetClassName` 校验并继续处理，展开时清除区域、收起后重新裁剪；对应回归测试 `EnumerationMissWhileWindowStillExistsKeepsStateAndClearsRegionOnExpand`。
- **10ms 轮询开销多大？** 仅在隐藏模式期间存在一条后台线程，每 10ms 唤醒一次做实时枚举、`GetWindowRect`/`GetMonitorInfoW` 几何与自适应阈值计算、稳定性/驻留/Win 键计数、一次 `GetCursorPos`、区域只读校验，只有状态变化或区域缺失时才调用 `SetWindowRgn`；空闲时几乎全是只读查询，开销极小但非零。退出隐藏模式、`show`、禁用/重载/退出（`Dispose`）即停止。首次收起需连续稳定 3 个 tick（约 30ms），精确回到基准收起矩形时首次观察即裁剪。
- **诊断日志怎么开、写了什么？** 见 §1.12：设置环境变量 `WUGESTURE_TASKBAR_CONTROL_LOG`（`1`/`true`/`on` 或具体文件路径）后重启宿主，插件在本地文本文件追加关键事件（进入/退出隐藏模式、任务栏窗口发现/消失、位置变化、基准失效/采集、展开/收起、设置/补设/清除裁剪区域成功或失败、Win 键预判、光标贴边驻留），单文件上限 1 MiB；默认关闭，不产生文件、不联网上报。排查完取消环境变量即可。
- **按 Win 键无法唤出任务栏 / 任务栏全白 / 图标消失 / 切换后整体上移无法复原？** 这些是 1.1.6 隐藏顶层窗口方案的问题，已在 1.1.7 废弃；请确认加载的是 1.1.7 且扩展目录内没有旧版本残留文件（覆盖解压到 `%AppData%\WuGesture\extensions\wugesture.taskbar-control\` 后重启宿主或重载扩展）。
- **执行 `hide`/`toggle` 报「未开启 Windows 任务栏自动隐藏…」？** 插件只读检测自动隐藏，不会替用户修改设置；按提示在系统设置开启「自动隐藏任务栏」后重试。失败时不裁剪任何任务栏窗口、不启动监视线程。
- **Windows 11 能用本插件吗？** 不需要：Windows 11 默认自动隐藏任务栏已无残留白线，直接使用系统自带自动隐藏即可；本插件仅面向 Windows 10，不做 OS 版本守卫。若已在 Win11 安装，执行 `show`、禁用或卸载即可恢复。
- **插件是否修改系统设置 / 注册表？** 否：自动隐藏仅通过 `SHAppBarMessage(ABM_GETSTATE)` 只读检测；只对任务栏窗口做可逆的裁剪区域设置（`SetWindowRgn`），不移动窗口、不改变窗口矩形/可见性/任务栏形状或内容，不改注册表、组策略、任务栏布局或自动隐藏开关。
- **为什么不注入 DLL / 不装钩子？** 见 §1.11：属于 `AGENTS.md` §5 明确禁止的侵入式操作；只用窗口级 Win32 API 实现裁剪/清除区域与只读查询，独立实现、无第三方代码复用。
- **`Dispose` 未被调用 / 任务栏未恢复？** 通用排查顺序见 [`../扩展开发指南.md`](../扩展开发指南.md) §13.10；本插件专属要点：入口 `TaskbarExtension.Dispose` 转发到 `_controller.Dispose()`；所有权标记为 `_hiddenMode` 与每句柄 `_windowStates`（基准快照、稳定性追踪、光标驻留、Win 键宽限与 `RegionApplied`）；`Dispose` 仅在存在由本插件设置区域的窗口（`HasAppliedRegionLocked()`）时恢复，无裁剪记录时直接清空状态、不枚举不调用原生层；恢复时对所有 `RegionApplied` 窗口调用 `SetTaskbarWindowRegion(handle, null)`，单个失败不中断其余恢复，最后清空全部 `_windowStates`。若进程被强杀 / 崩溃，任务栏窗口可能暂时保持裁剪：重新加载扩展并执行一次 `show`，或重启 `explorer.exe` 即可恢复。
- **验证 `Dispose` 恢复的单测**：`DisposeInHiddenModeClearsRegionsStopsMonitorAndRejectsActions`、`DisposeWhenRegionUpdateThrowsSwallowsExceptionAndIsIdempotent`、`DisposeWithoutHideDoesNotEnumerateOrTrim`、`DisposeExtensionAfterHideRestoresTaskbar`（见 §3）。

## 5. 手工验收清单（Windows 10 实机）

> 通用验收项（安装加载、Debug 宿主版本 0.0.0、扩展缺失、清单错误回归、zip 结构等）见 [`../扩展开发指南.md`](../扩展开发指南.md) §9.4。以下为 TaskbarControl 专项场景，需在 **Windows 10 开启系统「自动隐藏任务栏」** 且使用 Release 宿主的环境下执行。

- [ ] **前置条件（未开自动隐藏）**：在 Windows 10 且未开启「设置 → 个性化 → 任务栏 → 自动隐藏任务栏」时执行 `hide`/`toggle`：动作失败，扩展页 `extension-action-result` 的 `success=false`，`error` 为「扩展动作执行失败：未开启 Windows 任务栏自动隐藏：请先在 设置 → 个性化 → 任务栏 中开启“自动隐藏任务栏”后再试」；任务栏窗口没有任何变化。
- [ ] **隐藏模式基本行为**：开启系统自动隐藏后（任务栏自动收起，通常仍有残留白线）执行 `hide`：进入隐藏模式，窗口连续稳定收起 3 个 tick（约 30ms）后采集基准并用 `SetWindowRgn` 裁掉屏幕内残留厚度（窗口矩形保持 `(0,1078,1920,1128)` 不变），残留白线消失；窗口始终可见、未被移动/缩放/隐藏，形状与内容未被修改。
- [ ] **Win 键 / 开始菜单展开与收起**：隐藏模式下按 Win 键或打开开始菜单：explorer 将任务栏滑出，插件清除裁剪区域，任务栏完整显示（底部运行标注正常、无裁切、与开始菜单之间无空隙、无图标上移/托盘空白）；关闭后收回基准收起矩形，精确回到基准即再次裁剪。
- [ ] **开始菜单枚举遗漏回归**：隐藏模式下打开开始菜单反复观察，并开启 `WUGESTURE_TASKBAR_CONTROL_LOG=1` 检查日志：任务栏展开期间不再出现「任务栏窗口已消失」、清除区域后无 2px 顶部空隙；开始菜单关闭后恢复裁剪。
- [ ] **触发角 / 手动 Win 键预判**：宿主左下角触发角发送 Win 键及手动按 Win 键，任务栏均完整展开且与开始菜单之间无 2px 空隙。
- [ ] **反复隐藏 / 展开不漂移**：连续多次展开→收起（含快速连按 Win 键制造动画中间帧）：基准不被中间帧覆盖，窗口矩形始终由 explorer 接管、插件从不移动窗口，`show` 后任务栏图标与开始按钮不偏移。
- [ ] **任意全屏遮罩/覆盖层不闪白线**：隐藏模式下触发宿主手势提示、音量/亮度 OSD，以及其他应用的全屏遮罩/覆盖层（如游戏、录屏、OBS、浏览器全屏、第三方悬浮层）：任务栏窗口保持裁剪，不出现可见白线；可查看日志中「已设置/补设任务栏窗口裁剪区域」「进入展开状态」记录确认命中。
- [ ] **鼠标贴边展开与短暂触边**：隐藏模式下把鼠标移到任务栏所在屏幕边缘（底部距底边 2px 内）并停留约 60ms 以上，裁剪区域被清除并交 explorer 原生自动隐藏展开（完整显示）；仅短暂掠过屏幕边缘（< 60ms）不清除、不闪白线；光标仍贴边时不重复清除；鼠标离开、任务栏收回基准收起矩形后立即再次裁剪。
- [ ] **手势 / 边缘绑定与扩展页手动执行**：绑定手势或边缘操作执行 `hide`/`show`/`toggle`，行为与扩展页「执行」按钮一致；`TargetWindow == IntPtr.Zero` 下正常；多显示器同步验证副任务栏（`Shell_SecondaryTrayWnd`）随主任务栏一起裁剪/清除。
- [ ] **退出恢复**：隐藏模式下正常退出宿主（含托盘退出 / `--exit`），`Dispose` 停止监视线程并清除所有裁剪区域，任务栏恢复完整显示、系统自动隐藏行为不受影响。
- [ ] **禁用 / 重载恢复**：隐藏模式下在宿主设置 →「扩展」页禁用或重载扩展，任务栏自动恢复完整显示；禁用后重启宿主保持 `disabled`、不执行动作。
- [ ] **explorer 重启**：隐藏模式下重启 `explorer.exe`，后台线程清理旧句柄状态、自动发现新的主/副任务栏窗口并为收起状态的窗口设置裁剪区域；旧句柄被复用时不会误裁剪/误清除，不报错。
- [ ] **多显示器 / 高 DPI / 任务栏位于上、左、右边缘**：分别记录主/副任务栏在各边缘的贴边触区与裁剪/清除表现；高 DPI（如窗口高 50px、残留 5px）按自适应阈值 `max(2, 短边 / 4)` 仍判为收起，贴边触区随基准可见厚度扩大到 5px；稳定性仍要求矩形完全一致。
- [ ] **时序与裁剪行为**：记录首次收起连续 3 个 tick 稳定后裁剪、精确回到基准收起矩形首次观察即裁剪、光标贴边驻留 6 tick 后清除、短暂掠过不清除、explorer 展开（Win 键/开始菜单）立即清除等实际表现；异常时按需微调阈值或轮询间隔（改动须同步 §1、测试与 README）。
- [ ] **Windows 11 不适用确认**：勿在 Windows 11 安装本插件（系统自带自动隐藏已无残留白线）；如已安装仅需执行 `show` 或禁用/卸载即可恢复（插件不做 OS 版本守卫）。

## 6. 版本历史摘要（1.0.0 → 1.1.7）

| 版本 | 关键变化 |
| --- | --- |
| 1.0.0 | 首个发布：隐藏 / 显示 / 切换任务栏（`ShowWindow(SW_HIDE)` 方案）；发行 zip 为旧结构（根目录直接是三个文件） |
| 1.0.1 | 新 zip 结构生效（自带 `<id>/` 顶层文件夹）；修复 P/Invoke 入口点映射 |
| 1.1.0 | 常驻隐藏模式重构：放弃 `SW_HIDE`，改为只读检测系统自动隐藏 + 后台监视 + `SetWindowRgn` 2px 四周区域裁剪（该裁剪方案后在 1.1.1 废弃）；明确仅 Windows 10、需开启自动隐藏 |
| 1.1.1 | 窗口位置偏移替代区域裁剪：`SetWindowPos + SWP_NOSENDCHANGING` 沿贴靠边缘向外移出可见厚度像素、约 20ms 轮询、鼠标贴边交接、展开仅删除记录、`Show`/`Dispose` 只移回仍处移出位置的窗口 |
| 1.1.2 | 商店适配：清单新增可选 `keywords`，发版 CI 派生全局 `catalog.json`；Windows 10 行为与 1.1.1 相同 |
| 1.1.3 | 元数据精简：`hide`/`show`/`toggle` 不再单独设置 `Description`（返回 `null`），说明统一由 `extension.json` 顶层 `description` 承担；行为与 1.1.2 相同 |
| 1.1.4 | 窗口偏移基准稳定性修复：稳定判定（连续 3 tick 矩形完全一致）+ 固定基准 + 自适应收起阈值 `max(2, 短边 / 4)` + 展开冷却，位置容差 2px；修复反复隐藏/展开后图标与开始按钮偏移；动作 ID、显示名与错误消息不变，无破坏性变更；共 42 项测试 |
| 1.1.5（未发布内部迭代，并入 1.1.7） | 白线闪烁修复：轮询间隔 20ms → 10ms；任意来源将已移出任务栏重置回收起基准位置、或展开后回到基准位置时快速重新移出；光标贴边需连续驻留 6 个 tick（约 60ms）才交接 explorer；新增环境变量 `WUGESTURE_TASKBAR_CONTROL_LOG` 控制的可选本地诊断日志；共 44 项测试 |
| 1.1.6（未发布内部迭代，已废弃，并入 1.1.7） | 窗口隐藏方案试验：收起稳定时用 `SetWindowPos` + `SWP_HIDEWINDOW` 隐藏任务栏窗口、展开时 `SWP_SHOWWINDOW`；实测导致任务栏全白/图标消失、Win 键不出现、切换后整体上移无法复原、鼠标贴边无法唤出，已废弃；共 46 项测试 |
| 1.1.7 | 区域裁剪方案定稿：放弃 1.1.6 的 `SWP_HIDEWINDOW`，任务栏窗口始终可见，收起稳定时采集固定基准并用 `SetWindowRgn` 只裁掉窗口在屏幕内的残留厚度（不移动/缩放/隐藏窗口、不裁四周），explorer 重置矩形回基准仍保持裁剪不露白线；窗口矩形偏离收起基准、Win 键按下（只读 `GetAsyncKeyState` 最高位与最低位，含触发角瞬间模拟按键 + 约 150ms 宽限）或光标贴边连续驻留 6 tick 时清除区域交还 explorer 原生展开；每 tick 用 `GetWindowRgn` + `GetRgnBox` 校验区域并在被 explorer 重置后补设；开始菜单打开期间 `EnumWindows` 枚举不到任务栏窗口时对已知句柄用 `GetClassName` 校验并继续处理，避免误删状态导致开始菜单与任务栏之间 2px 空隙；13 个 Win32 导入（user32 9 + gdi32 3 + shell32 1），不注入/不钩子/不改系统设置；动作 ID、显示名、错误消息与契约不变，无破坏性变更；共 51 项测试（控制器 44 + 原生 7） |

## 7. 相关文档

- 用户安装、动作表、系统影响、恢复方法与已知限制：[`extensions/TaskbarControl/README.md`](../../extensions/TaskbarControl/README.md)
- 通用开发规范（契约、清单、生命周期、动作规范、测试、打包发版、安全红线、AI 协作）：[`docs/扩展开发指南.md`](../扩展开发指南.md)
- 插件源码与测试：`extensions/TaskbarControl/`、`tests/WuGesture.Extensions.Tests/`
- 仓库约束与发版纪律：[`AGENTS.md`](../../AGENTS.md)
