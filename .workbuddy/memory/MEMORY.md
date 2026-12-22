# WuGesture.Extensions 项目记忆

## 协作规则（用户明确要求）
- 完成任何需要宿主侧配合、确认或契约变更的事项后，必须立即追加写入跨仓库协作文档 `D:\Workspace\WuGesture-Shared\扩展系统协作.md`；只追加结论，不改宿主仓库，也不在共享目录放代码/脚本/dll（见 `AGENTS.md` §8.6）。
- 修改文件、git commit / push 须先经用户同意；主代理只做计划与分配，优先委派子代理执行。

## 工程约定
- 许可统一 **AGPL-3.0-only**（宿主、SDK、插件仓库一致）；根 `LICENSE` 为 AGPL-3.0 全文，`.cs` 首行 SPDX 为 `AGPL-3.0-only`，`extension.json` 的 `license` 为 `AGPL-3.0-only`。
- monorepo：一插件一目录一 csproj；命名空间 `WuGesture.Extensions.*`；不再使用 NuGet 引用 SDK（无 `nuget.config` / `.nuget-feed/`），改为 `Directory.Build.props` 的 `WuGestureSdkProject` 条件解析（`deps\WuGesture` 优先，否则并排 `..\WuGesture`），插件/模板用 `<ProjectReference Include="$(WuGestureSdkProject)"><Private>false</Private></ProjectReference>`，测试工程普通 `ProjectReference`；插件输出不得含 SDK dll。
- 本地构建需并排宿主仓库 `D:\Workspace\WuGesture`；CI 在 `setup-dotnet` 后 checkout 宿主 `illlustionary/WuGesture` 的 `v1.18.0` 到 `deps/WuGesture`（`deps/` 已忽略）；宿主发行 `v1.18.0` tag 后 CI 才可跑通。
- 门禁：`dotnet build WuGesture.Extensions.slnx -warnaserror`、`dotnet test WuGesture.Extensions.slnx --no-build`、`dotnet format WuGesture.Extensions.slnx --verify-no-changes`、`scripts/pack.ps1 -Plugin <目录名>`。
- 首个插件：`extensions/TaskbarControl`（id `wugesture.taskbar-control`，v1.0.0，minHostVersion 1.18.0，apiVersion 1，动作 hide/show/toggle）；安装目录名必须等于扩展 id。
- 插件开发设计文档：`docs/扩展开发指南.md`（契约演进时同步更新）。
- 修改影响扩展系统的代码或文档后必须同步更新共享协作文档（`AGENTS.md` §8.6 长期维护约定）。
