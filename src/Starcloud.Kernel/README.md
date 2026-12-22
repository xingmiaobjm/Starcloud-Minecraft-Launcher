# Starcloud.Stellaria

> Starcloud.Stellaria（群星框架）的最小插件内核：插件描述、依赖解析、服务注册、贡献点、事件总线。
> `net10.0`，只依赖 BCL，无平台依赖。

## 它做什么

| 能力 | 位置 |
|---|---|
| 插件描述与校验（Id / Version / ApiVersion / Kind / Platforms / Provides / Requires / Depends / Optional / Conflicts / Replaces / Permissions / Trust） | `PluginModel.cs` |
| 依赖解析（版本区间、能力提供者、循环检测、确定性排序） | `DependencyResolver.cs` / `PluginVersionRange.cs` |
| 激活器（拓扑激活、懒激活、失败隔离、可逆停用） | `Kernel.cs` |
| 服务注册与契约查询 | `ServiceRegistry.cs` |
| 贡献点与事件总线 | `ContributionRegistry.cs` / `EventBus.cs` |
| 信任裁决与能力门控 | `PluginTrust.cs` / `PluginCapabilityGate.cs` |
| 计划报告（诊断 / 插件页） | `KernelPlanReport.cs` |

## 快速开始

```csharp
var kernel = new KernelHost(new KernelOptions
{
    DataRoot = "/path/to/data",
    Platform = "windows-x64",
    Log = (category, message) => Console.WriteLine($"[{category}] {message}"),
});

kernel.Register(new PluginDescriptor
{
    Id = "sample.plugin",
    Name = "示例插件",
    Provides = [typeof(IGreeting)],
}, _ => new GreetingPlugin());

await kernel.StartAsync();
var greeting = kernel.Get<IGreeting>();
```

## 信任模型

内核**不设「内置插件」特权等级**：随包分发和用户安装的插件使用同一套描述、依赖与权限规则。

- 通过星云创新（Nebula Innovation）签名校验的插件：可获得最高执行权限；
- 未签名 / 未知密钥：按第三方未验证处理，只能申请白名单内的能力；
- 签名与包内容不一致：拒绝加载。

签名校验由宿主负责；内核只接收 `PluginTrust` 裁决结果，不接触私钥。

## 目标框架

`net10.0`，无平台依赖。桌面、Bridge、安卓宿主共用同一份内核。

## 许可证

[MIT + NO CLAUDE License (MITNC-1.0)](https://github.com/xingmiaobjm/Starcloud-Minecraft-Launcher/blob/main/LICENSE) © 2026 星云创新

> `SPDX-License-Identifier: LicenseRef-MITNC-1.0`。source-available，非 OSI 开源；禁止 Anthropic / Claude 家族使用，禁止使用 Claude Code 及 Claude 家族产品开发本项目。
