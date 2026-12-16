// 内核 · 插件模型：描述清单 + 运行态。
//
// 内置插件与外部插件用**同一份描述形状**（字段对齐 docs/plugin-spec-v2.md §3），
// 区别只有"在哪跑、有多少权限"。这样插件页能一张表列出全部插件，
// 设置里也能把"换个实现"做成一件普通的事。

namespace Starcloud.Stellaria.Kernel;

/// <summary>插件种类：决定激活次序（引擎 → 功能 → 助手 → UI）</summary>
public enum PluginKind
{
    /// <summary>宿主能力：文件/进程/JNI/WebView 等，最先激活</summary>
    Host = -1,

    /// <summary>引擎：被别的东西依赖的底层能力（下载引擎、投影引擎、LLM 网关、链路）</summary>
    Engine = 0,

    /// <summary>功能：面向用户的一整块功能（版本管理、存档库、账户、Java）</summary>
    Feature = 1,

    /// <summary>助手：Nova 对话、Nova 执行器、各个工具、指令助手</summary>
    Assistant = 2,

    /// <summary>界面：只贡献 UI（页面、卡片、分区），不提供契约</summary>
    Ui = 3,
}

/// <summary>激活时机</summary>
public enum PluginActivation
{
    /// <summary>内核启动时就激活</summary>
    Eager,

    /// <summary>第一次被用到（有人取它提供的契约 / 点开它的页面）才激活</summary>
    Lazy,
}

public enum PluginState
{
    /// <summary>已登记，未激活</summary>
    Registered,

    /// <summary>激活中</summary>
    Activating,

    /// <summary>已激活</summary>
    Active,

    /// <summary>激活失败（依赖缺失 / 初始化抛异常），不可用</summary>
    Failed,

    /// <summary>被用户或配置禁用</summary>
    Disabled,

    /// <summary>已停用（Shutdown 已跑完）</summary>
    Stopped,

    /// <summary>依赖未满足/冲突/循环：内核不会激活，等待用户处理</summary>
    Unavailable,
}

/// <summary>插件描述清单（内置插件在代码里写死，外部插件来自 manifest.json）</summary>
public sealed record PluginDescriptor
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Version { get; init; } = "1.0.0";
    public string ApiVersion { get; init; } = KernelVersion.ApiVersion;
    public string? Description { get; init; }
    public string? Author { get; init; }
    public PluginKind Kind { get; init; } = PluginKind.Feature;
    public PluginActivation Activation { get; init; } = PluginActivation.Eager;

    /// <summary>
    /// 随包分发的插件（编译期登记、进程内）。
    /// 这**只是分发方式，不是信任凭据**：它不自动获得任何权限，
    /// 实际权限由 <see cref="PluginDescriptor.Trust"/> + 声明的权限决定。
    /// </summary>
    public bool Builtin { get; init; }

    /// <summary>
    /// 插件的签名状态（宿主验签后写入）。默认按「第三方未验证」处理。
    /// 只有 <see cref="PluginTrust.Verified"/> 才能获得宿主信任级能力。
    /// </summary>
    public PluginTrust Trust { get; init; } = PluginTrust.Unsigned;

    /// <summary>插件来源（官方内置 / .mclplug / .scplug / .netplug），仅用于展示与默认策略。</summary>
    public PluginOrigin Origin { get; init; } = PluginOrigin.Builtin;

    /// <summary>
    /// 插件声明的领域 id（如 <c>game.renderer</c> / <c>version.management</c>）。
    /// 宿主把领域映射成 <see cref="Provides"/> 里的契约；官方限定领域在信任不足时
    /// 会被内核从 <see cref="Provides"/> 中剔除，不能成为提供者。
    /// </summary>
    public string[] Domains { get; init; } = [];

    /// <summary>本插件对外提供的契约类型（懒激活靠它找"谁能提供"）</summary>
    public Type[] Provides { get; init; } = [];

    /// <summary>依赖的插件 id → 版本范围（P0 只校验"在不在、能不能激活"）</summary>
    public IReadOnlyDictionary<string, string> Depends { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// 声明需要的权限。实际授予的权限由 <see cref="PluginTrustPolicy"/> 裁决：
    /// 未签名插件拿不到宿主信任级能力。
    /// </summary>
    public string[] Permissions { get; init; } = [];

    /// <summary>
    /// 支持的平台（宿主标识，如 <c>windows-x64</c> / <c>linux-arm64</c> / <c>android-arm64</c>）。
    /// 只写族名（<c>windows</c>）表示该 OS 的任意架构；空数组或 <c>*</c> 表示不限。
    /// </summary>
    public string[] Platforms { get; init; } = [PluginPlatforms.Any];

    /// <summary>硬依赖的能力契约（别名或类型全名）→ 版本区间；找不到/多义/版本不符都拒绝激活。</summary>
    public IReadOnlyDictionary<string, string> Requires { get; init; } = new Dictionary<string, string>();

    /// <summary>可选能力：缺失只降级（TryGet 为 null），不阻断激活。</summary>
    public IReadOnlyDictionary<string, string> Optional { get; init; } = new Dictionary<string, string>();

    /// <summary>不能同时激活的插件 id（双向检查）。</summary>
    public string[] Conflicts { get; init; } = [];

    /// <summary>选中本插件时顶替的插件 id。</summary>
    public string[] Replaces { get; init; } = [];
}

/// <summary>插件来源：只影响展示与默认策略，不改变权限（权限只看 <see cref="PluginDescriptor.Trust"/>）。</summary>
public enum PluginOrigin
{
    /// <summary>随内核分发的官方内置插件</summary>
    Builtin,

    /// <summary>外部 .mclplug 代码插件</summary>
    Mcplug,

    /// <summary>跨端声明式 .scplug 插件</summary>
    Scplug,

    /// <summary>外部 .netplug 程序集插件（在独立 AssemblyLoadContext 中执行本机代码）</summary>
    Dotnet,
}

/// <summary>插件运行态（插件页展示 / 诊断用）</summary>
public sealed record PluginRuntime(PluginDescriptor Descriptor)
{
    public PluginState State { get; internal set; } = PluginState.Registered;
    public string? Error { get; internal set; }
    public double ActivationMs { get; internal set; }
}

/// <summary>内核版本与插件 API 版本</summary>
public static class KernelVersion
{
    /// <summary>
    /// 内核当前支持的插件 API 版本（对齐 plugin-spec 的 apiVersion）。
    /// 1.0 = 粗粒度权限；2.0 = 细粒度能力 + 整包签名。
    /// </summary>
    public const string ApiVersion = "2.0";

    /// <summary>内核接受的插件 API 版本全集</summary>
    public static readonly string[] SupportedApiVersions = ["1.0", "2.0"];

    /// <summary>内核自身版本</summary>
    public const string Kernel = "1.0.0";
}
