# Starcloud Minecraft Launcher

**下一代 Minecraft Java 版启动器**：由星云创新（Nebula Innovation）主导开发，以高定制化体验与平台服务为核心。

桌面界面基于 **Avalonia 12 + Stellaria.Controls**，启动逻辑收敛为「**一个内核、万物皆插件**」——
桌面、Bridge、安卓端共用同一套插件内核；启动后端、渲染器与输入映射都由契约定义，
能力可以组合、停用与诊断（启动后端已切换，渲染器 / 转译器插件化进行中）。

> **项目状态：早期开发（0.4.0-beta.x）**
> 内核重构与跨平台适配仍在进行，插件 API、启动契约与数据格式可能调整。
> 旧版 WinUI 3 实现已归档：[Starcloud-Minecraft-Launcher-Archived](https://github.com/xingmiaobjm/Starcloud-Minecraft-Launcher-Archived)。

## 一个内核，万物皆插件

```
Starcloud.App        Starcloud.Bridge       安卓宿主（独立仓库）
      \                    |                      /
       └────────── Starcloud.Core ──────────────┘
                      │  功能实现 / 服务
                      ▼
               Starcloud.Kernel
         最小内核 · 无平台依赖 · 可打包
```

`Starcloud.Kernel`（`net10.0`，只依赖 BCL）只做六件事：

1. 插件描述与校验（Id / Version / ApiVersion / Kind / Platforms / Permissions）
2. 依赖解析：`provides`、`requires`、`depends`、`optional`、`conflicts`、`replaces`
3. 激活器：拓扑激活、懒激活、失败隔离、可逆停用
4. 服务注册与契约查询（多提供者时按用户选择 / 优先级裁决）
5. 贡献点注册与事件总线（页面、导航、面板、卡片……）
6. 诊断计划：插件表、依赖图、激活顺序、缺失与冲突原因

版本区间支持 `*` `^` `~` `>=` `>` `<=` `<`；循环依赖直接报出环路径；
同一输入永远得到同一份激活计划。下载、版本、启动、渲染、账户等功能**不在内核里**，
而是由插件提供（`Starcloud.Core` 承载共享实现）；外部 `.mclplug` / `.scplug` 通过适配器成为一等插件。

### 插件信任与执行权限

内核不设「内置插件」特权等级。随启动器分发和用户自行安装的插件，使用同一套描述、依赖与权限规则。

权限按签名状态区分：

- 通过星云创新（Nebula Innovation）签名校验的插件，可以获得最高执行权限。
- 未签名或使用未知密钥的插件按第三方未验证处理，只能申请白名单内的能力，并由用户授权。
- 签名与包内容不一致的插件拒绝安装和加载。

2.0 插件的签名保存在 `integrity.json`，覆盖整包摘要；包内文件被修改后签名即失效。

## 功能

- **版本管理**：Mojang 官方清单本地缓存；原版一键安装（客户端 jar / 库 / 资源 / natives，全程 SHA1 校验）
- **ModLoader**：Fabric / Quilt（profile 合并、`inheritsFrom` 继承链）、Forge / NeoForge（官方安装器）
- **版本隔离**：默认隔离 mods / 存档 / 配置 / 资源包 / 光影，可按版本覆盖
- **内容管理**：版本详情页按 Mod / 资源包 / 光影 / 存档浏览，拖入即安装；停用只改名不删文件；Mod 支持检查更新与冲突扫描
- **整合包**：导入 Modrinth `.mrpack`、CurseForge `manifest.json`、MultiMC / Prism 实例包，也可反向导出
- **资源下载**：Modrinth / CurseForge 双源搜索、依赖提示、图标与中文译文缓存；CurseForge 接口分层回退（官方 API → MCIM → curse.tools），密钥构建期注入、不入库
- **账户**：微软设备码登录（OAuth 2.0 device code → XBL → XSTS → Minecraft），以及 authlib-injector / Yggdrasil 第三方登录
- **启动**：新旧参数格式兼容、G1GC 优化、Java 自动检测与补全、防双开；启动档案契约已就位（Starcloud / ZL2 / FCL 语义预设由插件提供，实现进行中）
- **运行状态**：CPU / 内存 / GPU 实时曲线、启动配置与 JVM 参数、日志尾吸底，可结束 / 重启 / 复制启动命令
- **联机与好友**：内置房间与 Terracotta 联机；同一 Starcloud ID 的设备局域网互发现，存档 / 版本配置推送与网内 P2P 下载（SHA1 校验失败回退公网）
- **存档**：世界备份 / 恢复 / 清理，跨版本运行态提示
- **SC 实验室**：投影工坊（litematic / nbt / schematic 解析、3D 模型预览、空间模式）、投影社区、彩色文字生成器、指令助手
- **Nova 助手**：可配置多套第三方 LLM，生成启动配置计划并确认执行，对话与操作留痕
- **种子地图**：基于 Cubiomes 在本机生成群系 / 结构 / 出生点 / 史莱姆区块，不上传种子
- **插件系统**：`.mclplug`（Jint JS 沙箱 / Python 子进程，权限白名单）与 `.scplug`；声明式 UI 由宿主渲染为原生控件
- **服务与后端**：多实现契约可在「服务与后端」页切换提供者；插件页可查看依赖计划与阻断原因
- **界面**：Avalonia + FluentAvalonia + Stellaria.Controls，亚克力 / 毛玻璃、浅色 / 深色即时切换、统一动效系统；页面与导航由插件贡献点定义

## 快速开始

### 前置要求

- [.NET SDK 10.0.100+](https://dotnet.microsoft.com/download)（见 `global.json`，允许 `latestFeature` 前滚）
- **Windows 10 / 11**（当前主要开发与验证平台；macOS / Linux 适配进行中）
- 无需同级 Stellaria 源码：`NuGet.Config` 已把仓库内 `packages/` 作为本地源，克隆即可还原

### 构建与运行

```powershell
git clone https://github.com/xingmiaobjm/Starcloud-Minecraft-Launcher.git
cd Starcloud-Minecraft-Launcher

# 编译（解决方案为 .slnx 格式）
dotnet build Starcloud.slnx -c Debug

# 运行桌面端
dotnet run --project src/Starcloud.App

# 运行测试（内核依赖矩阵 / 页面契约 / 启动流程）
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
│   ├── Starcloud.Kernel/   # 最小插件内核：描述 / 依赖解析 / 激活 / 服务 / 贡献点 / 诊断（可打包）
│   ├── Starcloud.Core/     # 功能实现与服务：版本、下载、安装、启动、账户、联机、实验室…
│   ├── Starcloud.App/      # Avalonia 桌面宿主：壳、页面、插件渲染器、Nova、种子地图页
│   ├── Starcloud.Bridge/   # 桥接宿主：stdin / stdout 行式 JSON 协议
│   └── Starcloud.SeedMap/  # 种子地图（Cubiomes P/Invoke + 本地回环 HTTP）
├── native/                 # 原生组件（seedmap 等）
├── third_party/            # 第三方源码（Cubiomes，MIT）
├── tests/                  # 内核 / Core / 页面契约 / 应用测试
├── docs/                   # 架构、契约、迁移状态、插件规范、加载器兼容、种子地图
└── packages/               # 仓库内 NuGet 源（Stellaria 2.0.0）
```

安卓端在独立仓库开发，通过 `Starcloud.Kernel` 与本仓库共用同一套插件模型与依赖解析。

## 文档

- [契约规范（契约倒逼实现）](docs/architecture/CONTRACTS.md)
- [万物皆插件 · 迁移状态](docs/KERNEL-MIGRATION-STATUS.md)
- [插件开发规范](docs/plugin-spec.md)
- [重构清单与边界](docs/architecture/REFACTOR-INVENTORY.md)
- [加载器兼容说明](docs/LOADER-COMPAT.md)
- [种子地图](docs/SEEDMAP.md)

## 路线图

| 阶段 | 内容 | 状态 |
|---|---|---|
| 内核 | 独立工程、依赖解析、可逆停用、诊断计划、三宿主共用 | ✅ |
| 桌面 | 路由由插件定义、声明式视图渲染器、服务与后端选择页 | ✅ |
| 宿主 | 外部 `.mclplug` / `.scplug` 适配器、`host.desktop` / `host.android` | ✅ |
| 启动 | 启动后端契约 + `launch.process`、启动档案契约、`input.android` | ✅ |
| 收口 | 贡献点运行时消费、Bridge `launch.start` 走内核 | ◐ |
| 启动内核 | `launch.android.jni`、PCL / HMCL / FCL / ZL2 语义插件与外部协议 | ⬜ |
| 渲染 | Zink / NG-GL4ES / MobileGlues / Vulkan / ANGLE 渲染与转译插件化 | ⬜ |
| 跨平台 | macOS / Linux / 鸿蒙 PC 桌面宿主 | ⬜ |

## 相关仓库

- **旧仓库（已归档）**：<https://github.com/xingmiaobjm/Starcloud-Minecraft-Launcher-Archived>
  —— WinUI 3 时代的 Windows 实现与更早的 Rust / Flutter 路线，仅作历史参考。

## 许可证

本项目采用 [MIT 许可证](https://github.com/xingmiaobjm/Starcloud-Minecraft-Launcher/blob/main/LICENSE)。

PCL / HMCL / FCL / ZL2 等社区启动器仅作为启动语义与交互设计的参考，本项目不内嵌其源代码
（其中 FCL、ZL2 采用 GPLv3）。Minecraft 是 Mojang Studios / Microsoft 的商标与版权作品，
本项目与 Mojang / Microsoft 无隶属关系。

### 致谢

Avalonia、FluentAvaloniaUI、Stellaria、CommunityToolkit.Mvvm、Jint、SharpCompress、
authlib-injector，以及 [Cubiomes](https://github.com/Cubitect/cubiomes)（MIT，见
`third_party/cubiomes/LICENSE`）。
