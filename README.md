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
| `wugesture.taskbar-control` | 任务栏控制 | 1.0.0 | 1.18.0 | AGPL-3.0-only | `extensions/TaskbarControl/` |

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
├─ scripts/
│  └─ pack.ps1                 # 构建并打包单个/全部插件
├─ .github/workflows/
│  ├─ ci.yml                   # push / PR：检出宿主 SDK、构建、测试、格式检查
│  └─ release.yml              # 标签 *-v*：检出宿主 SDK、打包并发布 GitHub Release
├─ deps/WuGesture/             # CI 检出的宿主仓库（SDK 工程来源；仅 workflow 创建，不入库）
└─ artifacts/                  # 打包输出（不入库）
```

## 环境要求

- .NET SDK 10.0.x（Windows）
- PowerShell（Windows PowerShell 5.1 或 PowerShell 7 均可运行打包脚本）
- 本地构建需要宿主仓库 `WuGesture` 与并排存在（如 `D:\Workspace\WuGesture`），用于解析 SDK 工程（见下文「SDK 引用与获取」）

每个工程自行声明 `TargetFramework` 为 `net10.0-windows`（测试工程同样如此）。`Directory.Build.props` 只提供公共属性：`Nullable=enable`、`ImplicitUsings=enable`、`TreatWarningsAsErrors=true`、`AnalysisLevel=latest-recommended`、`EnableNETAnalyzers=true`、`Deterministic=true`、`EnableSourceLink=false`（仓库使用 SHA-256 对象格式，SDK 自带 SourceLink 仅接受 40 位 SHA-1 提交哈希）、`PackageLicenseExpression=AGPL-3.0-only`，以及仅在 `CI=true` 时开启的 `ContinuousIntegrationBuild`；并通过 `WuGestureSdkProject` 条件属性解析宿主 SDK 工程路径。`Directory.Packages.props` 启用中央包版本管理（`ManagePackageVersionsCentrally=true`），仅固定 4 个测试包版本（`Microsoft.NET.Test.Sdk` 18.13.0、`xunit` 2.9.3、`xunit.runner.visualstudio` 4.0.2、`coverlet.collector` 10.1.1），工程里的 `PackageReference` 不写 `Version`；SDK 不再是 NuGet 包。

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
   - CI：`.github/workflows/ci.yml` 与 `release.yml` 在插件代码 checkout 与 `setup-dotnet` 之后、`dotnet build` 之前执行 `Check out WuGesture host (SDK)`，把宿主仓库 `illlustionary/WuGesture` 的固定 tag `v1.18.0` 检出到 `deps/WuGesture`（`fetch-depth: 1`）。**该 tag 需宿主 `v1.18.0` 正式发行后才可用。**
2. **宿主 Release 发行包（备选）**
   - 宿主 `v1.18.0` Release 只附带 `WuGesture-v1.18.0-windows-x64.zip`（SDK 程序集随宿主发行 ZIP 提供，不再附 nupkg）。下载解压后取出 `WuGesture.Extensibility.dll`，以 `<Reference Include="WuGesture.Extensibility"><HintPath>...\WuGesture.Extensibility.dll</HintPath><Private>false</Private></Reference>` 仅作编译引用，仍不得复制到插件输出。

SDK/契约升级时，同步更新两个 workflow 中固定的宿主 `ref`，并核对插件 `extension.json` 的 `apiVersion` 与 `minHostVersion` 符合实际接入的最低宿主版本。

## 构建、测试与格式

本地构建前需保证并排宿主仓库存在（`..\WuGesture`，或已检出宿主到 `deps/WuGesture`）；CI 由 workflow 自动检出宿主 SDK（`deps/WuGesture`）。

```powershell
dotnet build WuGesture.Extensions.slnx -warnaserror
dotnet test WuGesture.Extensions.slnx --no-build
dotnet format WuGesture.Extensions.slnx --verify-no-changes
```

发版前以上门禁必须全绿，不得跳过警告或测试。

## 打包

```powershell
# 打包指定插件（参数为插件目录名，PascalCase）
./scripts/pack.ps1 -Plugin TaskbarControl -Configuration Release

# 不带 -Plugin 时遍历 extensions/ 下全部插件
./scripts/pack.ps1
```

脚本行为：

1. 读取插件目录的 `extension.json`（`id`、`version`、`entryAssembly`）；
2. 以 `Release` 构建该插件工程（依赖宿主 SDK 工程可被 `WuGestureSdkProject` 解析）；
3. 校验构建输出目录**不包含** `WuGesture.Extensibility.dll`（SDK 由宿主在运行时提供，发现即报错退出并提示检查 `ProjectReference` 的 `<Private>false</Private>`）；
4. 将 `<entryAssembly>`、`extension.json`、`README.md` 直接压缩到 zip 根目录（不套目录），输出 `artifacts/<id>-<version>.zip`。

例如：`artifacts/wugesture.taskbar-control-1.0.0.zip`。

## 安装插件

1. 获取对应版本的 `<id>-<version>.zip`（如来自 GitHub Release）并解压。
2. 把解压出的文件放到扩展目录下的 `<id>` 子目录，**安装目录名必须等于扩展 ID**（即 `extension.json` 的 `id`）：
   - 标准模式：`%AppData%\WuGesture\extensions\wugesture.taskbar-control\`
   - 便携模式：`<程序目录>\extensions\wugesture.taskbar-control\`
3. 目录内应直接包含 `extension.json`、插件 dll 与 `README.md`，不要再套一层子目录，也不要包含 `WuGesture.Extensibility.dll`。
4. 重启宿主，或在设置 →「扩展」页点击重载。

> 扩展以完全信任方式在宿主进程内运行，仅安装可信来源的插件。

## 新增插件

复制 `templates/extension-template/` 到 `extensions/<PluginName>/`，按模板内的 `README.md` 替换占位 ID、目录名、程序集名与入口类型，并把新工程加入 `WuGesture.Extensions.slnx` 的 `/extensions/` 文件夹（并在测试工程追加对插件工程的 `ProjectReference`）。新插件的 csproj 沿用模板中的 `<ProjectReference Include="$(WuGestureSdkProject)"><Private>false</Private></ProjectReference>`，不要添加 SDK 的 `PackageReference`。

## 发布

- 标签命名：`<短名>-v<semver>`，例如 `taskbar-control-v1.0.0`；短名到插件目录名的映射维护在 `.github/workflows/release.yml`。
- 推送标签后，`release.yml` 先检出宿主 SDK（`Check out WuGesture host (SDK)`，宿主 `v1.18.0` 到 `deps/WuGesture`），解析标签并校验 `extension.json` 版本与标签一致，执行构建与测试，调用 `scripts/pack.ps1` 打包，再创建 GitHub Release 上传 `artifacts/<id>-<version>.zip`。
- 标签不触发 `ci.yml`，因此构建/测试门禁在 `release.yml` 内单独执行；该流程同样需宿主 `v1.18.0` 正式发行后才可用。
- 动作 ID 一经发布不得改名或复用；破坏性变更升 major。

## 相关文档

- `AGENTS.md`：仓库约束（目录与命名、许可、SDK 引用方式、行为与安全、构建与发布）。
- `docs/扩展开发指南.md`：面向开发者与 AI 代理的插件开发设计指南（契约、清单校验、动作规范、测试、打包与发布）。
- `THIRD-PARTY-NOTICES.md`：参考项目与致谢。
- `templates/extension-template/README.md`：新插件模板的使用步骤。
