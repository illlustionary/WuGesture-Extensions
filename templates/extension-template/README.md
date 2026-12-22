# WuGesture 扩展模板（WuGesture.Extensions.Hello）

最小可复制的 WuGesture 插件模板。模板本身**不参与** `WuGesture.Extensions.slnx` 构建，复制到 `extensions/` 下改名后再加入解决方案即可。

## 模板内容

| 文件 | 作用 |
| --- | --- |
| `extension.json` | 扩展清单（占位 ID `com.example.hello`） |
| `WuGesture.Extensions.Hello.csproj` | 插件工程，引用 `WuGesture.Extensibility` 且不复制 SDK dll |
| `HelloExtension.cs` | 入口类型 `WuGesture.Extensions.Hello.HelloExtension`，实现 `IWuGestureExtension` 与 `hello` 动作 |
| `README.md` | 本说明 |

## 使用步骤

1. **复制目录**：把本目录复制为 `extensions/<PluginName>/`，目录名用 PascalCase（如 `extensions/MyPlugin/`），不要保留 `extension-template`。
2. **替换占位 ID**：修改 `extension.json`：
   - `id` 改为你的反向域名式 ID（满足 `^[a-z0-9][a-z0-9.-]{1,63}$`，如 `github.<user>.<name>` 或 `com.<domain>.<name>`）；**不得占用 `wugesture.` 前缀**（官方插件专用）。
   - `name` 改为中文显示名，`author`、`description`、`homepage` 按需填写。
   - `version` 从 `1.0.0` 起按语义化版本维护；`minHostVersion` 填实际接入的最低宿主版本，不得虚标；`apiVersion` 保持 `1`（除非宿主契约升级）。
   - `license` 声明插件许可（仅接受 MIT / BSD-2-Clause / Apache-2.0）。
3. **重命名工程与程序集**：把 `WuGesture.Extensions.Hello.csproj` 重命名为 `WuGesture.Extensions.<PluginName>.csproj`，并把其中的 `AssemblyName` 与 `RootNamespace` 改为 `WuGesture.Extensions.<PluginName>`，同时更新 `extension.json` 的 `entryAssembly` 为 `WuGesture.Extensions.<PluginName>.dll`。
4. **重命名代码**：把 `HelloExtension.cs` 重命名为 `MyExtension.cs`，命名空间与类名改为你的入口类型，并同步修改 `extension.json` 的 `entryType`（格式：`命名空间.类名`，类须为公共、非抽象、带公共无参构造函数）。动作 `Id` 一经发布不得改名或复用。
5. **替换动作**：把 `hello` 示例动作替换为实际功能；示例动作只写一条 `Debug.WriteLine` 日志，不使用 `ShowToast`。动作入口内可 `try/catch` 做记录/清理，但**必须重新抛出异常**（`throw;`），由宿主 `ExtensionManager.TryExecute` 捕获并转为失败结果；业务失败用抛异常表达（可用 `InvalidOperationException`），不得吞异常；涉及系统状态修改时实现 `IDisposable`，在 `Dispose` 中恢复原状且 `Dispose` 不得抛异常。
6. **写插件 README**：替换本文件为插件文档，至少包含：功能、动作列表、建议手势绑定、系统影响、恢复方法、已知限制、`minHostVersion`。
7. **加入解决方案**：在 `WuGesture.Extensions.slnx` 的 `/extensions/` 文件夹中添加你的 `.csproj`。
8. **构建与打包**：

   ```powershell
   dotnet build WuGesture.Extensions.slnx -warnaserror
   ./scripts/pack.ps1 -Plugin <PluginName>
   ```

   产物为 `artifacts/<id>-<version>.zip`。安装时解压到 `%AppData%\WuGesture\extensions\<id>\`（便携模式 `<程序目录>\extensions\<id>\`），**安装目录名必须等于扩展 ID**。

## 注意

- `PackageReference` 不写 `Version`（由根目录 `Directory.Packages.props` 集中管理）；保留 `ExcludeAssets="runtime"`，否则 SDK dll 会被复制进插件输出，打包脚本会拒绝。
- 不要引用 `WuGesture.App` 或任何宿主内部程序集，不要复制宿主源码。
- 复用第三方代码前必须先更新根目录 `THIRD-PARTY-NOTICES.md` 并保留原版权声明；EPL-2.0 代码一律不得引入。
- 新建 `.cs` 文件首行保留 `// SPDX-License-Identifier: MIT`。
- 动作失败与异常均以抛异常交给宿主表达（`catch` 记录后 `throw;`），不要用返回值静默失败；`ExtensionActionContext.ShowToast` 在 v1 三条入口均为 `null`，不要依赖它做失败反馈或成功提示。
