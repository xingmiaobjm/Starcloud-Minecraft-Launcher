# 安全策略

## 支持范围

`main` 与 `alpha` 的最新提交。旧版本不单独维护。

## 报告漏洞

请使用 GitHub 的私密漏洞报告：仓库页面 → **Security** → **Report a vulnerability**。
不要为安全漏洞开公开 issue。

报告时尽量包含：

- 影响版本 / 提交
- 复现步骤与影响（例如能否绕过插件签名、读取令牌、执行任意代码）
- 相关日志或最小复现

## 重点关注

- 插件签名、`integrity.json` 校验与权限边界
- 微软 / Yggdrasil 登录令牌的存储与传递
- 下载校验（SHA1 / SHA256 / SHA512）、镜像与重定向
- Bridge 的 JSON 协议输入处理
- 组件安装与解压路径穿越

## 依赖与自动化

- Dependabot 每周检查 NuGet 与 GitHub Actions（见 `.github/dependabot.yml`）
- PR 中的高危依赖由 `dependency-review` 检查拦截
- 仓库需启用 Dependabot alerts、Secret scanning + Push protection、私密漏洞报告（设置项）
- 依赖升级 PR 与业务改动分开；破坏性升级在 CHANGELOG 中注明

## 第三方组件与许可

- 本仓库为 MITNC-1.0（source-available，非 OSI 开源），不得引入或静态链接 GPL 代码
- 禁止使用 Claude Code 及任何 Claude 家族产品进行本项目的开发或安全审查
- 移动端的 GPL/LGPL 运行时组件以独立文件分发，见该仓库 `THIRD-PARTY.md`
- 渲染插件为独立 GPLv3 仓库；涉及插件实现的漏洞请同时报告到插件仓库
- 第三方组件漏洞请附上游项目、版本与许可证信息
