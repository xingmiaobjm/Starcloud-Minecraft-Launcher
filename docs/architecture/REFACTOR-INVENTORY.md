# SCML 架构收口问题清单

> 状态：执行基线（2026-11-15），最近更新（2026-11-16）  
> 目标：契约倒逼实现、UI 去单例、核心链路可替换可测试；不改 UI 视觉。

## 当前状态（2026-11-16）

已完成：

| 项 | 结果 |
|---|---|
| `AppServices.State` | 已移除；UI 状态移入 `LauncherUi`，`AppServices` 不再引用 ViewModel |
| 快照/设置/版本 CRUD/启动/初始化/头像 | 已由 `LauncherViewModel` 经契约注入 |
| 内容下载窗口 | 只依赖 `IContentDownloadSession` / `IContentDownloadSessionFactory` / `IContentDownloadHost` |
| 账户工作区 | 持久化逻辑移入 `AppAccountWorkspaceService`；页面/VM 只依赖 `IAccountWorkspaceService` |
| `AppServices` 数据层 | 磁盘 gate、设置原子写、JSON 校验移入 `AppDataStore` |
| `MrPackFlow` | 统一走 `IVersionInstallCoordinator`，删除重复加载器分支 |
| 版本详情 | 文件校验/profile 读写走 `IVersionManagementService` |
| Kernel | 失败激活清理、`AsyncLocal` 归属、依赖拓扑停止、`ProviderOf` 优先级、异步 `Get/TryGet/GetAll`、`Depends` 版本范围 |
| HITL | Bridge 计划走 `ExecuteConfirmedAsync`；工具有 TTL 与审计；插件宿主只读；Auto/Full 显式确认；自动执行写审计 |
| 令牌保护 | Windows 用 DPAPI；其它平台用 AES-GCM + 用户级密钥文件（Unix 0600），旧 `plain:` 可迁移 |
| 打开目录/链接 | 统一走 `PlatformShell`（Windows 资源管理器 / macOS open / Linux xdg-open） |
| 设置页 | 只依赖 `ISettingsStore` / `IJavaRuntimeService` / `ISettingsEffects` |
| Shell 账户头像 | 只依赖 `IAccountWorkspaceService` |
| 版本详情页 | 只依赖 `IVersionDetailServices`；Java 扫描经 `IJavaRuntimeService`（含 `officialRuntimeDir`） |
| 版本行重命名/复制 | 收进 `IVersionManagementService`（`Capture/ApplyLocalVersionOperationAsync`），控件走 `LauncherUi.VersionManagement` |
| 下载页 | 只依赖 `IDownloadBrowserServices`（`IVersionCatalog` 增 `LastLoadFromCache`；新增 `IContentSearchService`、`IModpackImportService`） |
| 存档库 | 只依赖 `ISavesLibraryServices`（设置 + 操作工厂 + 刷新门） |
| 迁移备份 | 删除 `XAML_BACKUP_WINUI3/` 与 `*.winui3.backup`（git 历史保留；`**\*.xaml` 通配不再把旧 XAML 打进资源） |
| Nova 页 / 好友页 | 只依赖 `INovaPageServices` / `IFriendsServices`（Starcloud 会话复用 `IAccountWorkspaceService`） |
| 运行状态 / 实验室 / 工具箱 / 投影管理 | 只依赖 `IRunningStatusServices` / `ILabServices` / `IToolboxWindowServices` / `ISettingsStore`；`ProjectionPageWorkspace` 勘察确认零直连 |
| 初始化编排 | 已拆出 `AppBootstrap`（数据校验加载 → 内核图 → 具体服务 → 插件运行时 + 幂等关闭/失败回滚）；服务图属性改 internal set 由 bootstrap 填充 |
| 测试反射 | `_diskGate`/`Settings`/`_installed`/`ApplyFilters` 反射清零（`AppDataStore.Data/Gate` seam + 契约 fake）；仅 KernelScope 两条「未初始化可销毁实例」Activator 按语义保留 |
| CI | Windows 全量测试 + macOS/Linux 构建/Core 测试（`.github/workflows/ci.yml`） |
| 测试 | App/Core/KernelScope/Plugins/NovaSettings 全部通过；内容/账户/下载页/存档库/Nova/Shell 页新增契约 fake |

仍未完成（按优先级）：

| 项 | 现状 |
|---|---|
| 页面组合 | 每个页面/VM 仅剩默认构造一处 `new XxxServices(AppServices.Instance)`（组合根职责）；`MainWindow` 无参页面构造未改 |
| 组合入口 | `MrPackFlow.PickAndImportAsync` 内部取 `AppServices.Instance`；`ContentDownloadDialog` 两个默认构造为组合入口 |
| `LauncherUi.State` | 页面保留导航/忙碌/错误上报等纯 UI 状态读取（`ILauncherReadModel` 待补） |
| 跨平台 | 录屏/静默更新/系统输入仅在 Windows 可用；macOS/Linux 真机未验证 |
| 测试反射残留 | 少量页面私有成员反射（VersionDetail/MainWindow/LocalVersionRow 内部测试）按测试白名单保留 |
| 独立契约 | `IGameSession`/`IPreflightService` 待补（会话观测暂由 `IRunningStatusServices` 包装共享 monitor，预检暂在 `IVersionManagementService`） |

---

## P0：结构性阻塞

| # | 问题 | 位置 | 影响 |
|---|---|---|---|
| P0-1 | `AppServices` 同时是组合根、磁盘串行、设置、快照、版本 CRUD、JSON 校验、UI 状态持有者 | `src/Starcloud.App/Services/AppServices*.cs` | 无法独立测试；初始化顺序与 UI 生命周期耦合 |
| P0-2 | `AppServices.State` 暴露 `LauncherViewModel`，服务图反向依赖 UI | `AppServices.cs:28`，`MainWindow*.cs`、`HomePage`、`VersionsPage`、`LocalVersionRow`、`VersionDetailPage`、`SavesLibraryViewModel`、`DownloadBrowserViewModel` | 服务层与 Avalonia 绑定，无法跨宿主复用 |
| P0-3 | 65 处 `AppServices.Instance` 直连 | `src/Starcloud.App` 26 个文件 | 无 seam、无法 mock、全局状态污染测试 |
| P0-4 | `MrPackFlow` 维护第二套安装管线 | `Views/Shared/MrPackFlow.cs:90-154` | 与 `IVersionInstallCoordinator` 行为漂移 |
| P0-5 | 测试项目依赖 HintPath/源码复制，干净构建顺序脆弱 | `tests/AppServicesKernelScope.Tests/*.csproj`、`PluginsPageScope.Tests`、`NovaSettings.Tests` | clean clone/Release/不同输出路径失败 |
| P0-6 | `NovaSettings.Tests` 的 `AppServices` stub 缺 `SettingsStore` | `tests/Starcloud.NovaSettings.Tests/NovaSettingsTestHost.cs:20-39` | 当前测试项目可能编译失败 |

## P1：契约与核心链路

| # | 问题 | 位置 |
|---|---|---|
| P1-1 | 已有契约多为 singleton facade，未注入 | `ISettingsStore`、`IVersionSnapshotService`、`IVersionManagementService`、`ILaunchCoordinator`、`ILoaderOptionCatalog`、`IVersionInstallCoordinator` |
| P1-2 | `ISettingsStore` 不是唯一写路径；多处 live `Settings.Save()` | `StarcloudAccountWorkspaceViewModel.cs:177,194`、`LaunchCoordinator.cs:99` |
| P1-3 | 设置事件仍直接订阅 `AppServices.SettingsChanged` | `MainWindow.xaml.cs:70,75`、`NovaPage.xaml.cs:54,69`、`SavesLibraryViewModel.cs:81,88` |
| P1-4 | 版本详情绕过 `IVersionManagementService`，`Check/Repair` 无契约 | `VersionDetailPage.xaml.cs:68,192,293,316,374`；`VersionDetailPage.AutoSave.cs:190` |
| P1-5 | rename/copy 不在版本契约内 | `AppServices.LocalVersionOperations.cs`、`LocalVersionRow.Operations.cs` |
| P1-6 | 账户工作区直接改 `AccountStore`/`Settings`/`State` | `StarcloudAccountWorkspaceViewModel.cs:115-218` |
| P1-7 | 内容下载系统全 concrete | `ContentDownloadDialogSession.cs`、`ContentDownloadDialog.xaml.cs` |
| P1-8 | 页面自行调用 `InitializeCoreAsync` | `MainWindow`、`VersionDetailPage`、`DownloadBrowserViewModel`、账户页、Friends、Nova、MrPack 等 |
| P1-9 | `ILoaderDetector` accessor 未使用；调用点走 `Kernel.Get` | `AppServices.Runtime.cs:17`；`AppServices.cs:142`；`ContentDownloadDialogSession.cs:40`；`NovaRuntime.cs:93,100` |
| P1-10 | `ILaunchCoordinator` 未注入，仍通过 `AppServices` 获取 | `LauncherViewModel.cs:63,353` |
| P1-11 | 启动前 `Check/Repair` 无独立契约 | `VersionDetailPage.xaml.cs:293,316` |
| P1-12 | Snapshot DTO 含 Avalonia `Bitmap`，无法下沉 Core | `LocalVersionItem.cs:5-7`；`LauncherSnapshot` |

## P2：Kernel / HITL / 跨平台

### Kernel

| # | 问题 | 位置 |
|---|---|---|
| P2-1 | 插件激活失败残留 services/contributions/subscriptions | `Kernel.cs:161-182` |
| P2-2 | `_activating` 是单字符串，嵌套懒激活 provider 归属错 | `Kernel.cs:157-160,180` |
| P2-3 | `Get<T>` 同步阻塞懒激活 | `Kernel.cs:218-228` |
| P2-4 | `TryGet/GetAll` 不懒激活，`ProviderOf` 忽略优先级 | `Kernel.cs:230-238` |
| P2-5 | 停止顺序按注册逆序，不按依赖拓扑 | `Kernel.cs:115-119` |
| P2-6 | `Depends` 版本范围不校验 | `Kernel.cs:134-152` |
| P2-7 | `AddBuiltin` 绕过接口规则、provider 归属错误 | `ServiceRegistry.cs:62-66` |
| P2-8 | Shell contributions 注册了但 MainWindow 不消费 | `BuiltinShellPlugin.cs`、`MainWindow.xaml.cs:49-66` |

### HITL

| # | 问题 | 位置 |
|---|---|---|
| P2-9 | Bridge 执行计划绕过 `NovaActionLog`，用 `CancellationToken.None` | `Bridge/Program.cs:1383-1390` |
| P2-10 | 插件 `Tool()` 可直接执行写工具 | `PluginApis.cs:151-157,422-426,603-612` |
| P2-11 | `CanAutoRun` 自动执行不写审计 | `NovaAgentLoop.cs:118-128` |
| P2-12 | 审计只到 plan 级，无逐 step | `NovaPermissions.cs:174-202` |
| P2-13 | `NovaPermissionStore.SetLevelAsync` 可无确认升 Full | `NovaPermissions.cs:76-100` |
| P2-14 | App 权限 UI 被禁用；权限/审计无 UI 展示 | `NovaPage.xaml:81,94,100-101`；`NovaPage.xaml.cs:399-424` |

### 跨平台

| # | 问题 | 位置 |
|---|---|---|
| P2-15 | Nova 鼠标/键盘/窗口控制无 OS guard | `NovaSystemInput.cs:374-387,142-159,240-249` |
| P2-16 | 静默更新 Windows-only | `SelfUpdateService.cs:443-515` |
| P2-17 | 录屏/捕获 Windows-only 且未接线 | `Recording/MfInterop.cs`、`RecordingService.cs` |
| P2-18 | LinkProbes WinRT/注册表代码未接线/无 WINDOWS 符号 | `LinkProbes.cs:25-45` |
| P2-19 | DPAPI 非 Windows 降级 Base64，不是加密 | `MicrosoftTokenStore.cs:238-265`、`ExternalTokenStore.cs:99-117` |
| P2-20 | Core/App 无条件引用 Vortice | `Starcloud.Core.csproj:24-27`、`Starcloud.App.csproj:36-39` |
| P2-21 | 打开目录/文件实现不一致 | `LogsPage`、`LabPage`、`ProjectionManagerPage`、`LocalVersionRow`、`SavesPage` |
| P2-22 | WebView/透明窗口平台 fallback 未验证 | `ProjectionPreview.cs:101-129`、`ThemedDialog.cs`、`MsLoginWindow` |

---

## 契约矩阵

| 契约 | 消费者 | 实现 | 状态 |
|---|---|---|---|
| `ILoaderDetector` | AppServices snapshot、Nova、Content session | `SecondGenerationLoaderDetector` 插件 | 已有 |
| `ILoaderOptionCatalog` | DownloadPage | `LoaderOptionCatalog` 插件 | 已有 |
| `IVersionInstallCoordinator` | DownloadPage、DownloadBrowserViewModel | `VersionInstallCoordinator` 插件 | 已有 |
| `ILaunchCoordinator` | LauncherViewModel | `LaunchCoordinator`（App） | 已注入 |
| `ISettingsStore` | SettingsPage、LauncherViewModel、多页面 | `AppSettingsStore` | 已有；账户写入已统一，页面仍有直接订阅事件 |
| `IVersionSnapshotService` | LauncherViewModel | `AppVersionSnapshotService` | 已注入 |
| `IVersionManagementService` | LauncherViewModel、VersionDetailPage、LocalVersionRow | `AppVersionManagementService` | 已注入（含重命名/复制） |
| `IVersionDetailServices` | VersionDetailPage | `AppVersionDetailServices` | 已注入 |
| `IContentDownloadSession` / 工厂 / 宿主 | ContentDownloadDialog | `ContentDownloadDialogSession` + App 适配器 | 已注入 |
| `IDownloadBrowserServices`（含 `IContentSearchService`、`IModpackImportService`） | DownloadPage、DownloadBrowserViewModel | `AppDownloadBrowserServices` | 已注入 |
| `ISavesLibraryServices` | SavesLibraryViewModel | `AppSavesLibraryServices` | 已注入 |
| `IAccountWorkspaceService` | AccountsPage、AccountAddPage、AccountDetailPage、账户 VM、Shell 头像 | `AppAccountWorkspaceService` | 已注入；账户页有默认构造入口 |
| `IJavaRuntimeService` / `ISettingsEffects` | SettingsPage、VersionDetailPage | `AppJavaRuntimeService` / `AppSettingsEffects` | 已注入 |
| `IAppRuntime` | 页面初始化 | `AppRuntimeAdapter` | 已有；部分页面仍直接调用 |
| `IVersionCatalog` | DownloadBrowserViewModel（含 `LastLoadFromCache`） | `VersionCatalog` 插件 | 已注入 |
| `IDownloadEngine` | 无生产消费者 | `DownloadEngineAdapter` 插件 | 已有，未使用 |
| `IGameSession` | 无 | 无 | 待补 |
| `IPreflightService` | VersionDetailPage（经 IVersionManagementService） | 无独立契约 | 待补 |

---

## 执行阶段

1. **Phase 0**：文档 + `NovaSettings` stub + ProjectReference/HintPath 收口 + `global.json` + Bridge 构建入口。
2. **Phase 1**：Core 用例契约、App composition root、VM 注入、去 `AppServices.State` 反向依赖。
3. **Phase 2**：MrPack/账户/内容/版本详情/初始化/Shell 贡献统一。
4. **Phase 3**：Kernel 生命周期与懒激活修复。
5. **Phase 4**：HITL 加固（Bridge、插件、审计、权限）。
6. **Phase 5**：跨平台能力收口。
7. **Phase 6**：契约 fake、测试去反射、文档/CI 收口。

## 验证基线

```bash
dotnet build Starcloud.slnx -c Debug
dotnet build Starcloud.slnx -c Release
dotnet build src/Starcloud.Bridge/Starcloud.Bridge.csproj -c Debug

dotnet test tests/Starcloud.Core.Tests/Starcloud.Core.Tests.csproj -c Debug
dotnet test tests/Starcloud.App.Tests/Starcloud.App.Tests.csproj -c Debug
dotnet test tests/AppServicesKernelScope.Tests/AppServicesKernelScope.Tests.csproj -c Debug
dotnet test tests/PluginsPageScope.Tests/PluginsPageScope.Tests.csproj -c Debug
dotnet test tests/Starcloud.NovaSettings.Tests/Starcloud.NovaSettings.Tests.csproj -c Debug
```

附加验收：

- 干净临时目录 clone + restore/build。
- App 启动、页面切换、下载详情、安装、启动、退出观测 smoke。
- HITL：未确认不执行、确认写审计、Bridge 不可绕过。
- 非 Windows：至少构建；Windows-only 工具不暴露。
