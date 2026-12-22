# WuGesture.Extensions 项目记忆

## 协作规则（用户明确要求）
- 完成任何需要宿主侧配合、确认或契约变更的事项后，必须立即追加写入跨仓库协作文档 `D:\Workspace\WuGesture-Shared\扩展系统协作.md`；只追加结论，不改宿主仓库，也不在共享目录放代码/脚本/dll（见 `AGENTS.md` §8.6）。
- 修改文件、git commit / push 须先经用户同意；主代理只做计划与分配，优先委派子代理执行。

## 工程约定
- monorepo：一插件一目录一 csproj；命名空间 `WuGesture.Extensions.*`；SDK 只以 NuGet 包 `WuGesture.Extensibility` 引用（`ExcludeAssets="runtime" PrivateAssets="all"`，不拷贝源码、不提交 dll）。
- 本地 SDK feed：`.nuget-feed/`（不入库），宿主 `dotnet pack src/WuGesture.Extensibility -c Release -o <插件仓库>/.nuget-feed`；CI 的 SDK 正式 feed 仍待宿主发布。
- 门禁：`dotnet build WuGesture.Extensions.slnx -warnaserror`、`dotnet test WuGesture.Extensions.slnx --no-build`、`dotnet format WuGesture.Extensions.slnx --verify-no-changes`、`scripts/pack.ps1 -Plugin <目录名>`。
- 首个插件：`extensions/TaskbarControl`（id `wugesture.taskbar-control`，v1.0.0，minHostVersion 1.18.0，apiVersion 1，动作 hide/show/toggle）；安装目录名必须等于扩展 id。
- 插件开发设计文档：`docs/扩展开发指南.md`（契约演进时同步更新）。
