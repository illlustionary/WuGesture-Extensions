# WuGesture.Extensions

WuGesture 的扩展 monorepo：**一个目录 = 一个插件**，每个插件独立工程、独立版本、独立发布。宿主仓库负责契约 SDK（`WuGesture.Extensibility`）、扩展加载器、扩展管理页与文档；本仓库只放插件实现，不修改宿主代码。

## 许可边界

| 对象 | 许可 | 说明 |
| --- | --- | --- |
| 本仓库代码与插件 | **MIT** | 根目录 `LICENSE`，Copyright (c) 2026 illlustionary；插件目录如自带 `LICENSE` 则以该文件为准（仅接受宽松许可），并在 `extension.json` 的 `license` 字段声明 |
| SDK `WuGesture.Extensibility` | **MIT** | 位于宿主仓库，单独以 NuGet 发布；本仓库只引用，不复制源码、不提交 dll |
| 宿主 WuGesture | **AGPL-3.0-only** | 不因本仓库或任何插件而改变 |

- 插件只依赖 SDK 契约，不引用 `WuGesture.App` 或任何宿主内部程序集，也不复制宿主内部源码。
- 复用的第三方代码只允许 MIT / BSD-2-Clause / Apache-2.0，并须在 `THIRD-PARTY-NOTICES.md` 登记；EPL-2.0（如 Buttery Taskbar 2）代码一律不得引入。
- 仓库约束（目录命名、行为安全、发版规则）见 `AGENTS.md`。

## 插件

| 插件 ID | 名称 | 当前版本 | 最低宿主版本 | 许可 | 目录 |
| --- | --- | --- | --- | --- | --- |
| `wugesture.taskbar-control` | 任务栏控制 | 1.0.0 | 1.18.0 | MIT | `extensions/TaskbarControl/` |

各插件的功能、动作列表、系统影响与限制见对应目录的 `README.md`。

## 目录结构

```text
WuGesture.Extensions/
├─ LICENSE                     # 仓库级 MIT 许可
├─ THIRD-PARTY-NOTICES.md      # 第三方致谢与借鉴登记
├─ README.md                   # 本文件：仓库说明与插件列表
├─ AGENTS.md                   # 仓库约束（贡献者 / 审查者 / AI 代理）
├─ Directory.Build.props       # 全仓库共用构建属性（不含 TargetFramework）
├─ Directory.Packages.props    # 集中包版本管理（SDK 与测试包）
├─ WuGesture.Extensions.slnx   # 解决方案（仅包含插件与测试工程）
├─ nuget.config                # nuget.org + 本地 SDK feed
├─ extensions/
│  └─ TaskbarControl/          # 首个官方插件：任务栏控制
├─ templates/
│  └─ extension-template/      # 最小可复制插件模板（不参与 slnx 构建）
├─ tests/
│  └─ WuGesture.Extensions.Tests/
├─ scripts/
│  └─ pack.ps1                 # 构建并打包单个/全部插件
├─ .github/workflows/
│  ├─ ci.yml                   # push / PR：构建、测试、格式检查
│  └─ release.yml              # 标签 *-v*：打包并发布 GitHub Release
├─ .nuget-feed/                # 本地 SDK NuGet 源（不入库，见下文）
└─ artifacts/                  # 打包输出（不入库）
```

## 环境要求

- .NET SDK 10.0.x（Windows）
- PowerShell（Windows PowerShell 5.1 或 PowerShell 7 均可运行打包脚本）

每个工程自行声明 `TargetFramework` 为 `net10.0-windows`（测试工程同样如此）。`Directory.Build.props` 只提供公共属性：`Nullable=enable`、`ImplicitUsings=enable`、`TreatWarningsAsErrors=true`、`AnalysisLevel=latest-recommended`、`EnableNETAnalyzers=true`、`Deterministic=true`，以及仅在 `CI=true` 时开启的 `ContinuousIntegrationBuild`。`Directory.Packages.props` 启用中央包版本管理（`ManagePackageVersionsCentrally=true`），工程里的 `PackageReference` 不写 `Version`。

## 本地 SDK feed

扩展契约 SDK 只从宿主仓库产出，本仓库不复制其源码，也不提交 `.nuget-feed/` 目录（已写入 `.gitignore`）。

在宿主仓库根目录执行：

```powershell
dotnet pack src/WuGesture.Extensibility -c Release -o D:\Workspace\WuGesture-Extensions\.nuget-feed
```

`nuget.config` 已把仓库根目录下的 `.nuget-feed` 注册为本地包源（相对 `nuget.config` 所在目录）。宿主正式把 `WuGesture.Extensibility` 发布到 NuGet 后，可删除该本地源与 `.nuget-feed/` 目录。

当前固定的 SDK 版本为 `1.0.0`（见 `Directory.Packages.props`）。升级 SDK 时同步修改该版本号，并确认插件 `extension.json` 中的 `minHostVersion` 与 `apiVersion` 符合实际接入的最低宿主版本。

## 构建、测试与格式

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
2. 以 `Release` 构建该插件工程；
3. 校验构建输出目录**不包含** `WuGesture.Extensibility.dll`（SDK 由宿主在运行时提供，发现即报错退出）；
4. 将 `<entryAssembly>`、`extension.json`、`README.md` 直接压缩到 zip 根目录（不套目录），输出 `artifacts/<id>-<version>.zip`。

例如：`artifacts/wugesture.taskbar-control-1.0.0.zip`。

## 安装插件

1. 获取对应版本的 `<id>-<version>.zip`（如来自 GitHub Release）并解压。
2. 把解压出的文件放到扩展目录下的 `<id>` 子目录，**安装目录名必须等于扩展 ID**（即 `extension.json` 的 `id`）：
   - 标准模式：`%AppData%\WuGesture\extensions\wugesture.taskbar-control\`
   - 便携模式：`<程序目录>\extensions\wugesture.taskbar-control\`
3. 目录内应直接包含 `extension.json`、插件 dll 与 `README.md`，不要再套一层子目录。
4. 重启宿主，或在设置 →「扩展」页点击重载。

> 扩展以完全信任方式在宿主进程内运行，仅安装可信来源的插件。

## 新增插件

复制 `templates/extension-template/` 到 `extensions/<PluginName>/`，按模板内的 `README.md` 替换占位 ID、目录名、程序集名与入口类型，并把新工程加入 `WuGesture.Extensions.slnx` 的 `/extensions/` 文件夹。

## 发布

- 标签命名：`<短名>-v<semver>`，例如 `taskbar-control-v1.0.0`；短名到插件目录名的映射维护在 `.github/workflows/release.yml`。
- 推送标签后，`release.yml` 解析标签并校验 `extension.json` 版本与标签一致，执行构建与测试，调用 `scripts/pack.ps1` 打包，再创建 GitHub Release 上传 `artifacts/<id>-<version>.zip`。
- 动作 ID 一经发布不得改名或复用；破坏性变更升 major。

## 相关文档

- `AGENTS.md`：仓库约束（目录与命名、许可、行为与安全、构建与发布）。
- `docs/扩展开发指南.md`：面向开发者与 AI 代理的插件开发设计指南（契约、清单校验、动作规范、测试、打包与发布）。
- `THIRD-PARTY-NOTICES.md`：参考项目与致谢。
- `templates/extension-template/README.md`：新插件模板的使用步骤。
