# SCML 契约规范

> 原则：**契约倒逼实现**。由消费者定义用例边界，先写 fake/test，再写 adapter。  
> 契约只覆盖 UI 用例、插件能力、跨宿主能力；Core 内部 concrete 实现不强制抽 interface。

---

## 1. 契约分层

```text
UI / ViewModel
  → App presentation contracts（快照、只读状态、启动协调）
    → Core application contracts（安装、设置、版本管理、启动、会话）
      → Core services / plugins
```

### Core application contracts

位置：`src/Starcloud.Core/Application/Contracts/`

| 契约 | 消费者 | 说明 |
|---|---|---|
| `IVersionCatalog` | 快照、下载页 | 官方清单、本地版本枚举 |
| `ILoaderDetector` | 快照、内容安装 | 加载器识别 |
| `ILoaderOptionCatalog` | 下载详情 | 加载器构建缓存/网络刷新 |
| `IVersionInstallCoordinator` | 下载详情、整合包导入 | 原版+加载器安装、副本命名 |
| `ISettingsStore` | 页面、ViewModel | 设置读、写、selection/account/directory/home mode |
| `IVersionManagementService` | 版本页、版本详情 | 删除、rename/copy、profile、置顶/收藏 |
| `ILaunchCoordinator` | 首页/版本详情/存档页 | 预检、Java、进程、退出观测 |
| `IGameSession` / `IGameSessionRegistry` | 运行状态页、内容安装守卫 | pid/start/log/exited/wait/kill/IsAlive |
| `IPreflightService` | 版本详情、启动 | 完整性与补全 |

### App presentation contracts

位置：`src/Starcloud.App/Services/Contracts/`

| 契约 | 消费者 | 说明 |
|---|---|---|
| `IVersionSnapshotService` | `LauncherViewModel` | Core 快照 → `LocalVersionItem` + Bitmap |
| `ILauncherReadModel` | MainWindow/页面 | 只读版本/选中/忙碌状态，替代直接读 `AppServices.State` |
| `IAppRuntime` | Shell | 初始化、retry、shutdown；页面不再调用 `InitializeCoreAsync` |
| `IContentDownloadSession` / `IContentDownloadSessionFactory` / `IContentDownloadHost` | `ContentDownloadDialog` | 搜索、版本、依赖、下载、安装、存档列表与原始文件下载 |
| `IAccountWorkspaceService` | 账户页、账户 VM、Shell 头像 | 账户列表、Starcloud 会话、持久化变更；不暴露 `AccountStore` |
| `IJavaRuntimeService` / `ISettingsEffects` | `SettingsPage`、`VersionDetailPage` | Java 扫描（含 `officialRuntimeDir`）、写入设置后的日志/代理副作用 |
| `IVersionDetailServices` | `VersionDetailPage` | 实例配置读写、文件校验补全、live 设置、初始化入口 |
| `IDownloadBrowserServices`（含 `IContentSearchService`、`IModpackImportService`） | `DownloadPage`、`DownloadBrowserViewModel` | 清单/搜索/加载器选项/安装/整合包导入/目标选择 |
| `ISavesLibraryServices` | `SavesLibraryViewModel` | 设置、存档操作工厂、刷新门 |
| `INovaPageServices` / `IFriendsServices` | `NovaPage`、`FriendsPage` | 设置读写、Starcloud 会话（复用账户契约）、网关探测、本机许可档位 |
| `IRunningStatusServices` / `ILabServices` / `IToolboxWindowServices` | 运行状态页、实验室页、工具箱窗口 | 会话观测（包装共享 monitor）、投影引擎、窗口位置持久化 |

---

## 2. 禁止出现在 Core 契约里的类型

- `Avalonia.Controls.*`
- `Avalonia.Media.Imaging.Bitmap`
- `Starcloud.App.ViewModels.LocalVersionItem`
- `AppServices`
- `Window` / `Control` / `Page`
- 具体服务：`InstallerService`、`ForgeInstallerService`、`FabricService`、`GameLauncher`、`LaunchPreflightService`、`AccountStore`

Core 契约只使用 Core DTO、`LauncherSettings`、`BatchProgress`、`CancellationToken`。

---

## 3. 契约所有权与注册

| 契约 | 插件 | 生命周期 |
|---|---|---|
| `ILoaderDetector` | `starcloud.loader-detection` | Eager |
| `ILoaderOptionCatalog`、`IVersionInstallCoordinator` | `starcloud.version-install` | Eager，依赖 download |
| `IVersionCatalog` | `starcloud.versions` | Eager，依赖 download |
| `ISettingsStore` | `starcloud.settings` | Eager |
| `IVersionManagementService`、`IVersionSnapshotService` | `starcloud.version-admin` | Eager |
| `ILaunchCoordinator`、`IGameSessionRegistry` | `starcloud.launch` | Eager |
| `IPreflightService` | `starcloud.preflight` | Eager |

禁止：

- UI 里 `Kernel.Get<T>()` 直接取契约。
- 页面构造具体服务。
- `AddBuiltin` 注册具体类作为 UI 依赖。
- 服务实现反向持有 `LauncherViewModel`。

---

## 4. 生命周期

- Eager 插件在 `Kernel.StartAsync` 时按 Engine → Feature → Assistant → Ui 激活。
- 契约实现必须在 `InitializeAsync` 中注册，在 `ShutdownAsync` 中可逆释放。
- 有依赖的插件在 `Depends` 中声明；Kernel 负责先激活依赖。
- 插件失败时不得留下已注册 contract/contribution/subscription。
- 进程退出由 `IAppRuntime.ShutdownAsync` 统一收口；页面不直接调用 kernel stop。

---

## 5. 线程与磁盘

- 所有写设置/版本 profile 的路径必须经过 `ISettingsStore` 或 `IVersionManagementService`。
- 磁盘写使用单一 gate + 临时文件原子替换。
- UI 线程不执行网络/磁盘重活；契约实现内部使用 `Task.Run` 或异步 IO。
- 事件（`SettingsChanged`、`GameExited`）由契约暴露，UI 不直接订阅 `AppServices`。

---

## 6. 测试要求

每个契约至少一个 fake：

```text
FakeSettingsStore
FakeVersionSnapshotService
FakeVersionInstallCoordinator
FakeLoaderOptionCatalog
FakeLaunchCoordinator
FakeVersionManagementService
FakeGameSessionRegistry
FakePreflightService
FakeContentDownloadSession
FakeAccountWorkspaceService
FakeDownloadBrowserServices
FakeSavesLibraryServices
FakeNovaPageServices / FakeFriendsServices
FakeRunningStatusServices
```

（`IVersionDetailServices` 的行为由既有 VersionDetail headless 测试经真实适配器覆盖；补独立 fake 时同步更新本清单。）

页面/ViewModel 测试必须：

- 不启动真实 kernel；
- 不读写真实 `%APPDATA%`；
- 不访问网络；
- 不靠反射拿 `_diskGate`/`Settings`；
- 用 fake 驱动成功/失败/取消三条路径。

---

## 7. 兼容性

- 契约新增成员优先用默认实现/扩展方法，避免一次破坏所有 fake。
- 删除 concrete public 属性前先确认无 UI/插件引用。
- 每次契约变更更新本文件与 `REFACTOR-INVENTORY.md`。
