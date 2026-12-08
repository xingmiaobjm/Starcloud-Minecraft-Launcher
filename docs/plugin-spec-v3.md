# Starcloud 插件标准 API（v3）

> 适用于 `Starcloud.Stellaria` 0.2.0+（内核 API 版本 `2.0`）。
> 本文是插件作者的唯一权威文档：描述模型、清单格式、权限与信任、生命周期、契约清单、宿主能力，以及**如何替换启动后端 / 渲染器 / 输入映射**。
>
> 包：`Starcloud.Stellaria`（框架本体，含内核）· 许可 MIT
> 仓库：https://github.com/xingmiaobjm/Starcloud-Minecraft-Launcher

---

## 0. 一分钟看懂

```
宿主（桌面 / Bridge / 安卓）
   └── Starcloud.Stellaria（内核）
         ├── 登记插件（PluginDescriptor + 工厂）
         ├── 解析依赖（depends / requires / optional / conflicts / replaces）
         ├── 按需激活（eager / lazy / onDemand）
         └── 插件通过「契约」互相调用，通过「事件」广播事实
```

三条硬规则：

1. **一切能力都是插件**：下载、版本、启动、渲染、账户、页面都在插件里，内核只做六件事（描述、解析、激活、服务、贡献、诊断）。
2. **插件之间只认契约**：不引用彼此的类型；要调用就注册/获取接口，要通知就发事件。
3. **权限由签名决定**：没有「内置插件」特权；官方签名 → 最高执行权限，未签名 → 白名单能力。

---

## 1. 插件描述（PluginDescriptor）

内核登记插件时使用（编译期插件直接构造，外部插件由适配器转换）：

| 字段 | 类型 | 说明 |
|---|---|---|
| `Id` | string | 全局唯一，建议 `域.名称`（如 `launch.process`） |
| `Name` | string | 显示名 |
| `Version` | string | 语义化版本（`1.2.3`） |
| `ApiVersion` | string | 插件 API 版本；内核接受 `1.0` / `2.0` |
| `Kind` | enum | `Host` / `Engine` / `Feature` / `Assistant` / `Ui`；决定激活顺序 |
| `Activation` | enum | `Eager` / `Lazy` / `OnDemand` |
| `Builtin` | bool | **只是分发方式**，不带来任何权限 |
| `Trust` | enum | `Unsigned` / `Verified` / `Invalid`；由宿主验签后写入 |
| `Provides` | Type[] | 对外提供的契约类型 |
| `Depends` | id → 版本区间 | 依赖具体插件 |
| `Requires` | 能力名 → 版本区间 | 硬依赖契约（任意实现均可） |
| `Optional` | 能力名 → 版本区间 | 可选能力，缺失降级 |
| `Conflicts` | string[] | 不可同时激活（双向检查） |
| `Replaces` | string[] | 选中本插件时顶替谁 |
| `Platforms` | string[] | `windows-x64` / `android-arm64` / `windows`（族名） |
| `Permissions` | string[] | 声明需要的权限（见 §3） |

### 版本区间

`*` `^` `~` `>=` `>` `<=` `<` 与精确版本。语义与 npm 一致；`^0.x` 只在同一 minor 内兼容。

### 激活顺序

`Host` → `Engine` → `Feature` → `Assistant` → `Ui`，同 Kind 内按依赖深度、注册顺序、id 排序。**同一输入永远得到同一份计划**。

---

## 2. 外部插件清单（manifest.json）

### 2.1 `.mclplug`（代码插件）

```jsonc
{
  "id": "com.example.hello",
  "name": "示例插件",
  "version": "1.0.0",
  "apiVersion": "2.0",
  "author": "…",
  "permissions": ["launcher:ui_panel", "launcher:notification"],
  "engines": { "starcloud": ">=0.4.0" },
  "contributes": {
    "panels": [{ "id": "hello", "title": "示例", "entry": "panel.html" }],
    "navItems": [{ "id": "hello.nav", "title": "示例", "page": "hello" }]
  }
}
```

- 入口：`main.js`（Jint 沙箱）或 `main.py`（子进程）
- 2.0 插件必须带 `integrity.json`（逐文件 SHA-256 + 整包摘要 + 可选签名）

### 2.2 `.scplug`（声明式插件，无代码）

```jsonc
{
  "specVersion": 1,
  "id": "com.example.declarative",
  "name": "声明式示例",
  "version": "1.0.0",
  "apiVersion": 1,
  "platforms": ["android-arm64"],
  "permissions": ["ui:panel"],
  "pages": [{ "id": "home", "title": "首页", "entry": "pages/home.html" }]
}
```

### 2.3 完整性清单 `integrity.json`

```jsonc
{
  "schema": "starcloud-integrity/2",
  "id": "com.example.hello",
  "version": "1.0.0",
  "algorithm": "sha256",
  "files": { "manifest.json": "…", "main.js": "…" },
  "package": "整包摘要",
  "signature": { "algorithm": "ecdsa-p256-sha256", "keyId": "official-2026", "value": "base64" }
}
```

安装、启用、**加载**三条路径都会调用同一个裁决入口 `PluginIntegrity.Evaluate`；任何文件被改动都会导致验签失败并拒绝加载。

---

## 3. 权限与信任

### 3.1 信任等级

| Trust | 含义 | 可获得的权限 |
|---|---|---|
| `Verified` | 通过星云创新官方签名校验 | **最高执行权限**（宿主级能力也可用） |
| `Unsigned` | 未签名 / 未知密钥 | 仅白名单内、且用户授权的能力 |
| `Invalid` | 签名与内容不一致 | 拒绝加载 |

内核**没有**「Builtin 即全权」的捷径：`Builtin` 只影响分发方式，权限一律由 `Trust + Permissions` 裁决。

### 3.2 权限目录（节选）

| 权限 | 说明 |
|---|---|
| `launcher:ui_panel` | 注册面板 / 挂载区 / 页面 |
| `launcher:notification` | 发送通知 |
| `launcher:game_arguments` | 追加 JVM / 游戏参数 |
| `launcher:instances_read` / `_write` | 读取 / 修改实例 |
| `launcher:content_read` / `_write` | 社区资源 |
| `launcher:download` | 走本体下载引擎 |
| `launcher:network` | 插件自己的 HTTP（可限定域名） |
| `launcher:settings_read` / `_write` | 设置 |
| `launcher:accounts_read` | 账户（永不含令牌） |
| `launcher:logs_read` | 日志 |
| `launcher:saves_read` / `_write` | 存档 / 备份 |
| `launcher:multiplayer` | 联机 |
| `launcher:events` | 订阅事件 |
| `launcher:clipboard` / `_shell` / `_storage` | 剪贴板 / 打开链接 / 私有 KV |

宿主级能力（`host.fs` `host.process` `host.shell` `host.jni` `host.surface` `host.webview` …）**只对官方签名插件开放**。

### 3.3 运行期门控

插件拿到的 `IPluginContext` 是受限视图：

- 不能注册未被声明为 `Provides` 的契约（宿主信任级契约另需签名）；
- 不能挂别人的贡献点，不能撤别人的贡献；
- 未声明 `launcher:events` 不能订阅事件。

---

## 4. 生命周期

```csharp
public interface IPlugin
{
    Task InitializeAsync(IPluginContext context, CancellationToken ct = default);
    Task ShutdownAsync(CancellationToken ct = default);
}
```

规则：

- `InitializeAsync` 幂等：重复启用不能重复注册服务/贡献/订阅；
- `ShutdownAsync` 必须可逆：撤贡献、注销服务、断订阅；
- 激活失败由内核回滚，并标记依赖者为 `Unavailable`；
- 停用按依赖深度**倒序**执行。

`PluginBase` 提供空实现，可直接继承。

---

## 5. 契约清单（可替换的扩展点）

契约都是接口，位于 `Starcloud.Stellaria.Kernel.Contracts`。宿主通过「服务与后端」页切换提供者，**立即生效**（`Get<T>` / `TryGet<T>` / `ProviderOf` 都跟随选择）。

### 5.1 启动后端 `IGameLaunchBackend` ★

「谁负责把游戏跑起来」。默认实现 `launch.process`（本机进程 + GameLauncher）。

```csharp
public interface IGameLaunchBackend
{
    string Id { get; }
    string Name { get; }
    IReadOnlyList<string> Capabilities { get; }   // process / cli / jni / external …

    Task<bool> CanLaunchAsync(LaunchRequest request, CancellationToken ct = default);
    Task<IGameSession> LaunchAsync(LaunchRequest request, CancellationToken ct = default);
}

public interface IGameSession
{
    string Id { get; }
    int ProcessId { get; }
    string LogPath { get; }
    DateTime StartedAt { get; }
    GameSessionState State { get; }      // Starting / Running / Exited
    int? ExitCode { get; }
    bool HasExited { get; }

    event Action<string>? OutputLine;
    event Action<int>? Exited;

    Task<int> WaitForExitAsync(CancellationToken ct = default);
    void Kill(bool entireTree = true);
}
```

`LaunchRequest` 已解析好账户、内存、目录、窗口、附加参数（`ExtraJvmArgs` / `ExtraGameArgs` / `EnvVars`），后端不需要再碰账户或预检。

**替换方式**：

1. 新插件 `Provides = [typeof(IGameLaunchBackend)]`，在 `InitializeAsync` 里 `context.Services.Add<IGameLaunchBackend>(impl)`；
2. 打开「服务与后端」→ 游戏启动后端 → 选中它；
3. 协调器下一次启动即走新后端，**无需改任何调用点**。

示例（外部协议后端骨架）：

```csharp
public sealed class ExternalCoreBackend : IGameLaunchBackend
{
    public string Id => "launch.external";
    public string Name => "外部启动核心（JSON-RPC）";
    public IReadOnlyList<string> Capabilities => ["external"];

    public Task<bool> CanLaunchAsync(LaunchRequest r, CancellationToken ct) =>
        Task.FromResult(r.VersionId.Length > 0);

    public async Task<IGameSession> LaunchAsync(LaunchRequest r, CancellationToken ct) =>
        await ExternalCoreSession.StartAsync(r, ct);
}
```

### 5.2 渲染后端 `IRenderBackend`

「用哪套 GL 转译层」。字段：`ComponentName`（组件）、`OpenGlLibraryName`、`RequiresVulkan`、`Supports(versionId)`、`BuildJvmArguments`、`BuildEnvironment`。

安卓端的 `render.android` 插件（独立仓库 `Starcloud-Render-Plugin`，GPLv3）实现了 7 个渲染器；桌面可提供 Zink / ANGLE 等实现。

### 5.3 渲染器目录 `IRendererCatalog`

给 UI 用：列出渲染器、当前选择、可用性原因。宿主据此渲染「渲染器」页，不需要认识具体渲染器。

### 5.4 输入映射 `IInputMapping`

FCL 风格的键位布局是数据：`Actions`（动作表）、`GetLayoutJson(versionId)`、`SetLayoutJson`。安卓 `input.android` 提供实现，桌面可为空实现。

### 5.5 启动档案 `ILaunchProfile`

把 Starcloud / ZL2 / FCL 的启动语义（GC、内存、渲染偏好）映射成插件；内核只认调整结果。

### 5.6 其他已有契约

`IDownloadEngine`、`IVersionCatalog`、`ILoaderDetector`、`ILoaderOptionCatalog`、`IVersionInstallCoordinator`、`IHostFileSystem`、`IHostProcess`、`IHostShell`、`ILlmGateway`、`ISaveSync`、`ISkinLibrary`、`IProjectionLibrary`、`IProjectionEngine`、`IIconCache`、`ITranslationEngine`。

---

## 6. 宿主能力（host.*）

由宿主插件提供，功能插件只依赖能力名：

| 能力 | 提供者 | 契约 |
|---|---|---|
| `host.fs` | `host.desktop` / `host.android` | `IHostFileSystem` |
| `host.process` | `host.desktop` | `IHostProcess` |
| `host.shell` | `host.desktop` / `host.android` | `IHostShell` |
| `host.jni` / `surface` / `webview` / `input` | `host.android` | 安卓专用 |

**官方签名插件**才可使用宿主信任级能力。

---

## 7. 贡献点与事件

```csharp
context.Contributions.Add(new Contribution(
    ContributionKind.NavItem, context.Descriptor.Id, "hello.nav", "示例"));
```

`ContributionKind`：`NavItem` / `Page` / `HomeCard` / `SettingsSection` / `VersionSection` / `Slot` / `Overlay`。

事件总线：

```csharp
var sub = context.Subscribe<GameExited>(e => Log.Info($"退出 {e.ExitCode}"));
context.Events.Publish(new MyFact(...));
```

订阅在停用时自动断开。

---

## 8. 诊断

- `kernel.Plan()` → `KernelPlan`：激活顺序、阻断原因、提示、被顶替者；
- `KernelPlanReport.ToText(plan)`：可读报告（插件页展示）；
- `kernel.Providers(contract)`：某契约的可选提供者；
- `kernel.ProviderOf(type)`：当前生效的提供者（跟随显式选择）。

---

## 9. 打包与发布

| 包 | 内容 |
|---|---|
| `Starcloud.Stellaria` | 框架本体（内核：描述 / 解析 / 激活 / 服务 / 贡献 / 事件 / 信任） |
| `Starcloud-Render-Plugin`（独立仓库，GPLv3） | 渲染器段 `render.*` + 触碰段 `touch.*`，以独立 APK 运行 |

```bash
dotnet add package Starcloud.Stellaria --version 0.2.0
```

插件作者只需引用这一个包；宿主能力与 UI 由运行环境提供。

---

## 10. 版本兼容

| 版本 | 变更 |
|---|---|
| `0.2.0` | 命名空间统一 `Starcloud.Stellaria.Kernel`；提供者选择运行期生效；信任模型与能力门控 |
| `0.1.0` | 首个公开包（命名 `Starcloud.Kernel`，已 unlist） |

内核 `ApiVersion` 目前为 `2.0`；插件清单写 `1.0` / `2.0`。不兼容时内核拒绝登记并给出原因。
