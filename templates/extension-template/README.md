# WuGesture 扩展模板（WuGesture.Extensions.Hello）

最小可复制的 WuGesture 插件模板。模板本身**不参与** `WuGesture.Extensions.slnx` 构建，复制到 `extensions/` 下改名后再加入解决方案即可。

## 模板内容

| 文件 | 作用 |
| --- | --- |
| `extension.json` | 扩展清单（占位 ID `com.example.hello`，许可 `AGPL-3.0-only`） |
| `WuGesture.Extensions.Hello.csproj` | 插件工程，通过 `<ProjectReference Include="$(WuGestureSdkProject)">` 引用宿主 SDK 工程（`<Private>false</Private>`，不复制 SDK dll） |
| `HelloExtension.cs` | 入口类型 `WuGesture.Extensions.Hello.HelloExtension`，实现 `IWuGestureExtension` 与 `hello` 动作 |
| `README.md` | 本说明 |

## 使用步骤

1. **复制目录**：把本目录复制为 `extensions/<PluginName>/`，目录名用 PascalCase（如 `extensions/MyPlugin/`），不要保留 `extension-template`。
2. **替换占位 ID**：修改 `extension.json`：
   - `id` 改为你的反向域名式 ID（满足 `^[a-z0-9][a-z0-9.-]{1,63}$`，如 `github.<user>.<name>` 或 `com.<domain>.<name>`）；**不得占用 `wugesture.` 前缀**（官方插件专用）。
   - `name` 改为中文显示名，`author`、`description`、`homepage` 按需填写。
   - `version` 从 `1.0.0` 起按语义化版本维护；`minHostVersion` 填实际接入的最低宿主版本，不得虚标；`apiVersion` 保持 `1`（除非宿主契约升级）。
   - `license` 声明插件许可：仓库统一 `AGPL-3.0-only`；插件目录如自带 `LICENSE` 则须与之一致（仅接受 `AGPL-3.0-only` 或与 AGPL-3.0 兼容的宽松许可 MIT / BSD-2-Clause / Apache-2.0）。
   - `keywords`（可选）：字符串数组，填 2~3 个短标签（如 `["示例", "模板"]`）供宿主扩展页与插件商店展示/检索；宿主逐项 trim、丢弃空串、忽略大小写去重保留首次出现、最多保留 8 个；缺失或 `null` 视为未提供，非数组或任一元素非字符串会导致清单 `manifestInvalid`。
3. **重命名工程与程序集**：把 `WuGesture.Extensions.Hello.csproj` 重命名为 `WuGesture.Extensions.<PluginName>.csproj`，并把其中的 `AssemblyName` 与 `RootNamespace` 改为 `WuGesture.Extensions.<PluginName>`，同时更新 `extension.json` 的 `entryAssembly` 为 `WuGesture.Extensions.<PluginName>.dll`。
4. **重命名代码**：把 `HelloExtension.cs` 重命名为 `MyExtension.cs`，命名空间与类名改为你的入口类型，并同步修改 `extension.json` 的 `entryType`（格式：`命名空间.类名`，类须为公共、非抽象、带公共无参构造函数）。动作 `Id` 一经发布不得改名或复用。
5. **替换动作**：把 `hello` 示例动作替换为实际功能；示例动作只写一条 `Debug.WriteLine` 日志，不使用 `ShowToast`。动作入口内可 `try/catch` 做记录/清理，但**必须重新抛出异常**（`throw;`），由宿主 `ExtensionManager.TryExecute` 捕获并转为失败结果；业务失败用抛异常表达（可用 `InvalidOperationException`），不得吞异常；涉及系统状态修改时实现 `IDisposable`，在 `Dispose` 中恢复原状且 `Dispose` 不得抛异常。
6. **写插件 README**：替换本文件为插件文档，至少包含：功能、动作列表、建议手势绑定、系统影响、恢复方法、已知限制、`minHostVersion`。若插件有平台/系统前置条件（例如仅适用于 Windows 10、需先在系统设置开启某项功能，或某个更高系统版本无需安装、应直接使用系统自带能力），必须在插件 `README.md` 与 `extension.json` 的 `description` 中明确写出（参考 `extensions/TaskbarControl/` 的写法）；插件不会按 OS 版本自动隐藏或拒绝加载。
7. **加入解决方案**：在 `WuGesture.Extensions.slnx` 的 `/extensions/` 文件夹中添加你的 `.csproj`；并在 `tests/WuGesture.Extensions.Tests/WuGesture.Extensions.Tests.csproj` 追加对插件工程的 `<ProjectReference>`（测试工程已通过 `<ProjectReference Include="$(WuGestureSdkProject)" />` 引用 SDK，无需重复添加）。
8. **构建与打包**：

   模板工程通过 `$(WuGestureSdkProject)` 引用宿主 SDK 工程，该属性由根 `Directory.Build.props` 解析：

   - 存在 `deps/WuGesture/src/WuGesture.Extensibility/WuGesture.Extensibility.csproj` 时用它（CI 在 `setup-dotnet` 之后通过 `Check out WuGesture host (SDK)` 把宿主 `v1.18.0` 检出到 `deps/WuGesture`）；
   - 否则回退到并排宿主仓库 `..\WuGesture\src\WuGesture.Extensibility\WuGesture.Extensibility.csproj`（如 `D:\Workspace\WuGesture`）。

   本地构建前需保证并排宿主仓库存在；CI 会自动检出宿主 SDK，CI 基线固定为宿主 `v1.18.0`（仅作为 SDK 构建基线，不代表宿主目标版本）。

   ```pwsh
   dotnet build WuGesture.Extensions.slnx -warnaserror
   pwsh -NoProfile -File scripts/pack.ps1 -Plugin <PluginName>
   ```

   仓库脚本需在 PowerShell 7（`pwsh`）下运行（脚本带 `#Requires -Version 7.0`，输出中文），不要使用 Windows PowerShell 5.1。

   产物为 `artifacts/<id>-<version>.zip`，根目录只有一个 `<id>/` 顶层文件夹，内含插件 dll、`extension.json` 与 `README.md`（不含 SDK dll）。安装时直接把 zip 解压到 `%AppData%\WuGesture\extensions\`（便携模式 `<程序目录>\extensions\`）即可得到 `extensions\<id>\`，**无需手动创建子目录**；**安装目录名必须等于扩展 ID**。新结构自 v1.0.1 起生效；仅早期 v1.0.0 的旧结构 zip（根目录直接是文件）才需要手动解压到 `...\extensions\<id>\`。

   发版前须先写 `release-notes/<标签>.md`（用 `pwsh -NoProfile -File scripts/draft-release-notes.ps1 -Plugin <PluginName> -NextVersion <版本>` 生成草稿并改写），把最终正文完整交用户审核，经用户明确确认后再运行 `pwsh -NoProfile -File scripts/tag-release.ps1 -Plugin <PluginName> -Version <版本>` 打标签推送；不得自行发行。详见 `docs/扩展开发指南.md` §10.4。`catalog.json` 由发版 workflow 从各插件 `extension.json` 与 zip 自动派生并随 Release 上传（不入库），不要手写或提交入库，详见 `docs/扩展开发指南.md` §10.6。

## 注意

- SDK 不再是 NuGet 包：不要添加 `<PackageReference Include="WuGesture.Extensibility" ... />`（仓库没有 `nuget.config` / `.nuget-feed/`，也不再发布 nupkg）。沿用模板中的 `<ProjectReference Include="$(WuGestureSdkProject)"><Private>false</Private></ProjectReference>`，**保留 `<Private>false</Private>`**，否则 `WuGesture.Extensibility.dll` 会被复制进插件输出，打包脚本会拒绝。测试工程需要 SDK 运行时程序集，使用 `<ProjectReference Include="$(WuGestureSdkProject)" />`（不设 `Private=false`）。
- 不要复制 SDK 源码进本仓库，不要提交/打包 SDK dll；`Directory.Packages.props` 只管理测试包版本（`PackageReference` 不写 `Version`），无需也不应添加 SDK 包条目。
- 不要引用 `WuGesture.App` 或任何宿主内部程序集，不要复制宿主源码。
- 复用第三方代码前必须先更新根目录 `THIRD-PARTY-NOTICES.md` 并保留原版权声明；仅限与 AGPL-3.0-only 兼容的 MIT / BSD-2-Clause / Apache-2.0，EPL-2.0 代码一律不得引入。
- 新建 `.cs` 文件首行保留 `// SPDX-License-Identifier: AGPL-3.0-only`。
- 动作失败与异常均以抛异常交给宿主表达（`catch` 记录后 `throw;`），不要用返回值静默失败；`ExtensionActionContext.ShowToast` 在 v1 三条入口均为 `null`，不要依赖它做失败反馈或成功提示。
