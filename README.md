# WuGesture.Extensions

WuGesture 的扩展 monorepo：**一个目录 = 一个插件**，每个插件独立工程、独立版本、独立发布。宿主仓库负责契约 SDK（`WuGesture.Extensibility`）、扩展加载器、扩展管理页与文档；本仓库只放插件实现，不修改宿主代码。

## 许可边界

| 对象 | 许可 | 说明 |
| --- | --- | --- |
| 本仓库代码与插件 | **AGPL-3.0-only** | 根目录 `LICENSE` 为 AGPL-3.0 全文（与宿主 `LICENSE.txt` 一致），Copyright (c) 2026 illlustionary；插件目录如自带 `LICENSE` 则以该文件为准（仅接受 `AGPL-3.0-only` 或与 AGPL-3.0 兼容的宽松许可），并在 `extension.json` 的 `license` 字段声明（当前统一为 `AGPL-3.0-only`） |
| SDK `WuGesture.Extensibility` | **AGPL-3.0-only** | 位于宿主仓库 `src/WuGesture.Extensibility/`，与宿主许可一致；SDK 程序集随宿主发行包 `WuGesture-v1.18.0-windows-x64.zip` 提供，不再发布/使用 NuGet 包；本仓库通过 `ProjectReference` 引用宿主 SDK 工程（CI checkout 宿主到 `deps/WuGesture`，本地并排 `..\WuGesture`），不复制源码、不提交/打包 dll |
| 宿主 WuGesture | **AGPL-3.0-only** | 不因本仓库或任何插件而改变 |

- 插件只依赖 SDK 契约，不引用 `WuGesture.App` 或任何宿主内部程序集，也不复制宿主内部源码。
- 复用的第三方代码只允许与 AGPL-3.0-only 兼容的 MIT / BSD-2-Clause / Apache-2.0，并须在 `THIRD-PARTY-NOTICES.md` 登记；EPL-2.0（如 Buttery Taskbar 2）与 AGPL/GPL 系许可不兼容，代码一律不得引入。
- 仓库约束（目录命名、行为安全、发版规则）见 `AGENTS.md`。

## 插件

| 插件 ID | 名称 | 当前版本 | 最低宿主版本 | 许可 | 目录 |
| --- | --- | --- | --- | --- | --- |
| `wugesture.taskbar-control` | 任务栏控制 | 1.1.7 | 1.18.0 | AGPL-3.0-only | `extensions/TaskbarControl/` |

> 任务栏控制 1.1.7 仅适用于 **Windows 10**，且需先在 Windows「设置 → 个性化 → 任务栏」中开启「自动隐藏任务栏」（插件只读检测，不修改系统设置）；进入隐藏模式后，窗口连续稳定收起时采集基准并用 `SetWindowRgn` 只裁掉任务栏窗口落在屏幕内的残留边线（不移动/缩放/隐藏窗口、不裁四周，窗口始终可见且矩形由 explorer 管理），任意全屏遮罩/覆盖层切换时 explorer 重置窗口矩形也不会露出残留白线；光标到达任务栏所在屏幕边缘并连续驻留、按 Win 键（含触发角瞬间模拟按键的只读预判）或打开开始菜单（explorer 展开任务栏）时清除裁剪区域完整显示，收起回基准后再次裁剪；每 tick 只读校验区域并在被 explorer 重置后补设，开始菜单打开期间枚举不到任务栏窗口时按已知句柄继续处理；支持可选本地诊断日志。Windows 11 默认自动隐藏任务栏已无残留白线，**无需安装本插件**，直接使用系统自带自动隐藏即可。

各插件的功能、动作列表、系统影响与限制见对应目录的 `README.md`。

## 目录结构

```text
WuGesture.Extensions/
├─ LICENSE                     # 仓库级 AGPL-3.0-only 许可（AGPL-3.0 全文）
├─ THIRD-PARTY-NOTICES.md      # 第三方致谢与借鉴登记
├─ README.md                   # 本文件：仓库说明与插件列表
├─ AGENTS.md                   # 仓库约束（贡献者 / 审查者 / AI 代理）
├─ Directory.Build.props       # 全仓库共用构建属性（不含 TargetFramework）；含 AGPL-3.0-only 许可元数据与 WuGestureSdkProject 条件路径
├─ Directory.Packages.props    # 集中包版本管理（仅测试包：Microsoft.NET.Test.Sdk、xunit、xunit.runner.visualstudio、coverlet.collector）
├─ WuGesture.Extensions.slnx   # 解决方案（仅包含插件与测试工程）
├─ extensions/
│  └─ TaskbarControl/          # 首个官方插件：任务栏控制
├─ templates/
│  └─ extension-template/      # 最小可复制插件模板（不参与 slnx 构建）
├─ tests/
│  └─ WuGesture.Extensions.Tests/
├─ docs/
│  ├─ 扩展开发指南.md          # 面向开发者与 AI 代理的通用开发规范（含打包与发版流程）
│  └─ extensions/
│     └─ TaskbarControl.md     # TaskbarControl 专项文档（机制设计、文件职责、专项测试、验收与版本历史）
├─ scripts/
│  ├─ pack.ps1                 # 构建并打包单个/全部插件（zip 自带 <id>/ 顶层文件夹）
│  ├─ draft-release-notes.ps1  # 生成中文发行说明草稿到 release-notes/<标签>.md
│  ├─ tag-release.ps1          # 校验说明文件后创建附注标签并推送，触发 release.yml
│  └─ generate-catalog.ps1     # 发版 CI 从各 extension.json 与本次 zip 派生全局 artifacts/catalog.json（不入库）
├─ release-notes/              # 本地发行说明草稿与留档（.gitignore 忽略，不入库）
├─ .github/workflows/
│  ├─ ci.yml                   # push / PR：检出宿主 SDK、构建、测试、格式检查（shell: pwsh）
│  └─ release.yml              # 标签 *-v*：检出宿主 SDK、从标签提取发行说明、构建测试格式检查、打包、派生 catalog.json 并发布 GitHub Release
├─ deps/WuGesture/             # CI 检出的宿主仓库（SDK 工程来源；仅 workflow 创建，不入库）
└─ artifacts/                  # 打包输出（不入库；含发版派生的 catalog.json，不提交）
```

## 环境要求

- .NET SDK 10.0.x（Windows）
- PowerShell 7（`pwsh`）：仓库脚本（`scripts/pack.ps1`、`draft-release-notes.ps1`、`tag-release.ps1`、`generate-catalog.ps1`）带 `#Requires -Version 7.0`，统一在 PowerShell 7 下以 `pwsh -NoProfile -File scripts/<脚本>.ps1` 运行；不要再使用 Windows PowerShell 5.1（`powershell.exe`），避免 UTF-8 中文乱码。CI 的 `ci.yml`/`release.yml` 步骤使用 `shell: pwsh`。
- 本地构建需要宿主仓库 `WuGesture` 与并排存在（如 `D:\Workspace\WuGesture`），用于解析 SDK 工程（见下文「SDK 引用与获取」）

每个工程自行声明 `TargetFramework` 为 `net10.0-windows`（测试工程同样如此）。`Directory.Build.props` 只提供公共属性：`Nullable=enable`、`ImplicitUsings=enable`、`TreatWarningsAsErrors=true`、`AnalysisLevel=latest-recommended`、`EnableNETAnalyzers=true`、`Deterministic=true`、`PackageLicenseExpression=AGPL-3.0-only`，以及仅在 `CI=true` 时开启的 `ContinuousIntegrationBuild`；并通过 `WuGestureSdkProject` 条件属性解析宿主 SDK 工程路径。`Directory.Packages.props` 启用中央包版本管理（`ManagePackageVersionsCentrally=true`），仅固定 4 个测试包版本（`Microsoft.NET.Test.Sdk` 18.13.0、`xunit` 2.9.3、`xunit.runner.visualstudio` 4.0.2、`coverlet.collector` 10.1.1），工程里的 `PackageReference` 不写 `Version`；SDK 不再是 NuGet 包。

## SDK 引用与获取

扩展契约 SDK `WuGesture.Extensibility`（AGPL-3.0-only）源码只在宿主仓库 `src/WuGesture.Extensibility/` 维护，本仓库不复制其源码、不提交或打包 SDK dll，也不再使用 NuGet 包（仓库已无 `nuget.config`、无 `.nuget-feed/`、无 nupkg）。

插件与模板工程通过 `ProjectReference` 直接引用宿主 SDK 工程：

```xml
<ProjectReference Include="$(WuGestureSdkProject)">
  <Private>false</Private>
</ProjectReference>
```

`Directory.Build.props` 按路径存在性解析 `WuGestureSdkProject`：

1. 若存在 `deps\WuGesture\src\WuGesture.Extensibility\WuGesture.Extensibility.csproj` → 使用它（CI 将宿主 checkout 到 `deps/WuGesture`）；
2. 否则回退到 `..\WuGesture\src\WuGesture.Extensibility\WuGesture.Extensibility.csproj`（本地并排仓库，如 `D:\Workspace\WuGesture`）。

`<Private>false</Private>` 让 SDK 只提供编译期引用，不把 `WuGesture.Extensibility.dll` 复制到插件输出，运行时由宿主提供；`pack.ps1` 发现输出含该 dll 即报错退出。测试工程需要 SDK 运行时程序集，使用 `ProjectReference` 且不设 `Private=false`，这不影响插件打包产物。

获取方式二选一（推荐方案 ①）：

1. **宿主 SDK 工程（推荐）**
   - 本地：把宿主仓库克隆到本仓库同级目录 `..\WuGesture`（如 `D:\Workspace\WuGesture`），确认 `..\WuGesture\src\WuGesture.Extensibility\WuGesture.Extensibility.csproj` 存在。
   - CI：`.github/workflows/ci.yml` 与 `release.yml` 在插件代码 checkout 与 `setup-dotnet` 之后、`dotnet build` 之前执行 `Check out WuGesture host (SDK)`，把宿主仓库 `illlustionary/WuGesture` 的固定 tag `v1.18.0` 检出到 `deps/WuGesture`（`fetch-depth: 1`）。CI 基线固定为宿主 `v1.18.0`（仅作为 SDK 构建基线，不代表宿主目标版本）。
2. **宿主 Release 发行包（备选）**
   - 宿主 `v1.18.0` Release 只附带 `WuGesture-v1.18.0-windows-x64.zip`（SDK 程序集随宿主发行 ZIP 提供，不再附 nupkg）。下载解压后取出 `WuGesture.Extensibility.dll`，以 `<Reference Include="WuGesture.Extensibility"><HintPath>...\WuGesture.Extensibility.dll</HintPath><Private>false</Private></Reference>` 仅作编译引用，仍不得复制到插件输出。

SDK/契约升级时，同步更新两个 workflow 中固定的宿主 `ref`，并核对插件 `extension.json` 的 `apiVersion` 与 `minHostVersion` 符合实际接入的最低宿主版本。

## 构建、测试与格式

本地构建前需保证并排宿主仓库存在（`..\WuGesture`，或已检出宿主到 `deps/WuGesture`）；CI 由 workflow 自动检出宿主 SDK（`deps/WuGesture`）。

```pwsh
dotnet build WuGesture.Extensions.slnx -warnaserror
dotnet test WuGesture.Extensions.slnx --no-build
dotnet format WuGesture.Extensions.slnx --verify-no-changes
```

发版前以上门禁必须全绿，不得跳过警告或测试。

## 打包

```pwsh
# 打包指定插件（参数为插件目录名，PascalCase）
pwsh -NoProfile -File scripts/pack.ps1 -Plugin TaskbarControl -Configuration Release

# 不带 -Plugin 时遍历 extensions/ 下全部插件
pwsh -NoProfile -File scripts/pack.ps1
```

脚本在 PowerShell 7 下运行并输出中文，行为：

1. 读取插件目录的 `extension.json`（`id`、`version`、`entryAssembly`）；
2. 以 `Release` 构建该插件工程（依赖宿主 SDK 工程可被 `WuGestureSdkProject` 解析）；
3. 校验构建输出目录**不包含** `WuGesture.Extensibility.dll`（SDK 由宿主在运行时提供，发现即报错退出并提示检查 `ProjectReference` 的 `<Private>false</Private>`）；
4. 将 `<entryAssembly>`、`extension.json`、`README.md` 放入以 `<id>` 命名的顶层文件夹后再压缩，输出 `artifacts/<id>-<version>.zip`；**zip 根目录只有一个 `<id>/` 文件夹**（如 `wugesture.taskbar-control/`），不包含 SDK dll。

例如：`artifacts/wugesture.taskbar-control-1.1.7.zip`（新结构，zip 根目录自带 `wugesture.taskbar-control/` 顶层文件夹）；已发布的 `artifacts/wugesture.taskbar-control-1.0.0.zip` 为旧结构例外（见下文「安装插件」）。

## 安装插件

**新结构（自 v1.0.1 起，含 1.1.0、1.1.1、1.1.2、1.1.3、1.1.4、1.1.7；1.1.5、1.1.6 为未发布的内部迭代，已并入 1.1.7；zip 自带 `<id>/` 顶层文件夹）**：

1. 获取对应版本的 `<id>-<version>.zip`（如来自 GitHub Release）。
2. 直接把 zip 解压到扩展根目录，**无需手动创建 `<id>` 子目录**：
   - 标准模式：`%AppData%\WuGesture\extensions\`
   - 便携模式：`<程序目录>\extensions\`
3. 解压后得到 `extensions\<id>\` 目录（**目录名必须等于扩展 ID**，即 `extension.json` 的 `id`），目录内直接包含 `extension.json`、插件 dll 与 `README.md`，不要再套一层子目录，也不要包含 `WuGesture.Extensibility.dll`。
4. 重启宿主，或在设置 →「扩展」页点击重载。

**已发布的 v1.0.0（旧结构例外）**：`wugesture.taskbar-control-1.0.0.zip` 根目录直接是 dll、`extension.json`、`README.md` 三个文件，需要手动解压到 `%AppData%\WuGesture\extensions\wugesture.taskbar-control\`（便携模式 `<程序目录>\extensions\wugesture.taskbar-control\`），详见 `extensions/TaskbarControl/README.md`。

> 扩展以完全信任方式在宿主进程内运行，仅安装可信来源的插件。

## 新增插件

复制 `templates/extension-template/` 到 `extensions/<PluginName>/`，按模板内的 `README.md` 替换占位 ID、目录名、程序集名与入口类型，并把新工程加入 `WuGesture.Extensions.slnx` 的 `/extensions/` 文件夹（并在测试工程追加对插件工程的 `ProjectReference`）。新插件的 csproj 沿用模板中的 `<ProjectReference Include="$(WuGestureSdkProject)"><Private>false</Private></ProjectReference>`，不要添加 SDK 的 `PackageReference`。

## 发布

### 发版流程（仿宿主）

发行说明取自 Git 附注标签的标签正文，不进入提交历史；草稿与留档保留在本地 `release-notes/`（`.gitignore` 忽略，不入库，不要 `git add -f`）。

1. 更新插件 `extension.json` 的 `version`（语义化版本，不带 `v` 前缀），按需确认可选 `keywords`（`string[]`，建议 2~3 个短标签）与其余清单字段，并确认本地门禁全绿。
2. 生成草稿（要求 `extension.json` 的 `version` 已更新且大于该插件上一个发行标签的版本）：

   ```pwsh
   pwsh -NoProfile -File scripts/draft-release-notes.ps1 -Plugin TaskbarControl -NextVersion 1.1.4
   ```

   生成中文草稿 `release-notes/taskbar-control-v1.1.4.md`（文件名即标签名）。草稿按 Conventional Commit 前缀粗略分组并附差异摘要，仅供改写。
3. 人工改写为面向用户的中文说明：只描述相对上一版本的变更，用用户能理解的语言，尽量精简（不重复全量功能、不堆内部实现细节/常量/测试明细）；删除脚本自动生成的提交流水、草稿 HTML 注释与「参考」区，不得残留草稿标记。
4. **必须把最终正文完整展示给用户审查，经用户明确确认后才能打标签推送；未经确认不得创建或推送发行标签、不得自行发行。**
5. 用户确认后（先确认本地门禁全绿）执行：

   ```pwsh
   pwsh -NoProfile -File scripts/tag-release.ps1 -Plugin TaskbarControl -Version 1.1.4
   ```

   脚本校验说明文件存在且非空、不含草稿标记、`extension.json` 版本与标签一致、本地与远端均无同名标签，并提示未推送的提交；用 `git tag -a --cleanup=verbatim -F <说明文件>` 创建附注标签并推送（`-SkipPush` 只创建本地标签，稍后手动推送）。草稿文件不会被修改或删除，继续保留在本地 `release-notes/`。

### 标签与 Release workflow

- 标签命名：`<短名>-v<semver>`，例如 `taskbar-control-v1.0.0`；短名到插件目录名的映射维护在 `.github/workflows/release.yml` 的 `$pluginMap`。
- 推送标签后，`release.yml`（步骤 shell 均为 `pwsh`）：
  1. 检出标签、安装 .NET `10.0.x`、检出宿主 SDK（`Check out WuGesture host (SDK)`，宿主 `v1.18.0` 到 `deps/WuGesture`）；
  2. 解析标签并校验 `extension.json` 版本与标签一致；
  3. 从附注标签正文提取发行说明生成 `artifacts/release/RELEASE_NOTES.md`（校验标签为附注标签、正文非空且无草稿标记）；
  4. 执行构建、测试、格式检查（`Check formatting`，`dotnet format --verify-no-changes`）；
  5. 调用 `scripts/pack.ps1` 打包（zip 自带 `<id>/` 顶层文件夹）；
  6. `Prepare previous catalog`：用 `gh api` 查 releases，跳过 draft/prerelease 与当前 tag，下载上一个已发布且含 `catalog.json` 的 Release 的该资产；
  7. `Generate plugin catalog`：运行 `scripts/generate-catalog.ps1` 生成 `artifacts/catalog.json`（本次插件条目三字段由 zip 计算，其他已发布插件沿用上一份 catalog 同 `id` 条目；仓库内存在但既非本次发版又无历史索引条目的扩展会使生成失败，不得静默漏项；首次发布时索引仅含当前插件）；
  8. 用 `gh release create/edit --notes-file RELEASE_NOTES.md` 创建或更新 GitHub Release（中文说明），上传 `artifacts/<id>-<version>.zip` 与 `artifacts/catalog.json`（`--clobber` 幂等）。
- `catalog.json` 是发版派生的**全局插件索引**（不入库、不手改）：宿主扩展页的插件商店取最新一个非 draft/prerelease 且含该资产的 Release 并列出其中全部插件；`extension.json` 可填 `keywords`（2~3 个短标签）供商店与扩展页检索/展示。详见 `docs/扩展开发指南.md` §10.6。
- 标签不触发 `ci.yml`，因此构建/测试/格式门禁在 `release.yml` 内单独执行；该流程同样先检出宿主 SDK；CI 基线固定为宿主 `v1.18.0`（仅作为 SDK 构建基线，不代表宿主目标版本）。
- 首个已发布版本 v1.0.0 的说明已补写为本地留档 `release-notes/taskbar-control-v1.0.0.md`（不入库；其 zip 为旧结构，根目录直接是文件）。
- 动作 ID 一经发布不得改名或复用；破坏性变更升 major。

## 相关文档

- `AGENTS.md`：仓库约束（目录与命名、许可、SDK 引用方式、行为与安全、构建与发布）。
- `docs/扩展开发指南.md`：面向开发者与 AI 代理的通用插件开发规范（契约、清单校验、动作规范、测试、打包与发布；发版流程详见 §10.4）。
- `docs/extensions/TaskbarControl.md`：TaskbarControl 专项文档（机制设计、文件职责、专项测试、Win10 手工验收与版本历史）。
- `THIRD-PARTY-NOTICES.md`：参考项目与致谢。
- `templates/extension-template/README.md`：新插件模板的使用步骤。
