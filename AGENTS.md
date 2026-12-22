# AGENTS.md — WuGesture.Extensions 插件仓库约束

> 本文件放在 `WuGesture.Extensions` 仓库根目录。它约束三类读者：贡献者、代码审查者、以及在本仓库工作的 AI 代理。  
> 宿主仓库 `WuGesture`（AGPL-3.0-only）是唯一的扩展契约来源；本仓库只放插件实现。

## 1. 仓库定位

- 本仓库是 WuGesture 的扩展 monorepo：**一个目录 = 一个插件**，从设计上支持多个插件并存，各自构建、各自发版。
- 宿主仓库负责：契约 SDK（`WuGesture.Extensibility`）、扩展加载器、扩展管理页、文档。
- 本仓库不修改宿主代码；需要新的契约能力时，先向宿主仓库提 Issue/PR，再升级 SDK 版本。
- 首个插件：`extensions/TaskbarControl/`，插件 ID `wugesture.taskbar-control`，负责「完全隐藏任务栏 / 显示任务栏 / 切换」。

## 2. 许可与版权（硬约束）

| 对象                            | 许可                | 说明                                                     |
| ----------------------------- | ----------------- | ------------------------------------------------------ |
| 本仓库代码                         | **MIT**           | 根目录 `LICENSE`，Copyright (C) 2026 illlustionary；各插件默认沿用 |
| SDK `WuGesture.Extensibility` | **MIT**           | 位于宿主仓库，单独以 NuGet 发布；本仓库只引用，不复制源码                       |
| 宿主 WuGesture                  | **AGPL-3.0-only** | 不因本仓库或任何插件而改变                                          |

规则：

1. **SPDX**：每个新建 `.cs` 文件首行可标注 `// SPDX-License-Identifier: MIT`。
2. **允许复用的宽松许可代码**：MIT、BSD-2-Clause、Apache-2.0。复用（包括改写）时：
   - 保留原版权声明、许可全文与免责声明；
   - 在 `THIRD-PARTY-NOTICES.md` 登记：来源 URL、原许可、被复用的文件/函数；
   - 在被复用的文件头注明来源与许可。
3. **禁止复制 EPL-2.0 代码**（例如 Buttery Taskbar 2）：EPL-2.0 属弱 copyleft，与 GPL 系许可不兼容，不能混进 MIT 仓库。只允许借鉴其**行为与思路**，按 Win32 API 独立实现，不照抄代码结构、注释与命名。
4. **禁止引用宿主内部**：插件不得引用 `WuGesture.App` 或任何宿主内部程序集，也不得复制宿主内部源码；只依赖 SDK 契约。否则插件可能被认定为衍生作品，MIT 边界失效。
5. **插件目录自带许可**：若某插件在自身目录放 `LICENSE`，以该文件为准；仅接受宽松许可（MIT / BSD-2 / Apache-2.0），并在 `extension.json` 的 `license` 字段声明。
6. 不得移除或篡改任何第三方版权声明；不得把他人代码宣称为自有原创。

> 以上为工程层面的许可安排，不构成法律意见；重大合规判断请咨询专业人士。

## 3. 目录与命名

```text
WuGesture.Extensions/
├─ LICENSE                     # MIT（仓库级）
├─ THIRD-PARTY-NOTICES.md      # 复用代码登记（见第 9 节模板）
├─ README.md                   # 仓库说明与插件列表
├─ Directory.Build.props       # net10.0-windows、Nullable、TreatWarningsAsErrors
├─ Directory.Packages.props    # 集中管理 SDK 包版本
├─ WuGesture.Extensions.slnx
├─ extensions/
│  └─ TaskbarControl/
│     ├─ extension.json
│     ├─ WuGesture.Extensions.TaskbarControl.csproj
│     ├─ TaskbarExtension.cs
│     └─ README.md
├─ shared/                     # 跨插件共享源码（如有）
├─ templates/extension-template/
├─ scripts/pack.ps1
└─ .github/workflows/ci.yml、release.yml
```

- **插件 ID**：官方插件占 `wugesture.*` 前缀；第三方插件必须使用自有命名空间（如 `github.<user>.<name>`、`com.<domain>.<name>`），不得占用 `wugesture.`。
- **目录名**：PascalCase，与插件短名一致（如 `TaskbarControl`，短名 `taskbar-control`，用于标签与资产名）。
- **独立工程**：每个插件一个 `.csproj`，目标框架 `net10.0-windows`，不引用其他插件；共享代码放 `shared/`，以源码链接方式引入，不单独发布。
- **动作 ID 稳定性**：插件内动作 ID（如 `hide` / `show` / `toggle`）一经发布不得改名或复用；新增动作只能追加。
- **版本**：每个插件独立语义化版本；破坏性变更升 major；`minHostVersion` 填实际接入的最低宿主版本，不得虚标。

`extension.json` 必填字段：`schemaVersion`、`id`、`name`、`version`、`entryAssembly`、`entryType`、`apiVersion`、`minHostVersion`、`license`；建议填写 `author`、`description`、`homepage`。

## 4. SDK 共享方式（单一来源）

- SDK 源码只在宿主仓库 `src/WuGesture.Extensibility/` 维护；宿主发布时产出 NuGet 包 `WuGesture.Extensibility`。
- 本仓库通过 `Directory.Packages.props` 固定 SDK 版本，插件用 `<PackageReference Include="WuGesture.Extensibility" Version="..." />` 引用，**不拷贝 SDK 源码、不提交 SDK dll**。
- 插件输出目录不得包含 SDK 程序集，运行时由宿主提供。
- 若早期尚未发布 NuGet，可在 `nuget.config` 指向本地/CI 产出的 nupkg 目录；仍不允许把 SDK 源码复制进本仓库。

## 5. 行为与安全

- 本仓库插件在宿主进程内以**完全信任**方式运行；不得执行远程下载的代码，不得联网上报数据，不得静默修改注册表/系统设置。
- **系统状态修改必须可逆**：实现 `IDisposable`，在宿主退出、插件被禁用或重载时恢复原状（例如重新显示任务栏、还原工作区）。
- 不要求管理员权限，除非功能必需，并在 `extension.json` / README 中声明。
- 动作入口内可用 `try/catch` 做清理与记录，但**必须重新抛出异常**（`throw;`），由宿主 `ExtensionManager.TryExecute` 捕获、记录日志（`extension-execute-failed`）并转为失败结果（`success=false`，错误信息取 `GetBaseException().Message`）；业务失败（例如找不到目标窗口）同样以抛异常表达（可用 `InvalidOperationException`），不得用返回值静默失败；`Dispose()` 仍不得抛异常，恢复逻辑内部自行 `try/catch` 后仅 `Debug.WriteLine`；长耗时操作不得阻塞宿主 UI 线程。
- 动作可能由手势、边缘操作或宿主扩展页手动执行（`invoke-extension-action`）；手动执行时 `ExtensionActionContext.TargetWindow` 为 `IntPtr.Zero`，`CursorX/CursorY` 为当前光标坐标；动作必须容忍无目标窗口、可重复调用且幂等，不得依赖手势上下文；系统状态恢复仍由 `Dispose` 负责。`ShowToast` 在 v1 三条入口（手势、边缘操作、扩展页手动执行）均由宿主传 `null`，字段保留给后续版本；动作不应依赖它做失败反馈或成功提示。
- 不得对其他进程做侵入式操作（注入 DLL、安装全局钩子、驱动）；只使用 Win32 API 的窗口/工作区级操作。

## 6. 构建、测试与发布

- 构建：`dotnet build WuGesture.Extensions.slnx -warnaserror`；测试：`dotnet test`；格式：`dotnet format --verify-no-changes`。
- CI 按插件路径过滤；标签命名 `<短名>-v<semver>`（如 `taskbar-control-v1.0.0`）；Release 资产 `<id>-<version>.zip`，内容为插件 dll + `extension.json` + README。
- 发版前本地门禁全绿；不得跳过警告或测试。

## 7. 文档

- 每个插件一份 `README.md`：功能、动作列表、建议手势绑定、系统影响、恢复方法、已知限制、`minHostVersion`。
- 根 `README.md` 维护插件表：ID、名称、当前版本、`minHostVersion`、许可。
- 用户可见文案使用中文；代码注释与提交信息遵循宿主仓库风格。

## 8. 代理协作规则

1. 未经用户明确同意，不得修改文件、不得 `git commit` / `git push`。
2. 改动后先构建与测试，再汇报结果；汇报中写明修改的文件与验证结论。
3. 不擅自新增第三方依赖；需要时先说明理由并征得同意。
4. 不修改宿主仓库（`D:\Workspace\WuGesture`），除非用户另行授权。
5. 复用第三方代码前必须先更新 `THIRD-PARTY-NOTICES.md`。
6. 完成某项需要宿主侧配合、确认或契约变更的事项后，须及时追加写入跨仓库协作文档 `D:\Workspace\WuGesture-Shared\扩展系统协作.md`（只追加结论，不改写他人记录、不在共享目录放代码/脚本/dll；功能收尾时再落回宿主设计文档与本仓库文档）。

## 9. 参考项目与致谢

| 项目                                                                                    | 许可           | 借鉴范围                        | 是否可复制代码                 |
| ------------------------------------------------------------------------------------- | ------------ | --------------------------- | ----------------------- |
| [task-homie](https://github.com/ihameed/task-homie)（Imran Hameed，C++）                 | BSD-2-Clause | 完全隐藏自动隐藏任务栏及其残留像素、禁用贴边唤出的思路 | 可，但须保留 BSD 版权声明与免责声明并登记 |
| [Buttery Taskbar](https://github.com/CrypticButter/ButteryTaskbar)（Luis Thiam-Nye，C#） | MIT          | 任务栏随开始菜单显示/隐藏、Win 键唤出的交互思路  | 可，但须保留 MIT 声明并登记        |
| [Buttery Taskbar 2](https://github.com/LuisThiamNye/ButteryTaskbar2)（Jai）             | EPL-2.0      | 仅借鉴行为与产品思路                  | **否**                   |

### `THIRD-PARTY-NOTICES.md` 模板

```markdown
# Third-Party Notices

## <项目名> — <许可>
- 来源：<仓库 URL>
- 版权：Copyright (c) <年份> <作者>
- 复用范围：<文件/函数/仅思路>
- 许可全文：见 <链接或随附 LICENSE 文件>
```

### 附：MIT LICENSE 文本（用于仓库根 `LICENSE`）

```text
MIT License

Copyright (c) 2026 illlustionary

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
