// 插件领域目录：把插件清单里的领域声明对齐到内核契约。
//
// 领域是「用户可切换的实现槽位」：同一领域允许多个插件提供实现，
// 「设置 → 服务与后端」按领域列出提供者并切换。
// 仅限官方签名的领域由内核在登记时强制门控（未验签插件的契约会被剔除）。

using Starcloud.Launcher.Contracts;
using Starcloud.Stellaria.Kernel.Contracts;

namespace Starcloud.Stellaria.Kernel.Plugins;

/// <summary>一个可切换的插件领域。</summary>
/// <param name="Id">清单里写的领域 id（如 game.renderer）</param>
/// <param name="DisplayName">界面展示名</param>
/// <param name="Contract">对应的内核契约类型</param>
/// <param name="OfficialSignatureOnly">是否仅限官方签名插件提供</param>
public sealed record PluginDomain(
    string Id,
    string DisplayName,
    Type Contract,
    bool OfficialSignatureOnly = false);

/// <summary>领域目录（内置领域 + 清单领域 → 契约的映射）。</summary>
public static class PluginDomains
{
    public const string GameRenderer = "game.renderer";
    public const string VersionManagement = "version.management";
    public const string DeviceSync = "device.sync";
    public const string CloudData = "cloud.data";
    public const string LaunchBackend = "launch.backend";
    public const string DownloadEngine = "download.engine";
    public const string LoaderDetection = "loader.detection";
    public const string ProjectionEngine = "projection.engine";
    public const string ProjectionLibrary = "projection.library";
    public const string SkinSource = "skin.source";
    public const string SearchTranslate = "search.translate";
    public const string IconCache = "icon.cache";
    public const string AiGateway = "ai.gateway";
    public const string JavaRuntime = "java.runtime";

    public static IReadOnlyList<PluginDomain> All { get; } =
    [
        new(GameRenderer, "游戏渲染器", typeof(IRenderBackend)),
        new(VersionManagement, "版本管理", typeof(IVersionCatalog)),
        new(DeviceSync, "多设备协同", typeof(ISaveSync), OfficialSignatureOnly: true),
        new(CloudData, "云数据", typeof(ICloudDataStore)),
        new(LaunchBackend, "游戏启动后端", typeof(IGameLaunchBackend)),
        new(DownloadEngine, "下载引擎", typeof(IDownloadEngine)),
        new(LoaderDetection, "加载器识别", typeof(ILoaderDetector)),
        new(ProjectionEngine, "投影引擎", typeof(IProjectionEngine)),
        new(ProjectionLibrary, "投影库", typeof(IProjectionLibrary)),
        new(SkinSource, "皮肤来源", typeof(ISkinLibrary)),
        new(SearchTranslate, "搜索翻译", typeof(ITranslationEngine)),
        new(IconCache, "图标缓存", typeof(IIconCache)),
        new(AiGateway, "AI 网关", typeof(ILlmGateway)),
        new(JavaRuntime, "Java 运行时", typeof(IJavaRuntimeProvider)),
    ];

    private static readonly Dictionary<string, PluginDomain> ById =
        All.ToDictionary(d => d.Id, StringComparer.Ordinal);

    private static readonly Dictionary<Type, PluginDomain> ByContract =
        All.GroupBy(d => d.Contract).ToDictionary(g => g.Key, g => g.First());

    /// <summary>领域 id → 领域；未知领域返回 null。</summary>
    public static PluginDomain? Find(string? id) =>
        id is not null && ById.TryGetValue(id, out var domain) ? domain : null;

    /// <summary>领域 id → 契约类型；未知领域返回 null。</summary>
    public static Type? ContractFor(string? id) => Find(id)?.Contract;

    /// <summary>契约类型 → 领域（反查，用于把内置插件 Provides 展示成领域名）。</summary>
    public static PluginDomain? ForContract(Type contract) =>
        ByContract.TryGetValue(contract, out var domain) ? domain : null;

    /// <summary>领域展示名；未知领域回落原 id。</summary>
    public static string DisplayName(string id) => Find(id)?.DisplayName ?? id;

    /// <summary>该领域是否仅限官方签名。</summary>
    public static bool IsOfficialSignatureOnly(string id) => Find(id)?.OfficialSignatureOnly == true;

    /// <summary>仅限官方签名的契约集合（交给 KernelOptions 做强制门控）。</summary>
    public static IReadOnlySet<Type> OfficialOnlyContracts { get; } =
        All.Where(d => d.OfficialSignatureOnly).Select(d => d.Contract).ToHashSet();

    /// <summary>领域 id → 契约的别名表（插件 Requires 可以用领域 id 写硬依赖）。</summary>
    public static IReadOnlyDictionary<string, Type> Aliases { get; } =
        All.ToDictionary(d => d.Id, d => d.Contract, StringComparer.Ordinal);
}
