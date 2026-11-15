using Starcloud.Core.Application.Contracts;
using Starcloud.Core.Kernel;
using Starcloud.Core.Kernel.Contracts;
using Starcloud.Core.Plugins;
using Starcloud.Core.Services;

namespace Starcloud.App.Services;

public sealed partial class AppServices
{
    private LauncherKernelServices? _kernelServices;
    private bool _shutdownRequested;
    private Task? _shutdownTask;
    public KernelHost Kernel { get; private set; } = null!;
    public PluginHost PluginHost { get; private set; } = null!;
    public ResourceCacheService ResourceCache { get; private set; } = null!;
    public ILoaderDetector LoaderDetector => Kernel.Get<ILoaderDetector>();
    public ILoaderOptionCatalog LoaderOptions => Kernel.Get<ILoaderOptionCatalog>();
    public IVersionInstallCoordinator VersionInstall => Kernel.Get<IVersionInstallCoordinator>();
    public IconCacheService IconCache => Kernel.Get<IconCacheService>();
    public SearchTranslationService SearchTranslation => Kernel.Get<SearchTranslationService>();
    public IProjectionLibrary ProjectionLibrary => Kernel.Get<IProjectionLibrary>();
    public IProjectionEngine Projections => Kernel.Get<IProjectionEngine>();
    public ILlmGateway LlmGateway => Kernel.Get<ILlmGateway>();
    public SkinLibraryService Skins { get; private set; } = null!;
    public IReadOnlyDictionary<string, string> DeferredKernelPlugins => _kernelServices?.DeferredPlugins
        ?? new Dictionary<string, string>();

    /// <summary>Terminal, idempotent shutdown. The application lifetime owner explicitly calls this on exit.</summary>
    public Task ShutdownAsync()
    {
        lock (_initializationGate)
        {
            if (_shutdownTask is not null) return _shutdownTask;
            _shutdownRequested = true;
            var initialization = _initialization;
            return _shutdownTask = Task.Run(async () =>
            {
                if (initialization is not null)
                {
                    // Initialization already cleans up its partial graph when it fails.
                    try { await initialization.ConfigureAwait(false); }
                    catch { }
                }
                if (_kernelServices is not null) await _kernelServices.DisposeAsync().ConfigureAwait(false);
            });
        }
    }

    private async Task InitializeKernelServicesAsync()
    {
        var graph = await LauncherKernelServices.StartAsync(LauncherPaths.DataDir, () => Settings).ConfigureAwait(false);
        _kernelServices = graph;
        Kernel = graph.Kernel;
        Download = graph.Download;
        ResourceCache = graph.ResourceCache;
        Manifest = graph.Manifest;
        Skins = graph.Skins;
    }

    private void InitializePluginRuntime()
    {
        var graph = _kernelServices ?? throw new InvalidOperationException("内核服务图尚未初始化。");
        var version = typeof(AppServices).Assembly.GetName().Version ?? new Version(0, 0, 0);
        PluginHost = graph.CreatePluginHost($"{version.Major}.{version.Minor}.{version.Build}",
            LauncherPaths.PluginLogsDir, Path.Combine(AppContext.BaseDirectory, "Assets", "pluginsdk", "starcloud_host.py"),
            new PluginHostServices
            {
                Settings = () => Settings,
                Manifest = Manifest,
                Installer = Installer,
                Download = Download,
                Accounts = Accounts,
                LaunchAccount = LaunchAccount,
                Tasks = TaskCenterService.Instance,
                // Shared Nova write execution and a native UI bridge are not supplied by this service graph yet.
                // Keep them absent rather than providing a stub that reports success.
                Tools = null,
                Bridge = null,
                SaveSettings = null,
            });
        graph.BindPluginPage(PluginHost);
    }
}
