# Changelog

本项目的所有重要变更记录在此。格式基于 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)，
版本号遵循 [语义化版本](https://semver.org/lang/zh-CN/)。

分类固定为：`Added`、`Changed`、`Deprecated`、`Removed`、`Fixed`、`Security`。

## [Unreleased]

### Added

- 仓库治理文档：`docs/GOVERNANCE.md`、`CONTRIBUTING.md`、`SECURITY.md`
- GitHub Issue Forms（Bug、功能建议、问题与讨论）、PR 模板、标签清单与 labeler 自动标签
- 发布流水线 `release.yml`（tag/版本校验 + 草稿 Release）与 `dependency-review.yml`

### Changed

- Dependabot 提交前缀改为 Conventional Commits，避免 `pr-title` 检查失败
- Issue 模板默认标签与 `.github/labels.yml` 对齐，并补充评审、合并与里程碑规则

### Deprecated

### Removed

### Fixed

### Security

- 增加私密漏洞报告入口与安全策略（`SECURITY.md`）

<!--
发布约定：
1. 日常只往 [Unreleased] 追加条目。
2. 发布 PR（alpha → main）中把内容移到 `## [X.Y.Z] - YYYY-MM-DD`。
3. 条目写用户可感知的行为，不复制提交列表；破坏性变更单列。
4. 首个 tag 发布后，在此追加历史版本小节。
-->
