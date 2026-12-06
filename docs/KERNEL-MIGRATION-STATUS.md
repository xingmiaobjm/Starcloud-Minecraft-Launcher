# 万物皆插件 · 迁移状态（2026-12-07）

> 目标：一个最小内核（`Starcloud.Kernel`）由桌面、Bridge、安卓共用；全部能力是插件，
> 依赖关系由内核解析；启动后端、渲染器/转译器可替换（PCL/HMCL/FCL/ZL2 走同一契约）。

## 1. 内核边界（已完成）

`src/Starcloud.Kernel`（net10.0、零平台依赖、IsPackable，PackageId `Starcloud.Kernel`）：

| 能力 | 位置 |
|---|---|
| 插件描述（Id/Version/ApiVersion/Kind/Platforms/Provides/Requires/Optional/Depends/Conflicts/Replaces/Permissions） | `PluginModel.cs` |
| 平台匹配 | `PluginPlatforms.cs` |
| 依赖解析（计划/阻断/循环/确定性顺序） | `DependencyResolver.cs` |
| 版本区间（`* ^ ~ >= > <= <`） | `PluginVersionRange.cs` |
| 激活器（拓扑/懒激活/失败隔离/可逆停用） | `Kernel.cs` |
| 服务注册 + 契约查询 | `ServiceRegistry.cs` |
| 贡献点 / 事件总线 | `ContributionRegistry.cs` / `EventBus.cs` |
| 计划报告（诊断/插件页） | `KernelPlanReport.cs` |
| 输入契约（FCL 键位模块化） | `Contracts/IInputMapping.cs` |

内核日志通过 `KernelOptions.Log` 注入，不依赖 `Starcloud.Core`。

## 2. 能力矩阵

| 条目 | 状态 | 证据 |
|---|---|---|
| 内核独立工程、三个宿主共用 | ✅ | `Starcloud.slnx` 引用；`Mobile.Kernel.csproj` 引用同一工程；`Mobile.Kernel.Tests` 164 |
| 依赖解析（depends/requires/optional/conflicts/replaces/循环/排序） | ✅ | `DependencyResolverTests` 8 项；Core 1253 |
| 平台声明与过滤 | ✅ | `PluginPlatformTests`、`HostPluginTests` |
| 宿主能力 `host.desktop` | ✅ | `BuiltinHostPlugin` + 测试（Host 先激活、安卓拒绝登记） |
| 宿主能力 `host.android` | ✅ | `MobileHostPlugin`（文件/Intent），构建通过 |
| 启动后端契约 + `launch.process` | ✅ | `ILaunchContracts`、`BuiltinLaunchProcessPlugin`、`LaunchRequestMapper` + 测试；协调器优先走内核后端并保留兜底 |
| 外壳路由由插件定义 | ✅ | `BuiltinShellPlugin.PageDefinitions`；`MainWindow` 不再写路由字面量；App.Tests 286 |
| 声明式视图渲染器 | ✅ | `PluginViewRenderer`（14 种节点）+ headless 测试；插件页可打开声明式面板 |
| 依赖计划可见 | ✅ | 插件页「依赖计划」展开区；`PluginsPageScope` 14 |
| 服务与后端选择页 | ✅ | `ServicesPage`（多实现契约切换，`SetProvider`） |
| FCL 键位模块 `input.android` | ✅ | `MobileInputPlugin`；真机日志 `mobile-kernel: initialized`、layout 13 keys |
| 外部插件进内核（.mclplug/.scplug → descriptor） | ✅ | `ExternalPluginAdapters` + `ManifestPluginAdapter`；`ExternalPluginAdapterTests` |
| 贡献点被桌面壳运行时消费（slots/homecards/overlay） | ◐ | 路由已由插件定义；运行时 `ContributionRegistry` 消费仍未接完 |
| Bridge 共用内核 | ◐ | 已用 `KernelComposition` 建内核并支持 `kernel.plan`/`kernel.providers`（本地实测 12 插件）；`launch.start` 仍走自建流程 |
| 安卓启动后端 `launch.android.jni` | ⬜ | 仍由 `AndroidJvmLauncher` 直接启动 |
| 渲染器/转译器插件（zink/gl4es/mobileglues/vulkan） | ⬜ | 仍硬编码在 `RuntimeSelector`/`LaunchSpecBuilder` |
| PCL/HMCL/FCL/ZL2 内核插件 + 外部协议 | ⬜ | 契约已就位，实现待做 |

## 3. 提交记录

桌面 `Starcloud`：
`b09577e` 内核独立 · `dac2340` 依赖语义 · `58b607c` 依赖解析 · `58ffc57` host.desktop ·
`3eb72b3` 计划 API/报告 · `824bb4b` 路由来自插件 · `511fe86` 插件页计划 ·
`954ffe1` 视图渲染器 · `c963045` 插件面板 · `f3931f6` 启动后端契约/插件 ·
`048d89c` 服务与后端页 · `897757c` 输入契约

移动 `Starcloud-Mobile`：
`2dce929` 键盘/虚拟按键/JIT 文档 · `af1c252` 单一手势流 · `3471b27` 锁定态相对鼠标 ·
`380d870` 引用共用内核 · `9a875ff` input.android 模块 · `7014916` host.android

## 4. 验证

| 命令 | 结果 |
|---|---|
| `dotnet test tests/Starcloud.Core.Tests` | 1253 通过 |
| `dotnet test tests/Starcloud.App.Tests` | 286 通过（9 跳过） |
| `dotnet test tests/AppServicesKernelScope.Tests` | 13 通过 |
| `dotnet test tests/PluginsPageScope.Tests` | 14 通过 |
| `dotnet test tests/Starcloud.Mobile.Kernel.Tests` | 164 通过 |
| `dotnet build src/Starcloud.App` / `src/Starcloud.Mobile.Host` | 成功 |

真机（ELS-AN00 / Android 12）：

- JIT 开启下 MC 1.20.1 进主菜单；`mobile-kernel: initialized (android-arm64)`；
- `game-input: layout 13 keys (version=1.20.1)`（由 IInputMapping 提供，无 fallback）；
- 虚拟按键 `pad jump down/up`、空白拖动 `look-down`、短按 `click 0` 正常；
- 键盘 F2 截图生成（键位通到游戏）。

## 5. 未完成与风险

1. **鼠标按键不生效**（键盘/光标已通；桥槽位探针显示 inputReady=1、mouse 回调非空）。
   下一步：在游戏 JVM 内注册诊断回调，确认回调是否被调用 / window 句柄是否匹配。
2. 桌面壳仍以"插件定义"生成路由，`ContributionRegistry` 的运行时增删（外部插件动态加导航）未接。
3. `PluginViewRenderer` 只接到插件页的面板；slot/homecard/version section 尚未挂。
4. Bridge 未共用内核；`launch.start` 仍是自己的实现。
5. 安卓启动仍是 `AndroidJvmLauncher` 直连；`launch.android.jni` 插件待抽出。
6. 渲染器/转译器仍是枚举 + 硬编码 env；契约与插件实现待做（迁移时需逐字节对齐现网可用配置）。
7. `.mclplug`/`.scplug` 适配器待做（统一为一等内核插件）。

## 6. 鼠标按键排查进展（2026-12-07）

已确认（C 代理探针，`<data>/input-probe-swap`）：

```
[probe] mouse cb win=0x759ab2d780 b=0 a=1 m=0   ← 按下确实派发到回调
[probe] cursor cb win=0x759ab2d780 x=1239.0 y=522.0
```
- window 与光标回调一致（0x759ab2d780），坐标正确；`inputReady=1`。
- 回调指针位于 `liblwjgl.so`（LWJGL 回调 stub），不是桥自己的代码。
- `useInputStackQueue(true)`（stack=0→1）不改变现象；键盘（F2 截图）两种模式都正常。
- 用 C 代理**转发**原回调时光标 hover 消失 → 说明从 ART 线程直接调用 LWJGL stub
  不会真正进入 Java（跨 VM 的 JNIEnv/线程状态问题），这也解释了"按下被吞"。
- 另测：`useInputStackQueue(true)` 不改变现象（键盘仍通、鼠标仍无效，hover 也丢）；
  代理里把 window 换成 0 再调一次同样无效。

**对照实验（决定性）**：同一台设备上 **Zalith 2.9.2 的 1.20.1 点击有效**
（点“单人游戏”进入创建世界界面），且我们与 Zalith 使用**同一份** libpojavexec
（md5 相同）、**同一份** lwjgl-3.3.3-merged-modules.jar（md5 相同），
点击都走 `nativeSendMouseButton(button, pressed?1:0, mods)`。差异只剩调用线程/宿主：
Zalith 的输入来自纯 Java Activity，我们的来自 Mono UI 线程。

已实现（默认关闭）：`ScBridgeInit.setAsyncInput(true)` 把输入 native 调用投递到
独立 Java HandlerThread；GameActivity 由 `<data>/input-java-pump` 开启。
设备 USB 断开（adb offline），该路径待真机验证。
