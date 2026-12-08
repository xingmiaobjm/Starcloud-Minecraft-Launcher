## 变更类型

<!-- 勾选主要类型。PR 标题必须是 Conventional Commits，CI 的 pr-title 会校验。 -->

- [ ] `feat` 新功能
- [ ] `fix` 缺陷修复
- [ ] `docs` 文档
- [ ] `style` 格式（不改行为）
- [ ] `refactor` 重构（不改行为）
- [ ] `perf` 性能
- [ ] `test` 测试
- [ ] `build` 构建 / 依赖
- [ ] `ci` CI
- [ ] `chore` 杂项
- [ ] `revert` 回滚

## 影响范围

<!-- 勾选受影响模块，便于评审与自动打标签（area:*）。 -->

- [ ] `kernel`（Starcloud.Kernel / Starcloud.Stellaria）
- [ ] `core`（Starcloud.Core）
- [ ] `app`（桌面 UI 与宿主）
- [ ] `bridge`（Bridge 协议与进程）
- [ ] `seedmap`（种子地图与 native）
- [ ] `docs`（文档）
- [ ] `repo`（CI、模板、发布与仓库治理）

## 变更内容

<!-- 改了什么、为什么改；一个 PR 只做一件事。 -->

## 关联 Issue

<!-- 自动关闭用 Closes #123；没有关联写“无”。 -->

Closes #

## 破坏性变更

<!-- 有则写清影响面、迁移方式与版本号影响（0.x 升 MINOR，1.0 起升 MAJOR）；无则写“无”。 -->

无

## 验证

<!-- 跑过的命令、平台与结果；UI 改动附截图或录屏。 -->

- [ ] `dotnet build Starcloud.slnx -c Debug`
- [ ] `dotnet test Starcloud.slnx -c Debug`
- [ ] 手工验证（写明步骤与平台）

截图 / 录屏：

## 自查清单

- [ ] 目标分支是 `alpha`（仅发布 PR 指向 `main`）
- [ ] PR 标题符合 Conventional Commits（squash 后成为提交标题）
- [ ] 公共 API / 行为变更已同步更新文档与测试
- [ ] 用户可感知的变更已追加到 `CHANGELOG.md` 的 `[Unreleased]`
- [ ] 已挂对应里程碑（`vX.Y.Z` 或 `kernel-vX.Y.Z`），或确认属于 backlog
- [ ] 未提交密钥、令牌、个人绝对路径、构建产物
- [ ] 没有把无关改动混进本 PR

> 分支模型、评审与合并规则、发布与标签见 [`docs/GOVERNANCE.md`](../docs/GOVERNANCE.md)。
