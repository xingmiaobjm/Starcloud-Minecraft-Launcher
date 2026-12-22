# Starcloud Minecraft Launcher

[![License: MITNC-1.0](https://img.shields.io/badge/License-MITNC--1.0-red.svg)](https://github.com/the-shop/mitnc/blob/main/LICENSE)

**面向次世代的 Minecraft 启动器**：由星云创新（Nebula Innovation）主导开发，以高定制化体验与平台服务为核心。

桌面界面基于 **Avalonia 12 + FluentAvaloniaUI + Stellaria.Controls** 开发。项目以 **「一个内核，万物皆插件」** 为架构原则：通用插件内核、启动器契约插件与功能插件分层，让下载、安装、启动、账户和实验功能都可以替换或扩展。

> **项目状态：早期开发（`0.4.0-beta.1`）**
> 版本号以 [`src/Starcloud.App/Starcloud.App.csproj`](src/Starcloud.App/Starcloud.App.csproj) 为准。
> Windows 为当前主要开发平台；Linux / macOS 桌面端已完成适配并在虚拟机中验证基本构建与启动，仍在持续验证。
> 旧版 WinUI 3 实现已归档：[Starcloud-Minecraft-Launcher-Archived](https://github.com/xingmiaobjm/Starcloud-Minecraft-Launcher-Archived)。

## 架构：一个内核，万物皆插件

```
Starcloud.App（Avalonia 桌面宿主：Windows / Linux / macOS）
Starcloud.Bridge（stdin / stdout 行式 JSON 桥接，供外部壳复用 Core）
移动端宿主（独立仓库）
        │
        ▼
Starcloud.Core（功能实现与服务：下载、安装、Java、启动、账户、联机、实验室……）
        ├── Starcloud.Kernel（Starcloud.Stellaria，最小通用插件内核）
        ├── Starcloud.LauncherContracts（启动器契约插件）
        └── Starcloud.Plugin.Sdk（.netplug 插件开发 SDK）
```

### 通用内核 `Starcloud.Stellaria`

`Starcloud.Kernel` 面向 `net10.0`，只依赖 BCL，可作为 NuGet 包 `Starcloud.Stellaria` 打包，供桌面、Bridge、移动端等不同宿主复用。它只负责通用插件机制：

1. 插件描述与校验（`Id / Version / ApiVersion / Kind / Platforms / Permissions`）
2. 依赖解析：`provides`、`requires`、`depends`、`optional`、`conflicts`、`replaces`
3. 激活器：拓扑激活、懒激活、失败隔离、可逆停用
4. 服务注册与契约查询（多提供者按用户选择 / 优先级裁决）
5. 贡献点注册与事件总线（页面、导航、面板、卡片……）
6. 平台匹配、权限信任裁决与能力门控
7. 诊断计划：插件表、依赖图、激活顺序、缺失与冲突原因

版本区间支持 `*`、`^`、`~`、`>=`、`>`、`<=`、`<`；循环依赖会直接报告环路径；同一输入得到确定的激活计划。

内核不承载启动器领域契约或具体业务：下载、版本、Java、启动、渲染、账户等功能都不在内核里，而由 `Starcloud.Core` 与插件提供。

### 启动器契约插件 `Starcloud.LauncherContracts`

启动器公共契约已从内核迁出，独立为插件 `starcloud.launcher-contracts`（工程 `src/Starcloud.LauncherContracts`），包含：

- `ILaunchProfile`：启动档案调整
- `IRenderBackend` / `IRendererCatalog`：渲染后端与渲染器目录
- `IInputMapping`：输入映射

所有内置启动器插件都通过 `Depends` 依赖 `starcloud.launcher-contracts`；第三方启动器插件也应声明该依赖，从而保证契约在任何功能实现之前就绪。后续其他项目复用核心时，同样采用「一个契约插件 + 一组功能插件」的组合方式。

### 插件模型与信任

- **内置功能插件**：随桌面宿主登记，负责下载、加载器识别、版本安装、Java、启动、投影、LLM 网关、皮肤等能力。
- **外部插件**：
  - `.mclplug`：代码插件，支持 Jint JavaScript 沙箱与 Python 子进程运行时
  - `.netplug`：.NET 程序集插件（`runtime: "dotnet"`，通过 `Starcloud.Plugin.Sdk` 引用宿主契约）
  - `.scplug`：声明式插件，由宿主渲染为原生控件
- **信任与权限**：
  - 通过星云创新（Nebula Innovation）签名校验的插件可获得最高执行权限（包括宿主级契约）。
  - 未签名或使用未知密钥的插件按第三方未验证处理，只能申请白名单内的能力，并由用户授权。
  - 签名与包内容不一致的插件会被拒绝安装和加载。
  - 2.0 插件的签名保存在 `integrity.json`，覆盖整包摘要；包内文件被修改后签名即失效。

## 功能

- **版本管理**：Mojang 官方清单本地缓存；原版一键安装（客户端 jar / 库 / 资源 / natives，全程 SHA1 校验）
- **ModLoader**：Fabric / Quilt（profile 合并、`inheritsFrom` 继承链）、Forge / NeoForge（官方安装器）
- **版本隔离**：默认隔离 mods / 存档 / 配置 / 资源包 / 光影，可按版本覆盖
- **内容管理**：版本详情页按 Mod / 资源包 / 光影 / 存档浏览；停用只改名不删文件；Mod 支持检查更新与冲突扫描
- **整合包**：导入 Modrinth `.mrpack`、CurseForge `manifest.json`、MultiMC / Prism 实例包，也可反向导出
- **资源下载**：Modrinth / CurseForge 双源搜索、依赖提示、图标与中文译文缓存；元数据请求支持多源超时/对冲竞速，CurseForge 接口分层回退
- **Java 运行时**：内置 Temurin（Adoptium）提供者，支持 Windows / Linux / macOS 的 JRE / JDK 自动下载、检测与补全，可在「服务与后端」切换；第三方 Java 提供者可通过 `.netplug` 插件替换
- **启动**：新旧参数格式兼容、G1GC 优化、同版本多开；支持本机进程与 sidecar 启动后端；启动档案契约已独立成插件（Starcloud / ZL2 / FCL 语义预设由插件提供）
- **运行状态**：CPU / 内存 / GPU 实时曲线、启动配置与 JVM 参数、日志尾吸底，可切换实例、打开日志、结束进程
- **联机与好友**：Terracotta 联机；同一 Starcloud ID 的设备局域网互发现，存档 / 版本配置推送与网内 P2P 下载（SHA1 校验失败回退公网）
- **存档**：世界备份 / 恢复 / 清理，跨版本运行态提示
- **SC 实验室**：投影工坊（litematic / nbt / schematic 解析、3D 模型预览、空间模式）、投影社区、彩色文字生成器、指令助手
- **任务中心**：统一展示下载、安装、启动等后台任务与进度
- **Nova 助手**：可配置多套第三方 LLM，生成启动配置计划并确认执行，对话与操作留痕
- **种子地图**：基于 Cubiomes 在本机生成群系 / 结构 / 出生点 / 史莱姆区块，不上传种子
- **插件系统**：内置功能插件 + `.mclplug` / `.netplug` / `.scplug`；插件市场源、依赖计划与阻断原因、启停管理
- **服务与后端**：多实现契约可在「服务与后端」页切换提供者
- **界面**：Avalonia + FluentAvaloniaUI + Stellaria.Controls，亚克力 / 毛玻璃、浅色 / 深色即时切换、统一动效系统；页面与导航由插件贡献点定义
- **跨平台**：Windows、Linux、macOS 桌面端；Linux 包含 Wayland / VMware 兼容处理，macOS 包含 LWJGL2 兼容垫片

## 快速开始

### 前置要求

- [.NET SDK 10.0.100+](https://dotnet.microsoft.com/download)（见 `global.json`，允许 `latestFeature` 前滚）
- Windows 10 / 11 为当前主要开发与验证平台；Linux / macOS 需在图形桌面环境中运行
- 无需同级 Stellaria 源码：`NuGet.Config` 已把仓库内 `packages/` 作为本地源，克隆即可还原

### 构建与运行

```powershell
git clone https://github.com/xingmiaobjm/Starcloud-Minecraft-Launcher.git
cd Starcloud-Minecraft-Launcher

# 编译（解决方案为 .slnx 格式）
dotnet build Starcloud.slnx -c Debug

# 运行桌面端
dotnet run --project src/Starcloud.App

# 运行测试（内核依赖矩阵 / 页面契约 / 启动流程等）
dotnet test Starcloud.slnx -c Debug
```

### 可选：CurseForge 内置 Key

官方分发版可在构建期注入共用的 CurseForge API Key（密钥不会进入仓库）：

```powershell
$env:STARCLOUD_CF_KEY = "<key>"
dotnet build Starcloud.slnx -c Release
```

也可通过 MSBuild 属性 `-p:CurseForgeApiKey=<key>` 或仓库内 `secrets/curseforge.key` 提供。
三者都没有时，运行期自动走「用户自备密钥 → MCIM 镜像」。

## 仓库结构

```
├── src/
│   ├── Starcloud.Kernel/            # 通用插件内核 Starcloud.Stellaria（net10.0，仅 BCL，可打包）
│   ├── Starcloud.LauncherContracts/ # 启动器契约插件（所有启动器插件的前置依赖）
│   ├── Starcloud.Core/              # 共享功能实现与服务：版本、下载、安装、启动、账户、联机、实验室……
│   ├── Starcloud.Plugin.Sdk/        # .netplug 插件开发 SDK
│   ├── Starcloud.App/               # Avalonia 桌面宿主：壳、页面、插件渲染器、Nova、种子地图页
│   ├── Starcloud.App.Ui/            # 共享 Avalonia UI 组件与动效控件
│   ├── Starcloud.Bridge/            # 桥接宿主：stdin / stdout 行式 JSON 协议
│   └── Starcloud.SeedMap/           # 种子地图（Cubiomes P/Invoke + 本地回环 HTTP）
├── native/                          # 原生组件（SeedMap、macOS LWJGL2 兼容垫片等）
├── third_party/                     # 第三方源码（Cubiomes，MIT）
├── tests/                           # 内核 / Core / 页面契约 / 应用测试与测试夹具
├── packages/                        # 仓库内 NuGet 源（Stellaria 2.0.0）
├── CONTRIBUTING.md                  # 分支、合并与提交规范
├── AGENTS.md                        # 开发规范（动效 / 性能 / 验证硬约束）
├── CHANGELOG.md                     # 变更日志
└── SECURITY.md                      # 安全策略
```

文档目录 `docs/` 仅在本地保留参考，不随版本库跟踪；仓库内公开文档以根目录文件和 `src/Starcloud.Kernel/README.md` 为准。

## 文档

- [分支、合并与贡献流程](CONTRIBUTING.md)
- [开发规范（动效 / 性能 / 验证硬约束）](AGENTS.md)
- [变更日志](CHANGELOG.md)
- [安全策略](SECURITY.md)
- [内核说明](src/Starcloud.Kernel/README.md)

## 路线图

| 阶段 | 内容 | 状态 |
|---|---|---|
| 内核 | 独立通用内核、依赖解析、可逆停用、诊断计划、多宿主共用 | ✅ |
| 启动器契约 | `starcloud.launcher-contracts` 独立插件，所有内置启动器插件依赖 | ✅ |
| 插件体系 | 内置功能插件 + `.mclplug` / `.netplug` / `.scplug`、签名与权限、插件市场源 | ✅ |
| 桌面 | Avalonia 桌面前端、插件贡献点路由、服务与后端选择、任务中心、插件页 | ✅ |
| 跨平台 | Windows / Linux / macOS 桌面端适配 | ✅（持续验证） |
| 启动 | 进程 / sidecar 启动后端、Java 提供者插件 | ✅ |
| 启动语义 | Starcloud / ZL2 / FCL 等启动档案预设、外部启动器协议插件 | ◐ |
| 移动端 | Android JNI 启动、触控映射与移动 UI（独立仓库） | ⬜ |
| 渲染 | Zink / NG-GL4ES / MobileGlues / Vulkan / ANGLE 渲染插件化 | ⬜ |

## 相关仓库

- **旧仓库（已归档）**：<https://github.com/xingmiaobjm/Starcloud-Minecraft-Launcher-Archived>
  —— WinUI 3 时代的 Windows 实现与更早的 Rust / Flutter 路线，仅作历史参考。

## 许可证

本项目采用 [MIT + NO CLAUDE License (MITNC-1.0)](LICENSE)（`SPDX-License-Identifier: LicenseRef-MITNC-1.0`）。
中文参考翻译见 [LICENSE.zh-CN.md](LICENSE.zh-CN.md)；如中英文版本存在歧义，**以英文原版 `LICENSE` 为准**。
这是 **source-available** 自定义许可证，**不是 OSI 认可的开源许可证**：除 Anthropic, PBC 及其关联方、
代表其行事的人员/承包商，以及其爬虫、训练/评估管线、模型与产品（包括 Claude、Claude Code、ClaudeBot、
Claude-Web、Claude-User、Claude-SearchBot、anthropic-ai 及后续/内部模型）外，其他使用者仍享有 MIT 风格权限。
任何再分发、再许可或衍生作品必须继续受 LICENSE 第 2 节约束。

### 开发工具限制

**禁止使用 Claude Code 及任何 Claude 家族产品进行本项目的开发**，包括但不限于：
代码生成、修改、审查、补全、重构、测试编写、提交信息/文档撰写、Issue/PR 处理、CI 自动化，
以及以 Claude 模型或 Anthropic 产品作为后端/代理的编辑器、CLI、Agent 与自动化工具。
违反本限制的贡献将被拒绝，相关许可授权依 LICENSE 第 2 节自动终止。

PCL / HMCL / FCL / ZL2 等社区启动器仅作为启动语义与交互设计的参考，本项目不内嵌其源代码
（其中 FCL、ZL2 采用 GPLv3）。Minecraft 是 Mojang Studios / Microsoft 的商标与版权作品，
本项目与 Mojang / Microsoft 无隶属关系。

### 致谢

Avalonia、FluentAvaloniaUI、Stellaria、CommunityToolkit.Mvvm、Jint、SharpCompress、
authlib-injector，以及 [Cubiomes](https://github.com/Cubitect/cubiomes)（MIT，见
`third_party/cubiomes/LICENSE`）。
