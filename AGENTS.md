# AGENTS.md — WuGesture.Extensions 插件仓库约束

> 本文件放在 `WuGesture.Extensions` 仓库根目录。它约束三类读者：贡献者、代码审查者、以及在本仓库工作的 AI 代理。
> 宿主仓库 `WuGesture`（AGPL-3.0-only）是唯一的扩展契约来源；本仓库只放插件实现，许可与宿主、SDK 统一为 **AGPL-3.0-only**。

## 1. 仓库定位

- 本仓库是 WuGesture 的扩展 monorepo：**一个目录 = 一个插件**，从设计上支持多个插件并存，各自构建、各自发版。
- 宿主仓库负责：契约 SDK（`WuGesture.Extensibility`）、扩展加载器、扩展管理页、文档。
- 本仓库不修改宿主代码；需要新的契约能力时，先向宿主仓库提 Issue/PR，再升级 SDK 版本。
- 首个插件：`extensions/TaskbarControl/`，插件 ID `wugesture.taskbar-control`，负责「隐藏任务栏（Windows 10 自动隐藏任务栏残留边线隐藏：窗口连续稳定收起后采集固定基准并用 `SetWindowRgn` 只裁掉任务栏窗口落在屏幕内的残留厚度，不移动/缩放/隐藏窗口、不裁四周，窗口始终可见且矩形由 explorer 管理；动画中间帧不采样、不裁剪；光标到达任务栏屏幕边缘并连续驻留、按 Win 键（含触发角瞬间模拟按键的只读预判）或 explorer 展开（Win 键/开始菜单）时清除裁剪区域交还 explorer；每 tick 校验并在被 explorer 重置后补设）/ 显示任务栏 / 切换」。仅适用于 Windows 10 且需先在系统设置开启「自动隐藏任务栏」（插件只读检测、不修改系统设置）；Windows 11 无需安装。

## 2. 许可与版权（硬约束）

| 对象                            | 许可                    | 说明                                                                                                      |
| ----------------------------- | --------------------- | ------------------------------------------------------------------------------------------------------- |
| 本仓库代码                         | **AGPL-3.0-only**     | 根目录 `LICENSE` 为 AGPL-3.0 全文（与宿主 `LICENSE.txt` 一致），Copyright (C) 2026 illlustionary；各插件默认沿用                 |
| SDK `WuGesture.Extensibility` | **AGPL-3.0-only**     | 位于宿主仓库 `src/WuGesture.Extensibility/`，与宿主许可一致；本仓库只按工程引用使用，不复制源码、不提交/打包 dll，不再以 NuGet/nupkg 分发 |
| 宿主 WuGesture                  | **AGPL-3.0-only**     | 不因本仓库或任何插件而改变                                                                                           |

规则：

1. **SPDX**：每个 `.cs` 文件首行标注 `// SPDX-License-Identifier: AGPL-3.0-only`。
2. **允许复用的宽松许可代码**：仅限与 AGPL-3.0-only 兼容的 MIT、BSD-2-Clause、Apache-2.0。复用（包括改写）时：
   - 保留原版权声明、许可全文与免责声明；
   - 在 `THIRD-PARTY-NOTICES.md` 登记：来源 URL、原许可、被复用的文件/函数；
   - 在被复用的文件头注明来源与许可。
   - AGPL-3.0 许可的代码来自宿主仓库，只按契约与工程引用（`ProjectReference`）使用，不得复制宿主内部源码进本仓库。
3. **禁止复制 EPL-2.0 代码**（例如 Buttery Taskbar 2）：EPL-2.0 属弱 copyleft，与 AGPL/GPL 系许可不兼容，不能混进本仓库。只允许借鉴其**行为与思路**，按 Win32 API 独立实现，不照抄代码结构、注释与命名。
4. **禁止引用宿主内部**：插件不得引用 `WuGesture.App` 或任何宿主内部程序集，也不得复制宿主内部源码；只依赖 SDK 契约（通过宿主 SDK 工程的 `ProjectReference`）。否则插件可能被认定为宿主衍生作品并突破许可边界。
5. **插件目录自带许可**：若某插件在自身目录放 `LICENSE`，以该文件为准；仅接受 `AGPL-3.0-only` 或与 AGPL-3.0 兼容的宽松许可（MIT / BSD-2 / Apache-2.0）并符合本仓库 AGPL-3.0-only 许可，同时须在 `extension.json` 的 `license` 字段声明（当前仓库统一为 `AGPL-3.0-only`）。
6. 不得移除或篡改任何第三方版权声明；不得把他人代码宣称为自有原创。

> 以上为工程层面的许可安排，不构成法律意见；重大合规判断请咨询专业人士。

## 3. 目录与命名

```text
WuGesture.Extensions/
├─ LICENSE                     # AGPL-3.0-only（AGPL-3.0 全文，仓库级）
├─ THIRD-PARTY-NOTICES.md      # 复用代码登记（见第 9 节模板）
├─ README.md                   # 仓库说明与插件列表
├─ AGENTS.md                   # 本文件
├─ Directory.Build.props       # 公共构建属性、AGPL-3.0-only 许可元数据、WuGestureSdkProject 条件路径
├─ Directory.Packages.props    # 集中管理测试包版本（SDK 不再是 NuGet 包）
├─ WuGesture.Extensions.slnx
├─ extensions/
│  └─ TaskbarControl/
│     ├─ extension.json
│     ├─ WuGesture.Extensions.TaskbarControl.csproj
│     ├─ TaskbarExtension.cs
│     ├─ TaskbarController.cs
│     ├─ ITaskbarNative.cs
│     ├─ Win32TaskbarNative.cs
│     ├─ TaskbarOperationResult.cs
│     └─ README.md
├─ shared/                     # 跨插件共享源码（如有）
├─ templates/extension-template/
├─ tests/WuGesture.Extensions.Tests/
├─ docs/
│  ├─ 扩展开发指南.md           # 通用扩展开发规范（契约、清单、生命周期、测试、打包与发版）
│  └─ extensions/
│     └─ TaskbarControl.md     # TaskbarControl 专项文档（机制设计、文件职责、专项测试、验收、版本历史）
├─ scripts/
│  ├─ pack.ps1                 # 构建并打包插件为 artifacts/<id>-<version>.zip（自带 <id>/ 顶层文件夹）
│  ├─ draft-release-notes.ps1  # 生成中文发行说明草稿到 release-notes/<标签>.md
│  ├─ tag-release.ps1          # 校验说明文件后创建附注标签并推送
│  └─ generate-catalog.ps1     # 发版 CI 从各 extension.json 与本次 zip 派生全局 artifacts/catalog.json（不入库）
├─ release-notes/              # 本地发行说明草稿与留档（.gitignore 忽略，不入库）
├─ .github/workflows/ci.yml、release.yml
├─ artifacts/                  # 打包输出（不入库；含发版派生的 catalog.json，不提交）
└─ deps/WuGesture/             # CI 检出的宿主仓库（仅 workflow 使用，不入库）
```

- **插件 ID**：官方插件占 `wugesture.*` 前缀；第三方插件必须使用自有命名空间（如 `github.<user>.<name>`、`com.<domain>.<name>`），不得占用 `wugesture.`。
- **目录名**：PascalCase，与插件短名一致（如 `TaskbarControl`，短名 `taskbar-control`，用于标签与资产名）。
- **独立工程**：每个插件一个 `.csproj`，目标框架 `net10.0-windows`，不引用其他插件；共享代码放 `shared/`，以源码链接方式引入，不单独发布。
- **动作 ID 稳定性**：插件内动作 ID（如 `hide` / `show` / `toggle`）一经发布不得改名或复用；新增动作只能追加。
- **版本**：每个插件独立语义化版本；破坏性变更升 major；`minHostVersion` 填实际接入的最低宿主版本，不得虚标。

`extension.json` 必填字段：`schemaVersion`、`id`、`name`、`version`、`entryAssembly`、`entryType`、`apiVersion`、`minHostVersion`、`license`；建议填写 `author`、`description`、`homepage`。可选字段 `keywords` 为字符串数组（`string[]`）：逐项 trim、丢弃空串、忽略大小写去重并保留首次出现、最多保留 8 个；缺失或 `null` 视为未提供，非数组或任一元素非字符串会使清单 `manifestInvalid`；建议填 2~3 个短标签（如 `["任务栏", "自动隐藏", "Windows 10"]`）。`catalog.json` 是发版 CI 从各插件 `extension.json` 与本次 zip 派生的全局插件索引，不入库、不手改（见 §6）。

## 4. SDK 引用方式（单一来源，不使用 NuGet）

- SDK 源码只在宿主仓库 `src/WuGesture.Extensibility/` 维护（AGPL-3.0-only）；本仓库不复制 SDK 源码、不提交或打包 SDK dll，也不再发布或使用 `WuGesture.Extensibility` NuGet 包（无 `nuget.config`、无 `.nuget-feed/`、无 nupkg）。
- 根 `Directory.Build.props` 定义 `WuGestureSdkProject`，按路径存在性二选一指向宿主 SDK 工程：
  - 存在 `deps\WuGesture\src\WuGesture.Extensibility\WuGesture.Extensibility.csproj` → 使用它（CI 将宿主仓库检出到 `deps/WuGesture`）；
  - 否则回退到 `..\WuGesture\src\WuGesture.Extensibility\WuGesture.Extensibility.csproj`（本地与宿主仓库并排，如 `D:\Workspace\WuGesture`）。
- 插件与模板工程以 `ProjectReference` 引用 SDK 工程，并设置 `<Private>false</Private>`，不把 SDK 程序集复制到插件输出：

  ```xml
  <ProjectReference Include="$(WuGestureSdkProject)">
    <Private>false</Private>
  </ProjectReference>
  ```

  测试工程需要 SDK 运行时程序集，使用 `<ProjectReference Include="$(WuGestureSdkProject)" />`（不设 `Private=false`）；这不影响插件打包产物。
- 插件输出目录与发布 zip 不得包含 `WuGesture.Extensibility.dll`，运行时由宿主提供；`scripts/pack.ps1` 发现即报错退出。
- 获取 SDK 的两种方式（推荐 ①）：
  1. **引用宿主 SDK 工程（推荐）**：CI 在 `.github/workflows/ci.yml` / `release.yml` 中把宿主仓库固定 tag `v1.18.0` 检出到 `deps/WuGesture`（`fetch-depth: 1`），CI 基线固定为宿主 `v1.18.0`（仅作为 SDK 构建基线，不代表宿主目标版本）；本地将宿主仓库克隆到并排目录 `..\WuGesture`，保证 `..\WuGesture\src\WuGesture.Extensibility\WuGesture.Extensibility.csproj` 存在。
  2. **引用宿主 Release ZIP 中的 SDK dll（备选）**：下载宿主 Release 资产 `WuGesture-v1.18.0-windows-x64.zip`（宿主 `v1.18.0` Release 只附带该发行包，SDK 程序集随宿主发行 ZIP 提供，不再附 nupkg），解压取出 `WuGesture.Extensibility.dll` 后以 `<Reference Include="WuGesture.Extensibility"><HintPath>...</HintPath><Private>false</Private></Reference>` 仅作编译引用，仍不得复制到插件输出。
- 升级 SDK/契约时：更新 workflow 中固定的宿主 `ref`，核对 `extension.json` 的 `apiVersion` / `minHostVersion`、本文件与本仓库文档，并把结论同步写入跨仓库协作文档 `D:\Workspace\WuGesture-Shared\扩展系统协作.md`（未关闭待办写 `扩展系统待办.md`）。

## 5. 行为与安全

- 本仓库插件在宿主进程内以**完全信任**方式运行；不得执行远程下载的代码，不得联网上报数据，不得静默修改注册表/系统设置。
- **系统状态修改必须可逆**：实现 `IDisposable`，在宿主退出、插件被禁用或重载时恢复原状（例如清除任务栏窗口的裁剪区域、还原工作区）。
- 不要求管理员权限，除非功能必需，并在 `extension.json` / README 中声明。
- 动作入口内可用 `try/catch` 做清理与记录，但**必须重新抛出异常**（`throw;`），由宿主 `ExtensionManager.TryExecute` 捕获、记录日志（`extension-execute-failed`）并转为失败结果（`success=false`，错误信息取 `GetBaseException().Message`）；业务失败（例如找不到目标窗口）同样以抛异常表达（可用 `InvalidOperationException`），不得用返回值静默失败；`Dispose()` 仍不得抛异常，恢复逻辑内部自行 `try/catch` 后仅 `Debug.WriteLine`；长耗时操作不得阻塞宿主 UI 线程。
- 动作可能由手势、边缘操作或宿主扩展页手动执行（`invoke-extension-action`）；手动执行时 `ExtensionActionContext.TargetWindow` 为 `IntPtr.Zero`，`CursorX/CursorY` 为当前光标坐标；动作必须容忍无目标窗口、可重复调用且幂等，不得依赖手势上下文；系统状态恢复仍由 `Dispose` 负责。`ShowToast` 在 v1 三条入口（手势、边缘操作、扩展页手动执行）均由宿主传 `null`，字段保留给后续版本；动作不应依赖它做失败反馈或成功提示。
- 不得对其他进程做侵入式操作（注入 DLL、安装全局钩子如 `SetWindowsHookEx` / `SetWinEventHook`、驱动）；只使用 Win32 API 的窗口/工作区级操作，不静默修改系统设置/注册表（如任务栏自动隐藏状态只做只读检测）。

## 6. 构建、测试与发布

- 构建：`dotnet build WuGesture.Extensions.slnx -warnaserror`；测试：`dotnet test`；格式：`dotnet format --verify-no-changes`。
- 本地构建需并排存在宿主仓库 `..\WuGesture`（或已检出宿主到 `deps/WuGesture`）以解析 SDK 工程；CI 在插件代码 checkout 与 `setup-dotnet` 之后、`dotnet build` 之前先执行 `Check out WuGesture host (SDK)`，把宿主仓库 `illlustionary/WuGesture` 固定 tag `v1.18.0` 检出到 `deps/WuGesture`；CI 基线固定为宿主 `v1.18.0`（仅作为 SDK 构建基线，不代表宿主目标版本）。
- **脚本运行环境（PowerShell 7）**：仓库脚本（`scripts/*.ps1`）带 `#Requires -Version 7.0`，输出中文；统一在 PowerShell 7 下以 `pwsh -NoProfile -File scripts/<脚本>.ps1` 运行，不要再用 Windows PowerShell 5.1（`powershell.exe`），避免 UTF-8 中文乱码。CI 的 `ci.yml`/`release.yml` 步骤同样使用 `shell: pwsh`。
- CI 按插件路径过滤；标签命名 `<短名>-v<semver>`（如 `taskbar-control-v1.0.0`）；Release 资产 `<id>-<version>.zip`，并随同一 Release 上传派生的 `catalog.json`（固定资产名、仓库级唯一索引，不入库）。
- **发行 zip 结构（新结构，自 v1.0.1 起）**：`artifacts/<id>-<version>.zip` 根目录只有一个 `<id>/` 顶层文件夹（如 `wugesture.taskbar-control/`），内含插件入口程序集 dll、`extension.json`、`README.md`，不含 `WuGesture.Extensibility.dll`（也不含任何 SDK dll）。用户**解压到 `%AppData%\WuGesture\extensions\`（便携模式 `<程序目录>\extensions\`）即可**，无需手动创建子目录。**例外**：已发布的 v1.0.0 zip 仍是旧结构（根目录直接是 dll、`extension.json`、`README.md` 三个文件，需手动解压到 `...\extensions\wugesture.taskbar-control\`）；文档中必须区分「v1.0.0 旧结构」与「v1.0.1 起新结构」。
- **发版流程（仿宿主）**：
  1. 更新 `extension.json` 的 `version`（语义化版本，不带 `v` 前缀），按需确认可选 `keywords`（`string[]`，建议 2~3 个短标签）与清单其余字段，并确认本地门禁全绿：`dotnet build WuGesture.Extensions.slnx -warnaserror`、`dotnet test`、`dotnet format --verify-no-changes`、`pwsh -NoProfile -File scripts/pack.ps1 -Plugin <目录名> -Configuration Release`。
  2. 写发行说明草稿：`pwsh -NoProfile -File scripts/draft-release-notes.ps1 -Plugin TaskbarControl -NextVersion 1.1.4`，生成本地草稿 `release-notes/<标签>.md`（标签形如 `taskbar-control-v1.1.4`；要求 `extension.json` 的 `version` 已更新为 `1.1.4`，且大于该插件上一个发行标签的版本）。
  3. 人工改写为面向用户的中文说明：**只描述相对上一版本的变更**，用用户能理解的语言，尽量精简；不重复全量功能、不堆内部实现细节/常量/测试明细；删去脚本自动生成的提交流水、草稿 HTML 注释与「参考」区（不得残留草稿标记）。
  4. **必须把最终正文完整展示给用户审查，经用户明确确认后才能打标签推送；未经确认不得创建或推送发行标签、不得自行发行。**
  5. 确认后运行 `pwsh -NoProfile -File scripts/tag-release.ps1 -Plugin TaskbarControl -Version 1.1.4`（可选 `-SkipPush` 只创建本地标签）。脚本校验说明文件存在且非空、不含草稿标记、`extension.json` 的 `version` 与标签一致、本地与远端均无同名标签、提示未推送提交；用 `git tag -a --cleanup=verbatim -F <说明文件>` 创建附注标签并推送。**执行前本地门禁须全绿。**
  6. 推送标签触发 `release.yml`：从附注标签正文提取发行说明到 `RELEASE_NOTES.md`（校验非空且无草稿标记），执行构建、测试、格式检查（`Check formatting`）、打包；随后执行 `Prepare previous catalog`（`gh api` 查 releases，跳过 draft/prerelease 与当前 tag，下载上一个已发布且含 `catalog.json` 的 Release 的该资产）与 `Generate plugin catalog`（调用 `scripts/generate-catalog.ps1` 输出 `artifacts/catalog.json`）；最后用 `gh release create/edit --notes-file` 创建或更新 GitHub Release（中文说明），同时上传 `<id>-<version>.zip` 与 `catalog.json`（`--clobber` 幂等）。
- **插件索引 `catalog.json`（派生，不入库）**：真源为各插件 `extensions/*/extension.json`；发版 CI 计算本次 zip 的 `sha256`/`size` 并拼 `downloadUrl`（`https://github.com/<repo>/releases/download/<tag>/<zip文件名>`），其余已发布插件的这三字段沿用上一个非当前 tag、已发布且含 `catalog.json` 的 Release 中同 `id`（忽略大小写）条目；仓库内存在但既非本次发版又找不到历史索引条目的扩展必须使生成失败（不得静默漏项）；空字符串可选字段省略；条目按 `id` 升序（区分大小写）；结构 `{ "schemaVersion": 1, "plugins": [...] }`。宿主 `ExtensionStore` 只取最新非 draft/prerelease 且含名为 `catalog.json` 资产的 Release 中的单一全局文件（不是每扩展独立文件）。**禁止手改、不入库**；详见 `docs/扩展开发指南.md` §10.6。
- **`release-notes/` 本地忽略**：`release-notes/` 被 `.gitignore` 忽略，草稿与留档只保留在本地，不要 `git add -f` 强制提交。首个已发布版本 v1.0.0 的说明已补写为本地留档 `release-notes/taskbar-control-v1.0.0.md`（不入库；其 zip 为旧结构）。
- 许可元数据：根 `LICENSE` 为 AGPL-3.0 全文；`Directory.Build.props` 的 `PackageLicenseExpression` 为 `AGPL-3.0-only`；`extension.json` 的 `license` 为 `AGPL-3.0-only`。
- 发版前本地门禁全绿；不得跳过警告或测试；不得绕过用户审核自行打标签或发行。

## 7. 文档

- 每个插件一份 `README.md`：功能、动作列表、建议手势绑定、系统影响、恢复方法、已知限制、`minHostVersion`。
- 文档分层：通用规范只在 `docs/扩展开发指南.md` 维护；每个插件一份专项开发文档 `docs/extensions/<插件目录名>.md`（机制设计、文件职责、测试覆盖点、专项 FAQ、手工验收、版本历史，当前仅 `TaskbarControl.md`），**新增插件必须同步新增专项文档**并在 `docs/扩展开发指南.md` §8 登记一行链接；插件 `README.md` 在开发/设计相关位置链接回专项文档，不重复通用规则。
- 根 `README.md` 维护插件表：ID、名称、当前版本、`minHostVersion`、许可。
- **默认中文**：面向用户的文案、发行说明、提交信息、脚本输出默认使用中文；代码注释遵循宿主仓库风格。
- 文档中的命令示例统一写 PowerShell 7 形式：`pwsh -NoProfile -File scripts/<脚本>.ps1`（CI 中使用 `shell: pwsh`，可例外按 CI 语法书写）。

## 8. 代理协作规则

1. 未经用户明确同意，不得修改文件、不得 `git commit` / `git push`。
2. 改动后先构建与测试，再汇报结果；汇报中写明修改的文件与验证结论。
3. 不擅自新增第三方依赖；需要时先说明理由并征得同意。
4. 不修改宿主仓库（`D:\Workspace\WuGesture`），除非用户另行授权。
5. 复用第三方代码前必须先更新 `THIRD-PARTY-NOTICES.md`。
6. **跨仓库协作文档长期维护**：修改任何影响扩展系统的代码或文档后，必须同步更新跨仓库协作文档（只追加结论、不改写他人记录、不在共享目录放代码/脚本/dll）；功能收尾时再落回宿主设计文档与本仓库文档，不要只在对话里口头说明。共享目录 `D:\Workspace\WuGesture-Shared\` 按三份文档分工：**例行会话只读** `扩展系统待办.md`（只记未关闭事项，关闭后从待办删除并在协作 §5 追加一行结论）；契约/约定与变更记录写 `扩展系统协作.md`（规划开始或提到契约/约定/设计时按节读取）；历史提交号、协商往来与实现细节入 `扩展系统协作-归档.md`（不默认读取，仅追溯时读）。**精简规则**：已完成且双方都已在协作文档中确认的条目，按协作文件头「精简规则」协商清理——一方在原条目旁标注「提议清理（发起方/日期）」并给出拟保留的一句摘要，另一方明确同意后，方可压缩或移出详细内容、仅保留一行结论摘要；未经对方确认不得删除他人记录，未关闭或单方完成的事项不清理。
7. **发版纪律**：发版必须走「写 `release-notes/<标签>.md` 草稿 → 人工改写 → 最终正文完整交用户审核 → 用户明确确认 → `tag-release.ps1` 打标签推送」流程；执行前本地门禁全绿。发行说明**只描述相对上一版本的变更**，用用户能理解的语言，尽量精简；不重复全量功能、不堆内部实现细节/常量/测试明细，草稿改写时删去脚本自动生成的提交流水与「参考」区。不得自行发行，不得未经用户确认创建或推送发行标签，不得跳过用户审核；`release-notes/` 为本地忽略目录，不得 `git add -f`。

## 9. 参考项目与致谢

下表「许可」列为参考项目自身的许可事实；在本仓库 AGPL-3.0-only 下仅允许复用与其兼容的宽松许可代码（MIT / BSD-2-Clause / Apache-2.0），EPL-2.0 不兼容、只可参考行为思路。

| 项目                                                                                    | 许可           | 借鉴范围                        | 是否可复制代码                                       |
| ------------------------------------------------------------------------------------- | ------------ | --------------------------- | ---------------------------------------------- |
| [task-homie](https://github.com/ihameed/task-homie)（Imran Hameed，C++）                 | BSD-2-Clause | 完全隐藏自动隐藏任务栏及其残留像素、禁用贴边唤出的思路 | 可（与 AGPL-3.0-only 兼容），须保留 BSD 版权声明与免责声明并登记     |
| [Buttery Taskbar](https://github.com/CrypticButter/ButteryTaskbar)（Luis Thiam-Nye，C#） | MIT          | 任务栏随开始菜单显示/隐藏、Win 键唤出的交互思路（1.1.x 起仅保留登记） | 可（MIT 与 AGPL-3.0-only 兼容），须保留 MIT 声明并登记          |
| [Buttery Taskbar 2](https://github.com/LuisThiamNye/ButteryTaskbar2)（Jai）             | EPL-2.0      | 仅借鉴行为与产品思路                  | **否**（EPL-2.0 与 AGPL/GPL 系许可不兼容，禁止复制代码、注释与命名） |

### `THIRD-PARTY-NOTICES.md` 模板

```markdown
# Third-Party Notices

## <项目名> — <许可>
- 来源：<仓库 URL>
- 版权：Copyright (c) <年份> <作者>
- 复用范围：<文件/函数/仅思路>
- 许可全文：见 <链接或随附 LICENSE 文件>
```

### 仓库根 `LICENSE`

根目录 `LICENSE` 为 AGPL-3.0 全文（与宿主仓库 `LICENSE.txt` 逐字节一致，Copyright (C) 2026 illlustionary），全文以该文件为准，不在本文重复粘贴；修改许可须同步宿主、SDK 与本仓库三处及共享协作文档。
