using Starcloud.App.Shell;
using Starcloud.App.Views;
using Starcloud.Launcher.Contracts;
using Starcloud.Stellaria.Kernel;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Stellaria.Kernel.Plugins;
using Starcloud.Core.Plugins;
using Starcloud.Core.Plugins.Adapters;
using Starcloud.Core.Services;

namespace Starcloud.App.Services;

/// <summary>One real kernel graph. Startup constructs capabilities but performs no discovery, listening, or external plugin execution.</summary>
public sealed class LauncherKernelServices : IAsyncDisposable
{
    private readonly object _hostGate = new();
    private PluginHost? _host;
    private bool _disposed;
    private Task? _shutdown;
    public KernelHost Kernel { get; }
    public DownloadService Download { get; }
    public ResourceCacheService ResourceCache { get; }
    public ManifestService Manifest { get; }
    public SkinLibraryService Skins { get; }
    public IconCacheService IconCache => Kernel.Get<IconCacheService>();
    public SearchTranslationService SearchTranslation => Kernel.Get<SearchTranslationService>();
    public IProjectionLibrary ProjectionLibrary => Kernel.Get<IProjectionLibrary>();
    public IProjectionEngine Projections => Kernel.Get<IProjectionEngine>();
    public ILlmGateway LlmGateway => Kernel.Get<ILlmGateway>();
    public IReadOnlyDictionary<string, string> DeferredPlugins { get; }

    private LauncherKernelServices(KernelHost kernel, SkinLibraryService skins, IReadOnlyDictionary<string, string> deferred)
    {
        Kernel = kernel; Skins = skins; DeferredPlugins = deferred;
        Download = kernel.Get<DownloadService>();
        ResourceCache = kernel.Get<ResourceCacheService>();
        Manifest = kernel.Get<ManifestService>();
    }

    public static async Task<LauncherKernelServices> StartAsync(string dataRoot, Func<LauncherSettings> settings,
        ISaveSync? existingSaveSync = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ct.ThrowIfCancellationRequested();
        var kernel = new KernelHost(new KernelOptions
        {
            DataRoot = dataRoot,
            Platform = PlatformInfo.Tag,
            Log = LauncherLog.Write,
            // 能力契约别名：功能插件写 requires { "host.fs": "^1.0" } 即可，不依赖具体类型名。
            // 领域 id 也是别名（device.sync / game.renderer…），插件可直接按领域声明硬依赖。
            ContractAliases = BuildContractAliases(),
            // 用户在「服务」页的选择随设置持久化，重启后仍使用同一提供者。
            ProviderSelection = settings().ProviderSelections ?? new Dictionary<string, string>(StringComparer.Ordinal),
            // 宿主信任级契约：未签名插件不得注册 / 取用（需官方签名）。
            TrustedContracts = new HashSet<Type>
            {
                typeof(IHostFileSystem),
                typeof(IHostProcess),
                typeof(IHostShell),
            },
            // 仅限官方签名的领域：未验签插件登记时会被内核剔除对应契约。
            OfficialOnlyContracts = PluginDomains.OfficialOnlyContracts,
            // 随包分发的官方插件带签名，可获得最高执行权限。
            AllowTrustedHostPlugins = true,
        });
        var skins = new SkinLibraryService();
        var deferred = new Dictionary<string, string>(StringComparer.Ordinal);
        // 启动器契约插件：所有启动器插件的前置依赖，最先登记。
        kernel.Register(LauncherContractsPlugin.Descriptor, _ => new LauncherContractsPlugin());
        // 宿主能力最先激活（Kind=Host 在计划里排在 engine 前）
        kernel.Register(BuiltinHostPlugin.Descriptor, _ => new BuiltinHostPlugin());
        kernel.Register(BuiltinDownloadPlugin.Descriptor, _ => new BuiltinDownloadPlugin(settings));
        kernel.Register(BuiltinLoaderDetectionPlugin.Descriptor, _ => new BuiltinLoaderDetectionPlugin());
        kernel.Register(BuiltinVersionInstallPlugin.Descriptor, _ => new BuiltinVersionInstallPlugin(settings));
        // Java 运行时领域：内置 Temurin 提供者，第三方可用 .netplug 覆盖
        kernel.Register(BuiltinJavaRuntimePlugin.Descriptor, _ => new BuiltinJavaRuntimePlugin());
        // 启动后端：依赖 host.process，提供 IGameLaunchBackend（可被 PCL/HMCL 等后端插件顶替）
        kernel.Register(BuiltinLaunchProcessPlugin.Descriptor, _ => new BuiltinLaunchProcessPlugin());
        kernel.Register(BuiltinSidecarLaunchPlugin.Descriptor, _ => new BuiltinSidecarLaunchPlugin(settings));
        kernel.Register(BuiltinVersionPlugin.Descriptor, _ => new BuiltinVersionPlugin());
        kernel.Register(BuiltinTranslatePlugin.Descriptor, _ => new BuiltinTranslatePlugin());
        kernel.Register(BuiltinIconCachePlugin.Descriptor, _ => new BuiltinIconCachePlugin(settings));
        kernel.Register(BuiltinProjectionPlugin.Descriptor, _ => new BuiltinProjectionPlugin(settings));
        kernel.Register(BuiltinProjectionEnginePlugin.Descriptor, _ => new BuiltinProjectionEnginePlugin(settings));
        kernel.Register(BuiltinLlmGatewayPlugin.Descriptor, _ => new BuiltinLlmGatewayPlugin(settings));
        kernel.Register(BuiltinSkinPlugin.Descriptor, _ => new BuiltinSkinPlugin(skins));
        kernel.Register(BuiltinShellPlugin.Descriptor, _ => new BuiltinShellPlugin());
        var syncDescriptor = BuiltinSaveSyncPlugin.Descriptor;
        if (existingSaveSync is null)
        {
            const string reason = "尚未启用跨设备链路；等待用户明确启用后提供共享存档同步服务。";
            deferred[syncDescriptor.Id] = reason;
            syncDescriptor = syncDescriptor with { Activation = PluginActivation.Lazy, Description = syncDescriptor.Description + "（" + reason + "）" };
        }
        kernel.Register(syncDescriptor, _ => new BuiltinSaveSyncPlugin(existingSaveSync
            ?? throw new KernelException(deferred[BuiltinSaveSyncPlugin.PluginId])));
        try
        {
            await kernel.StartAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return new LauncherKernelServices(kernel, skins, deferred);
        }
        catch
        {
            await kernel.StopAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private static Dictionary<string, Type> BuildContractAliases()
    {
        var aliases = new Dictionary<string, Type>(StringComparer.Ordinal)
        {
            ["host.fs"] = typeof(IHostFileSystem),
            ["host.process"] = typeof(IHostProcess),
            ["host.shell"] = typeof(IHostShell),
        };
        foreach (var (id, contract) in PluginDomains.Aliases) aliases[id] = contract;
        return aliases;
    }

    /// <summary>Attach the application's existing higher-level services to exactly one external-plugin host.</summary>
    public PluginHost CreatePluginHost(string launcherVersion, string logDirectory, string sdkPath, PluginHostServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!ReferenceEquals(services.Download, Download) || !ReferenceEquals(services.Manifest, Manifest))
            throw new ArgumentException("插件宿主必须复用当前内核的 Download 和 Manifest 实例。", nameof(services));
        lock (_hostGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // Constructing PluginHost does not load enabled entries or execute any third-party code.
            return _host ??= new PluginHost(launcherVersion, logDirectory, sdkPath, services);
        }
    }

    public void BindPluginPage(PluginHost host)
    {
        lock (_hostGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!ReferenceEquals(host, _host)) throw new ArgumentException("只能绑定当前服务图创建的共享插件宿主。", nameof(host));
            PluginsPageRuntimeBinding.Bind(Kernel, host);
        }
    }

    /// <summary>
    /// 把 plugins/unpacked（.mclplug）与 plugins/portable（.scplug）登记进内核，
    /// 并按统一启停状态恢复已启用插件。必须在 CreatePluginHost 之后调用。
    /// </summary>
    public async Task<int> RegisterExternalPluginsAsync(string dataRoot, CancellationToken ct = default)
    {
        PluginHost host;
        lock (_hostGate) host = _host ?? throw new InvalidOperationException("外部插件宿主尚未创建。");

        var pluginsRoot = Path.Combine(dataRoot, "plugins");
        var registered = 0;
        IReadOnlyList<ExternalPluginCandidate> candidates;
        try
        {
            candidates = ExternalPluginCatalog.Scan(pluginsRoot, host.LauncherVersion);
        }
        catch (Exception ex)
        {
            // 插件目录不可读不应拖垮启动器；插件页仍会展示错误。
            KernelLog.Write("plugin", $"扫描外部插件失败：{ex.Message}");
            return 0;
        }

        foreach (var candidate in candidates)
        {
            try
            {
                if (!ExternalPluginCatalog.TryRegister(Kernel, host, candidate)) continue;
                registered++;
                // .scplug 沿用旧行为默认启用（声明式、无代码）；.mclplug 默认停用，等待用户确认。
                var enabledByDefault = candidate.Origin == PluginOrigin.Scplug;
                if (PluginStateFiles.IsEnabled(pluginsRoot, candidate.Id, enabledByDefault))
                    await Kernel.ActivateAsync(candidate.Id, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                KernelLog.Write("plugin", $"登记外部插件 {candidate.Id} 失败：{ex.Message}");
            }
        }
        return registered;
    }

    public ValueTask DisposeAsync()
    {
        lock (_hostGate)
        {
            _disposed = true;
            return new ValueTask(_shutdown ??= Task.Run(ShutdownCoreAsync));
        }
    }

    private async Task ShutdownCoreAsync()
    {
        var errors = new List<Exception>();
        try { _host?.Dispose(); } catch (Exception ex) { errors.Add(ex); }
        try
        {
            if (ReferenceEquals(PluginsPageRuntimeBinding.Current?.Kernel, Kernel))
                PluginsPageRuntimeBinding.Bind(null, null);
        }
        catch (Exception ex) { errors.Add(ex); }
        try { await Kernel.StopAsync(CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) { errors.Add(ex); }
        if (errors.Count > 0) throw new AggregateException("关闭插件运行服务时出现错误。", errors);
    }
}
