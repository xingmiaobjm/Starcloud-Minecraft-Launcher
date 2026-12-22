# 参与 SCML 开发

代码怎么写、怎么验证见 [`AGENTS.md`](AGENTS.md)（动效/性能/验证的硬约束）；本文件管分支、提交与 PR 流程。

## 环境

- .NET SDK 10.0.100+（见 `global.json`，允许 `latestFeature` 前滚）
- Windows 10/11 为当前主要开发平台；macOS / Linux 构建见 CI
- 克隆后无需同级 Stellaria 源码：`NuGet.Config` 已把 `packages/` 作为本地源

```powershell
dotnet build Starcloud.slnx -c Debug
dotnet test Starcloud.slnx -c Debug
dotnet run --project src/Starcloud.App
```

## 分支与合并

长驻分支：

- `main`：稳定发布分支，tag 只打在这里；只接受 `beta → main` 的发布 PR，以及 `hotfix/* → main` 的紧急修复 PR
- `beta`：候选发布/稳定化分支，只接受 `alpha → beta` 的晋升 PR 与必要修复；发布冻结期内不再合入新功能
- `alpha`：日常集成分支，所有功能先合入这里；普通 PR 默认目标分支

个人/开发分支：

- `dev/<name>`：个人集成分支（如 `dev/xingmiao`），从 `alpha` 切出，用于个人日常整合；同步 `alpha` 时用 merge
- 短分支：`feat/<topic>`、`fix/<topic>`、`refactor/<topic>`、`docs/<topic>`、`chore/<topic>`，从最新 `alpha` 或对应 `dev/<name>` 切出

合并方向与方式：

| 方向 | 方式 | 说明 |
|---|---|---|
| `dev/<name>` / 短分支 → `alpha` | **Squash** | 日常功能合入；PR 标题即最终提交标题；合并后删除短分支 |
| `alpha` → `beta` | **Merge commit** | 阶段晋升/候选发布；必须 CI 全绿，不 squash、不 rebase |
| `beta` → `main` | **Merge commit** | 发布 PR（`chore(release): vX.Y.Z`）；必须更新 CHANGELOG、CI 全绿 |
| `hotfix/<topic>` → `main` | **Squash** | 仅紧急修复；合并后必须把 `main` 反向合回 `beta` 和 `alpha` |
| `main` → `beta` → `alpha` | **Merge commit** | 发布或热修后的反向同步，保持祖先关系，避免下次晋升冲突 |

- 不直接向 `main` / `beta` / `alpha` 推送；禁止对长驻分支 force push；不 rebase 已推送的共享分支
- 个人分支仅本人使用时允许 rebase/force push；合并后删除短分支，`dev/<name>` 保留
- 发布链路：`alpha → beta → main`，在 `main` 打 tag；发布后再把 `main` 合回 `beta`、`beta` 合回 `alpha`

完整规则、保护建议与待确认项见 [`docs/GOVERNANCE.md`](docs/GOVERNANCE.md)。

## 提交信息

采用 [Conventional Commits](https://www.conventionalcommits.org/)：

```
<type>(<scope>): <subject>
```

| type | 用途 |
|---|---|
| `feat` | 新功能 |
| `fix` | 缺陷修复 |
| `docs` | 文档 |
| `style` | 格式调整（不改行为） |
| `refactor` | 重构（不改行为） |
| `perf` | 性能优化 |
| `test` | 测试 |
| `build` | 构建系统 / 依赖 |
| `ci` | CI 配置 |
| `chore` | 杂项 |
| `revert` | 回滚 |

示例：

```
feat(kernel): 新增依赖循环检测
fix(app): 修复版本列表空引用
docs: 补充插件签名与权限说明
```

- 第一行写“做了什么”，正文写“为什么”；一个提交只做一件事
- 不在提交信息里粘贴密钥、token、个人路径
- 不直接向 `main` / `beta` / `alpha` 推送

启用本地模板与钩子：

```powershell
git config --local commit.template .gitmessage
git config --local core.hooksPath .githooks
```

## PR

- 目标分支默认 `alpha`；`alpha → beta` 为候选晋升 PR；`beta → main` 为发布 PR
- 标题同样使用 Conventional Commits（squash 后作为提交标题）
- 说明改了什么、为什么改、怎么验证；UI 改动附截图
- 提交前跑 `dotnet test Starcloud.slnx -c Debug`，CI 必须通过
- 不混入无关格式化或重构
- 合并前必须通过 `build`、`hygiene`、`pr-title`、`dependency-review`；`dev/<name>`/短分支用 Squash，`alpha → beta` 与 `beta → main` 用 Merge commit
- 合并到 `alpha` 后删除短分支（`dev/<name>` 保留）；评审与合并权限细节见 [`docs/GOVERNANCE.md`](docs/GOVERNANCE.md#15-评审与合并权限)

## Issue 与标签

- Issue 全部使用 GitHub Issue Forms：Bug 报告（`bug`）、功能建议（`enhancement`）、问题与讨论（`question`）
- 必填字段只包含定位问题所需的信息；日志、截图、替代方案可选
- 安全漏洞走私密报告，不要开公开 Issue
- `area:*`、`documentation`、`dependencies` 由 labeler 按改动路径自动添加；类型、优先级、`needs-*` 由维护者分诊时添加
- 计划进入某个版本时由维护者挂对应 milestone（`vX.Y.Z` / `kernel-vX.Y.Z`）
- 完整标签清单见 [`.github/labels.yml`](.github/labels.yml)

## 发布与版本

- 遵循 SemVer；启动器 tag 为 `vX.Y.Z`，框架包为 `kernel-vX.Y.Z`，预发布加 `-alpha.N` / `-beta.N` / `-rc.N`
- tag 只从 `main` 创建，且必须与对应 csproj 的 `<Version>` 一致
- 发布范围由 milestone 决定；发布 PR 把 `[Unreleased]` 条目移入 `## [X.Y.Z] - YYYY-MM-DD`
- 发布 PR 中同步更新 `CHANGELOG.md`；Release 说明以 CHANGELOG 对应小节为准
- tag 推送后 `release.yml` 只创建草稿 Release，转正式发布需人工确认
- 不要手工删除或移动已推送的 tag

## 开发工具限制

- **禁止使用 Claude Code 及任何 Claude 家族产品进行本项目的开发**，包括代码生成、修改、审查、补全、
  重构、测试编写、文档/提交信息撰写、Issue/PR 处理、CI 自动化，以及以 Claude 模型或 Anthropic 产品
  作为后端/代理的编辑器、CLI、Agent 与自动化工具
- 本项目采用 [MIT + NO CLAUDE License (MITNC-1.0)](LICENSE)，违反上述限制的贡献将被拒绝，
  相关许可授权依 LICENSE 第 2 节自动终止

## 仓库边界

- 本仓库为 MITNC-1.0（source-available，非 OSI 开源）；不得复制或静态链接 GPL 代码
- 渲染插件是独立 GPLv3 仓库，只通过 `RenderPluginApi` / IPC 交互
- 移动端是独立仓库，通过 `Starcloud.Stellaria` 包复用内核；其许可证以该仓库自身声明为准
- 跨仓库复制代码前先做许可证审查，详见 [`docs/GOVERNANCE.md`](docs/GOVERNANCE.md)

## 代码规范

- 遵循根目录 `.editorconfig`；C# 使用 4 空格、文件级 namespace、nullable 开启
- **避免上帝类**：一个类只承担一类职责。文件超过约 600 行或公开成员超过 30 个时，优先按职责拆分；`partial` 只是拆文件，不算拆分职责
- 组合根（`AppServices`、Bridge 启动）只做装配，业务逻辑放到 Core 服务或独立处理器
- 不新增静态可变全局状态；优先构造函数注入与 `Starcloud.Kernel` 契约
- `Starcloud.Kernel` 不引入平台或具体功能代码，保持 `net10.0` 零平台依赖
- 下载、启动、渲染、账户等功能通过插件 / 服务实现，不写进内核
- 公共 API 与行为变更同步更新 `docs/` 和测试
