# Starcloud 仓库治理规范

> 状态：提案（2026-12-09）。本文件只描述规则；GitHub 上的分支保护、标签、Secrets、扫描开关等设置需人工确认后另行操作，清单见[第 7 节](#7-待确认清单)。
>
> 适用范围：`Starcloud`（主仓，MIT）、`Starcloud-Mobile`（移动端，MIT）、`starcloud-render-plugin`（渲染插件，GPLv3）。

## 0. 现状盘点与冲突

| 仓库 | 远端 | 本地分支 | 许可证 | `.github/` | 结论 |
|---|---|---|---|---|---|
| Starcloud | `xingmiaobjm/Starcloud-Minecraft-Launcher` | `alpha`、`main`（与 origin/main 同一提交 `81232dc`）；`master` 为陈旧本地分支 | MIT | CI、hygiene、pr-title、dependabot、labeler、CODEOWNERS、Issue/PR 模板、release、dependency-review | 流水线、CHANGELOG、标签清单已落地；GitHub 端设置待确认（第 7 节） |
| Starcloud-Mobile | **无** | `master` | **MIT**（不是 GPLv3） | 无 | 需建仓；Kernel 用相对路径引用主仓，独立克隆无法构建 |
| starcloud-render-plugin | 配置了 `Starcloud-Render-Plugin.git`，但 `git ls-remote` 返回 **Repository not found** | `master` | GPLv3 | 无 | 远端未创建/私有/无权限，与“仅本地”描述不符，需确认 |

已发现的问题：

1. **Dependabot 与 PR 标题检查冲突**：`pr-title.yml` 只接受 Conventional Commits，而 Dependabot 默认标题是 `Bump ...`，现有依赖升级 PR 会直接失败。已在 `dependabot.yml` 增加 `commit-message.prefix` 修复。
2. **提交规范有三处实现**：`.githooks/commit-msg`、`pr-title.yml`、文档。三者规则一致，不算冲突；但本地钩子可被 `--no-verify` 绕过，**CI 是唯一权威**。钩子依赖每个克隆执行 `git config core.hooksPath .githooks`。
3. **`ci.yml` 与 `hygiene.yml` 重复 restore/build 整个解决方案**：成本重复但语义不同（后者校验 XML 文档注释），暂时接受；若 CI 变慢，再把 hygiene 收窄到文档注释检查。
4. **Bug 模板的 Android 选项已标注归属 `Starcloud-Mobile`**；Mobile 建仓后改为独立 Issue 入口，主仓不再受理 Android 平台问题。
5. **存在未合并的 Dependabot 分支**（`actions/checkout-7`、`actions/setup-dotnet-6`），而 workflow 仍固定 `@v4`，需要决定是否升级。
6. **版本号只写在 csproj**（App `0.4.0-beta.1`，Kernel `0.2.0`），仓库没有任何 tag/Release，README 又写 `0.4.0-beta.x`。发布时必须让 tag 成为唯一事实来源。
7. **标签清单已加入 `.github/labels.yml`**：Issue 模板默认标签与 `area:*`、`priority:*` 已存在；本次新增的状态标签 `needs-info`、`ready`、`in-progress`、`fixed-pending-release`、`deferred` 与 `priority: p3` 已通过 `gh label create` 创建，历史标签保留原颜色。
8. **Mobile 的 Kernel 依赖**是 `..\..\..\Starcloud\src\Starcloud.Kernel\Starcloud.Kernel.csproj`，跨仓库相对路径只在相邻目录布局下成立。

---

## 1. 分支模型与合并策略

### 1.1 分支职责

| 分支 | 用途 | 写入方式 | 生命周期 |
|---|---|---|---|
| `main` | 可发布历史；tag 只打在这里 | 只接受 `alpha → main` 的发布 PR | 永久 |
| `alpha` | 日常集成，CI 全量运行 | 只接受功能分支 PR | 永久 |
| `feat/<topic>`、`fix/<topic>`、`refactor/<topic>`、`docs/<topic>`、`chore/<topic>` | 单个改动 | 从 `alpha` 切出，squash 回合 | 合并后删除 |
| `release/<version>` | 仅当发布需要冻结时使用 | 从 `alpha` 切出，修复后回合 | 发布后删除（可选） |

### 1.2 日常流程

1. 从最新 `alpha` 切短分支。
2. 提交按 Conventional Commits，PR 目标为 `alpha`。
3. CI 必须通过：`build`、`hygiene`、`pr-title`、`dependency-review`。
4. **Squash merge** 进 `alpha`，PR 标题即最终提交标题；合并后删除源分支。
5. 不允许直接 push 到 `alpha`/`main`，不允许 force push，不允许删除受保护分支。

### 1.3 发布流程

1. 从 `alpha` 开 PR 到 `main`，标题 `chore(release): vX.Y.Z`，正文附 CHANGELOG 摘要。
2. **Merge commit**（不要 squash）合并，保留 `alpha` 的提交历史。
3. 在 `main` 上打 annotated tag（见第 4 节），触发 `release.yml` 生成草稿 Release。
4. 发布后把 `main` 反向合并回 `alpha`（`git merge main`），保持祖先关系，避免下次发布冲突。
5. **不要 rebase 已推送的 `alpha`/`main`**。

### 1.4 保护规则建议（需在 GitHub 设置，见第 7 节）

| 规则 | `main` | `alpha` |
|---|---|---|
| Require a pull request before merging | 是 | 是 |
| Required approvals | 0（单维护人）→ 有第二位维护者后改为 1 | 0 |
| Dismiss stale approvals | 是 | 是 |
| Require status checks | `build / windows`、`build / cross-platform (ubuntu-latest)`、`build / cross-platform (macos-latest)`、`hygiene / source-bytes`、`hygiene / xml-docs`、`pr-title / conventional`、`dependency-review / review` | 同左 |
| Require branches to be up to date | 是 | 是 |
| Require conversation resolution | 是 | 是 |
| Require linear history | 否（发布用 merge commit） | 否（squash 已保证单提交） |
| Allow force pushes | 否 | 否 |
| Allow deletions | 否 | 否 |
| Include administrators | 是 | 是 |

> 单维护人时 GitHub 不允许批准自己的 PR，因此 approvals 设为 0，靠必需检查兜底；增加协作者后立即升为 1。

### 1.5 评审与合并权限

- **谁能合**：拥有 `write` 权限的维护者（当前 `CODEOWNERS` 全路径指向 `@xingmiaobjm`）。外部贡献者只能提 PR，不能自行合并。
- **需要几个 review**：当前 **0 个**（单维护人，GitHub 不允许批准自己的 PR）；出现第二位维护者后改为 **1 个**，并在分支保护中启用 “Require approvals”。任何情况下都不得通过管理员绕过保护。
- **必须通过的检查**：`build / windows`、`build / cross-platform (ubuntu-latest)`、`build / cross-platform (macos-latest)`、`hygiene / source-bytes`、`hygiene / xml-docs`、`pr-title / conventional`、`dependency-review / review`。`labeler / label` 只负责自动打标签，**不作为**必需检查。
- **自己合自己的 PR**：单维护人允许，前提是必需检查全绿、所有 review 会话已解决、没有未处理的 review request、PR 模板信息完整；发布 PR（`alpha → main`）同样适用。
- **合并方式**：短分支用 **Squash**；`alpha → main` 发布 PR 用 **Merge commit**（保留 `alpha` 历史）。**Rebase merge 禁用**。仓库当前只开了 Squash，需在 Settings 中额外打开 Merge commit（见第 7 节第 18 项）。
- **合并后**：删除源分支（仓库已启用合并后自动删除）；squash 后的提交标题取自 PR 标题，因此 PR 标题就是最终提交信息。
- **例外**：安全修复可通过私密 advisory 的临时分支处理，但仍须过 CI；紧急回滚用 `revert` PR，不直接 push 受保护分支。

---

## 2. 提交与 PR 规范

- 采用 [Conventional Commits](https://www.conventionalcommits.org/)：`<type>(<scope>): <subject>`，详见 `CONTRIBUTING.md`。
- `type`：`feat`、`fix`、`docs`、`style`、`refactor`、`perf`、`test`、`build`、`ci`、`chore`、`revert`。
- `scope` 建议：`kernel`、`core`、`app`、`bridge`、`seedmap`、`mobile`、`render`、`docs`、`repo`、`ci`。
- 破坏性变更：类型后加 `!`，正文写 `BREAKING CHANGE:`。`0.x` 阶段破坏性变更升 MINOR，`1.0.0` 起升 MAJOR。
- 第一行祈使句、不加句号、不超过 72 字符；正文说明“为什么”。
- 一个提交只做一件事；不混入无关格式化、重命名或依赖升级。
- PR 标题必须符合上述格式（squash 后成为 `alpha` 上的提交标题）。
- PR 描述必须包含：改了什么、为什么、如何验证、风险与回滚方式；UI 改动附截图。
- 建议单个 PR 变更行数控制在 400 行以内，超出时拆分或说明原因。
- 禁止提交密钥、令牌、个人绝对路径、构建产物；提交前跑 `dotnet test Starcloud.slnx -c Debug`。
- 合并方式：短分支用 **Squash**，`alpha → main` 用 **Merge commit**；不使用 Rebase merge。
- 安全漏洞不走进公开 PR/Issue，按 `SECURITY.md` 私密报告。

---

## 3. Issue 与标签

### 3.1 标签体系

机器可读清单见 [`.github/labels.yml`](../.github/labels.yml)，分六组：

| 组 | 标签 | 用途 |
|---|---|---|
| 类型 | `bug`、`enhancement`、`documentation`、`question` | 与 Issue 模板的默认标签一致 |
| 状态 | `needs-info`、`ready`、`in-progress`、`fixed-pending-release`、`deferred` | 生命周期主状态，青色系；一个 Issue 同时只保留一个 |
| 流程 | `needs-repro`、`needs-design`、`blocked`、`duplicate`、`invalid`、`wontfix` | 分诊阻塞与关闭原因 |
| 领域 | `area: kernel`、`area: core`、`area: app`、`area: bridge`、`area: seedmap`、`area: mobile`、`area: render-plugin`、`area: repo` | 路由到对应模块/仓库 |
| 优先级 | `priority: p0`、`priority: p1`、`priority: p2`、`priority: p3` | 暖色系；判定条件见 3.5 |
| 其他 | `good first issue`、`help wanted`、`dependencies`、`release` | 贡献引导、依赖与发布 |

状态语义：

| 标签 | 含义 | 退出条件 |
|---|---|---|
| `needs-info` | 缺少版本、平台、步骤等关键信息 | 作者补齐后改 `ready`；14 天无回应则关闭 |
| `ready` | 信息齐全、方案明确 | 开始处理改 `in-progress`；暂缓改 `deferred` |
| `in-progress` | 维护者已受理并正在处理 | 修复合入 `alpha` 后改 `fixed-pending-release` |
| `fixed-pending-release` | 已修复，等待下个版本发布 | 随 milestone 发布后关闭 |
| `deferred` | 延期开发：确认有效但本阶段不做 | 复评后重新排期改 `ready`，或按关闭原因关闭 |

`needs-repro`、`needs-design`、`blocked` 的既有语义保持不变：`needs-repro` 表示缺少最小复现；`needs-design` 表示方案或对外契约未定；`blocked` 表示被外部依赖、上游修复或未决决策阻塞，可与任一状态并存。

规则：每个 Issue 至少一个类型标签；跨仓库问题只留一个主仓库的 Issue，用 `area:` 标注并在正文链接另一仓库。

### 3.2 Issue 模板

全部使用 GitHub Issue Forms（`.github/ISSUE_TEMPLATE/*.yml`），`blank_issues_enabled: false`，强制走表单：

| 模板 | 默认标签 | 必填字段 | 选填字段 |
|---|---|---|---|
| `bug_report.yml` | `bug` | 版本/提交、运行平台、复现步骤、期望行为、现象与报错、复现频率、已搜索确认 | 系统与环境、影响范围、是否最新构建 |
| `feature_request.yml` | `enhancement` | 要解决的场景、期望行为、已搜索确认 | 现在怎么绕过、影响的人群、替代方案、是否愿意提交 PR |
| `question.yml` | `question` | 问题类型、问题描述 | 已尝试/背景、相关链接 |

- 必填项只保留定位问题所需的最小集合；日志与截图选填，避免贡献者因无法提供而放弃提交。
- `config.yml` 保留安全漏洞私密报告入口（指向 Security advisories），`blank_issues_enabled: false` 保持。
- Mobile 仓库建立后：在 `config.yml` 增加移动端 Issue 入口；Android 平台问题不在主仓受理。
- 插件问题：在插件仓库建 issue 模板；主仓只收“宿主与插件协议不兼容”类问题。

### 3.3 标签自动化与责任

- 自动：`.github/workflows/labeler.yml` 在 PR 打开/更新时按 `.github/labeler.yml` 的路径规则添加 `area: *`、`documentation`、`dependencies`。只加不删（`sync-labels: false`），手工标签不会被覆盖。
- 作者：PR 打开后补一个类型含义（标题已体现），并在模板中勾选影响范围；Issue 作者无需自行加标签。
- 维护者：按 3.4 分诊并打状态标签，按 3.5 打 `priority: p0|p1|p2|p3`；关闭时加 `duplicate` / `invalid` / `wontfix`。
- 新标签必须先写入 `.github/labels.yml` 并在 GitHub 创建，否则 labeler 会因标签不存在而失败。

### 3.4 分诊流程与时限

- **谁受理**：拥有 `triage` 或 `write` 权限的维护者（当前为 `@xingmiaobjm`，由 `CODEOWNERS` 指定）。社区成员可以评论补充信息，但不自行添加状态、优先级或关闭标签。
- **首次分诊**：新 Issue 在 **48 小时内**完成首次分诊，至少打 1 个类型标签和 1 个 `area:` 标签，并给出 `priority:`、`needs-*` 或关闭结论之一。
- **分级时限**：
  - P0：**24 小时内**响应并给出处置方案（修复、回滚或临时规避）。
  - P1：**3 个工作日内**决定是否进入当前迭代。
  - P2 / P3：**7 天内**完成分诊，排期或退回 backlog。
- **等待作者**：信息不足打 `needs-info`，缺少最小复现打 `needs-repro`；作者 **14 天**无回应则关闭，补充后可随时 reopen 重新分诊。
- **状态流转**：`needs-info` / `needs-repro` → `ready`（信息齐全）→ `in-progress`（开始处理）→ `fixed-pending-release`（修复已合入 `alpha`）→ 发布后随 milestone 关闭；确认有效但本阶段不做的转 `deferred`。
- 一个 Issue 同时只保留一个主状态；`blocked` 可与任一状态并存，用于说明外部阻塞原因。

### 3.5 优先级判定

判定维度：影响面（多少用户/平台）、严重度（数据/主流程/局部）、可绕过性。

| 级别 | 判定条件 | 处理方式 |
|---|---|---|
| P0 | 无法启动或无法进入主界面；数据丢失或存档损坏；可利用的安全问题（走私密 advisory）；大范围崩溃且无绕过 | 立即修复，阻断发布，进当前/热修 milestone |
| P1 | 主流程可用性受损（启动、下载、启动游戏、插件加载等）但存在临时绕过；影响多数用户或为明确回归 | 本迭代必修，进下一个发布 milestone |
| P2 | 一般缺陷：局部功能异常、特定条件下触发、有绕过方式 | 排期处理，按容量进 milestone |
| P3 | 体验、文案、性能优化、功能建议、文档问题 | backlog，不阻塞发布 |

- 安全漏洞一律按 `SECURITY.md` 私密报告，用 `priority: p0` 跟踪但不公开细节。
- 判定存疑时先给较低级别并说明理由；有新证据再升级，升级需在 Issue 中留言说明原因。

### 3.6 延期、里程碑与 CHANGELOG

- **延期**：确认有效但当前版本/阶段不做的 Issue 打 `deferred`，移出 milestone 退回 backlog，**不关闭**，并在评论中写明延期原因与复评条件。每个发布周期复评一次。
- **进入里程碑**：只有 `ready`（信息齐全、方案明确）且优先级为 P0–P2 的 Issue 才挂 milestone；P0 直接进当前/热修 milestone，P1 进下一个发布，P2 视容量安排；P3 与 `deferred` 默认不挂 milestone，无 milestone 即 backlog。
- **PR 与关闭**：PR 正文用 `Closes #123` 关联；合并到 `alpha` 后 Issue 进入 `fixed-pending-release`，随发布关闭。
- **与 CHANGELOG 的关系**：milestone 是 CHANGELOG 的取数范围；用户可感知的修复/功能在合并后写入 `[Unreleased]`，发布 PR 时按 milestone 整理到对应版本小节；内部重构、测试与 CI 改动不写 CHANGELOG。Issue/PR 标题不是 CHANGELOG 条目。

---

## 4. 发布与版本

### 4.1 版本号

- 遵循 SemVer 2.0：`MAJOR.MINOR.PATCH[-prerelease]`。
- 预发布：`-alpha.N` → `-beta.N` → `-rc.N`，序号从 1 递增。
- 两条独立版本线：
  - 启动器：tag `vX.Y.Z[-pre]`，对应 `src/Starcloud.App/Starcloud.App.csproj` 的 `<Version>`。
  - 框架包 `Starcloud.Stellaria`：tag `kernel-vX.Y.Z[-pre]`，对应 `src/Starcloud.Kernel/Starcloud.Kernel.csproj` 的 `<Version>`。
- **tag 是发布版本的唯一事实来源**；csproj 中的版本是开发期默认值，发布 PR 中同步修改。
- 只从 `main` 打 tag；tag 使用 annotated（有维护者签名密钥后改为 signed）。
- `release.yml` 会校验 tag 与 csproj `<Version>` 完全一致，不一致直接失败。

### 4.2 CHANGELOG

- 根目录 `CHANGELOG.md`，遵循 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)。
- 分类固定：`Added`、`Changed`、`Deprecated`、`Removed`、`Fixed`、`Security`。
- 日常只往 `[Unreleased]` 追加；发布 PR 中把内容移到 `[X.Y.Z] - YYYY-MM-DD`。
- 条目写用户可感知的行为，不抄提交列表；破坏性变更单列。

### 4.3 Release Notes 与流水线

- `.github/workflows/release.yml` 在 push tag 时运行：构建 Release、跑测试、校验版本、创建**草稿** Release。
- Release 正文以 GitHub 自动生成（按 PR/提交分组）为底稿，发布前用 CHANGELOG 对应小节替换或补充。
- 草稿转正式发布、附二进制产物、NuGet 推送都需要人工确认（见第 7 节）。
- 二进制签名、自动更新清单尚未确定，流水线暂不产出安装包。

### 4.4 里程碑与版本衔接

- **里程碑即发布范围**：每个计划发布的版本建一个 milestone，命名与 tag 一致（启动器 `vX.Y.Z`，框架包 `kernel-vX.Y.Z`）。未排期的 Issue/PR 不挂 milestone，视为 backlog。
- **挂载时机**：维护者在分诊/排期时给 Issue 挂 milestone；PR 默认继承其关联 Issue 的 milestone，无关联 Issue 时由作者在合并前补挂或说明属于 backlog。
- **关闭 Issue**：PR 正文用 `Closes #123` 关联，合并到 `alpha` 时自动关闭；Issue 保留在原 milestone 中，作为该版本的发布内容清单。
- **写 CHANGELOG**：发布 PR（`alpha → main`）把 milestone 内用户可感知的条目从 `[Unreleased]` 移入 `## [X.Y.Z] - YYYY-MM-DD`，破坏性变更单列。
- **打 tag 与收尾**：tag 只从 `main` 创建并触发 `release.yml`；Release 发布后关闭对应 milestone，未完成项移到下一个 milestone 或退回 backlog。
- 一个 Issue 只能属于一个 milestone；跨版本的长期工作拆成子 Issue 分别排期。

---

## 5. 安全与依赖

### 5.1 依赖与扫描

- Dependabot（`dependabot.yml`）：NuGet 与 GitHub Actions 每周检查，分组升级，提交前缀 `chore(deps)` / `chore(ci)`，避免 PR 标题检查失败。
- 移动端建仓后单独配置：`nuget` + `gradle`；插件仓库：`gradle` + `github-actions`。
- 必须开启（设置项）：Dependabot alerts、Dependabot security updates、Secret scanning + Push protection、Private vulnerability reporting。
- CodeQL：主仓 C# 建议用 GitHub 默认设置；开启方式属设置项，需确认。
- `.github/workflows/dependency-review.yml` 在 PR 中拦截高危依赖；依赖图对公开仓库默认开启。
- 依赖升级 PR 与业务 PR 分开；破坏性升级在 CHANGELOG 的 `Changed` 中注明。

### 5.2 许可证边界（MIT / GPLv3）

| 仓库 | 许可证 | 允许 | 禁止 |
|---|---|---|---|
| Starcloud | MIT | 自有实现；通过进程/API/IPC 调用 GPL 插件 | 复制或静态链接 GPL 代码；把 GPL 源文件放进本仓库 |
| Starcloud-Mobile | MIT（原创代码） | 以独立文件分发 JRE/LWJGL/glfw-stub 等第三方运行时（mere aggregation） | 把 GPL 组件编进主 APK 或静态链接；把修改过的 GPL 组件源码并入 `src/` |
| starcloud-render-plugin | GPLv3 | 基于 ZL2 的渲染/触碰实现；独立 APK 分发 | 把本仓库代码复制进 MIT 主仓；与主仓共享源文件 |

执行规则：

1. 跨仓库只通过稳定契约交互：主仓 ↔ 插件用 `RenderPluginApi` / Intent / IPC；主仓 ↔ 移动端用 `Starcloud.Stellaria` 包与插件契约。
2. 任何跨仓库复制代码前先做许可证审查；GPL 代码的修改只能留在 GPL 仓库，并以 GPLv3 发布。
3. 每个仓库必须有 `LICENSE`；含第三方运行时/库的仓库必须有 `THIRD-PARTY.md` 或 `NOTICE`，逐项写明许可证与来源 URL。
4. 发行物附带对应许可证文本；GPL 仓库同时提供完整对应源码（tag + 源码包）。
5. 不把 Minecraft 客户端、资源或库打进发行物（Mojang EULA）。

---

## 6. 多仓库协同

| 仓库 | 建议可见性 | 许可证 | 远端动作 | 同步方式 |
|---|---|---|---|---|
| Starcloud | 公开（现状） | MIT | 保持 | 主干；发布 `Starcloud.Stellaria` 包 |
| Starcloud-Mobile | 公开 | MIT | 新建 `xingmiaobjm/Starcloud-Mobile`，`master` 改名为 `main` | 通过 NuGet 包引用内核，不复制源码 |
| starcloud-render-plugin | 公开 | GPLv3 | 确认/重建 `Starcloud-Render-Plugin` 远端并推送 | 独立发版；与主仓只走 IPC 契约 |

### 6.1 Mobile 仓库

- 许可证事实：**MIT**，不是 GPLv3；GPL/LGPL 只出现在 `THIRD-PARTY.md` 的外部组件中。
- 建仓前必须处理：`Starcloud.Mobile.Kernel.csproj` 对主仓的相对 `ProjectReference` 改为 `PackageReference Include="Starcloud.Stellaria" Version="x.y.z"`（或 git submodule），否则单独克隆无法构建。
- 建仓后补齐：`.github/workflows/ci.yml`（`dotnet build/test Starcloud.Mobile.slnx`，Android 构建可选）、Issue/PR 模板、`dependabot.yml`、`.editorconfig`、`.gitattributes`、分支保护。
- 清理未跟踪的 `.tmp-*` 调试文件后再首次推送。
- 版本与发版：与主仓独立，tag `mobile-vX.Y.Z`；在 README 标注兼容的 `Starcloud.Stellaria` 版本区间。

### 6.2 渲染插件仓库

- 远端当前不可达（`Repository not found`），需确认是未创建、私有还是无权限；确认后推送 `master`（建议改名 `main`）。
- 补齐：`.github/workflows/ci.yml`（Gradle `assembleDebug`）、`dependabot.yml`（gradle/actions）、Issue/PR 模板、`CONTRIBUTING.md`（贡献即同意 GPLv3）。
- 发版：tag `plugin-vX.Y.Z`，Release 附 APK 与对应源码；README/Release 中保留 ZL2 版权与 GPLv3 声明。
- 不把插件源码复制进主仓；主仓只依赖其公开的 `RenderPluginApi` 与 Intent 协议。

### 6.3 跨仓库问题路由

- 内核/桌面/SeedMap → 主仓；Android 宿主/触控/移动 UI → Mobile；渲染器实现与渲染配置 → 插件仓库。
- 协议不兼容：在协议定义方（主仓 `docs/plugin-spec-v3.md`）开 Issue，另两仓链接过去。
- 三仓共用同一套 Conventional Commits、分支命名与 PR 检查规则；附属仓库建立远端后复制主仓 workflow。

---

## 7. 待确认清单

以下操作会改变 GitHub 状态或产生外部影响，本文件不代为执行。

| # | 事项 | 在哪操作 | 为什么 |
|---|---|---|---|
| 1 | `main` 分支保护 | Settings → Branches → Add rule | 防止直接推送/强推，要求 CI 与 PR |
| 2 | `alpha` 分支保护 | 同上 | 保证集成分支始终可构建 |
| 3 | 补齐标签（本次已创建 `needs-info`、`ready`、`in-progress`、`fixed-pending-release`、`deferred`、`priority: p3`） | Issues → Labels，或按 `labels.yml` 用 label-sync 工具导入 | 模板默认标签与 labeler 使用的 `area:*`/`priority:*` 必须存在 |
| 4 | 开启 Dependabot alerts 与 security updates | Settings → Code security | `dependabot.yml` 只管版本升级，不负责告警 |
| 5 | 开启 Secret scanning + Push protection | Settings → Code security | 公开仓库免费，拦截误提交令牌 |
| 6 | 开启 Private vulnerability reporting | Settings → Code security | `SECURITY.md` 的私密报告入口依赖它 |
| 7 | 选择 CodeQL 默认设置或高级配置 | Settings → Code security | 持续扫描 C# 代码 |
| 8 | 确认 Dependency graph 已开启 | Settings → Code security | `dependency-review.yml` 依赖它 |
| 9 | 决定 Dependabot 分支 `checkout-7`、`setup-dotnet-6` 是否合并 | PR 列表 | 当前 workflow 固定 `@v4`，需统一版本 |
| 10 | 新建 `Starcloud-Mobile` 仓库并推送 | GitHub → New repository | 当前无远端，无法协作/备份 |
| 11 | Mobile 内核引用改为 NuGet 或 submodule | 代码改动（本次未动 C#/csproj） | 相对路径跨仓库无法独立构建 |
| 12 | 确认渲染插件远端 `Starcloud-Render-Plugin` | GitHub 仓库设置 / 权限 | `git ls-remote` 返回 Repository not found |
| 13 | 为附属仓库补 CI/模板/分支保护 | 各自仓库 Settings | 目前均无 `.github/` |
| 14 | 打首个 tag 并发布 Release | `git tag` + `release.yml` 草稿 | 仓库当前没有任何 tag/Release |
| 15 | 是否发布 NuGet 包 `Starcloud.Stellaria` | NuGet.org + 仓库 Secret `NUGET_API_KEY` | `release.yml` 暂不推送包 |
| 16 | 发布二进制/签名方案 | 发布流程决定 | 安装包签名与自动更新尚未定义 |
| 17 | 是否启用 merge queue | 分支保护设置 | 多人协作后再启用，单维护人无收益 |
| 18 | 允许 Merge commit | Settings → General → Pull requests | 当前只开 Squash，`alpha → main` 发布 PR 无法按规范合并 |
| 19 | 创建里程碑 `vX.Y.Z` / `kernel-vX.Y.Z` | Issues → Milestones | 排期与 CHANGELOG、tag 发布按里程碑对齐 |
| 20 | 把 `build/*`、`hygiene/*`、`pr-title / conventional`、`dependency-review / review` 设为必需检查 | Settings → Branches | 保护规则启用后，必需检查才会真正拦截合并 |

> 完成 1–8 后，再按 10–13 建附属仓库，最后用 14 做首次发布。
