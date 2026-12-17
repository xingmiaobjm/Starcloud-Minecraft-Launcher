# Changelog

本项目的所有重要变更记录在此。格式基于 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)，
版本号遵循 [语义化版本](https://semver.org/lang/zh-CN/)。

分类固定为：`Added`、`Changed`、`Deprecated`、`Removed`、`Fixed`、`Security`。

## [Unreleased]

### Added

### Changed

### Deprecated

### Removed

### Fixed

### Security

## [0.4.0-beta.1] - 2026-12-17

### Added

- 插件体系：领域目录、官方签名门控、外部插件扫描登记与统一启停状态，并重做插件页、插件市场与插件导航
- 原生种子地图引擎与交互画布
- 跨页面 Toast 提示条
- Starcloud ID 设备码登录与邮箱注册
- 实验室工具拆分并接入投影社区
- packwiz 整合包安装与版本内容服务
- 启动服务接线与设备互联开关
- 3D 皮肤渲染优化与皮肤库排序
- Java 运行时自动下载、检测与补全（Windows / Linux / macOS）
- 任务中心逐步骤进度、完成提示与完成后自动返回
- 开发规范 `AGENTS.md`、设计系统说明 `DESIGN.md`、治理文档 `CONTRIBUTING.md` / `SECURITY.md`
- GitHub Issue Forms（Bug、功能建议、问题与讨论）、PR 模板、标签清单、labeler 自动标签、发布流水线 `release.yml` 与 `dependency-review.yml`

### Changed

- 内核命名空间统一为 `Starcloud.Stellaria.Kernel`，启动器契约独立为 `Starcloud.LauncherContracts` 插件
- 版本详情页、隐藏版本与好友/下载页调整；下载进度统一到任务中心展示
- 统一项目名称并更新 README 功能说明
- Dependabot 提交前缀改为 Conventional Commits；Issue 模板默认标签与 `.github/labels.yml` 对齐，并补充评审、合并与里程碑规则
- 文档目录 `docs/` 移出版本库

### Deprecated

### Removed

### Fixed

- Forge / NeoForge 安装器成功判定与安装步骤进度展示
- Linux Wayland / VMware 兼容与 macOS LWJGL2 兼容垫片
- macOS 下符号链接校验误伤位于临时目录/符号链接路径下的合法游戏目录
- 跨平台测试与 CI 稳定性：时区依赖、无 GPU 环境的 D3D 设备丢失、Windows 专用工具校验、源码末尾换行

### Security

- 增加私密漏洞报告入口与安全策略（`SECURITY.md`）

<!--
发布约定：
1. 日常只往 [Unreleased] 追加条目。
2. 发布 PR（alpha → main）中把内容移到 `## [X.Y.Z] - YYYY-MM-DD`。
3. 条目写用户可感知的行为，不复制提交列表；破坏性变更单列。
4. 首个 tag 发布后，在此追加历史版本小节。
-->
