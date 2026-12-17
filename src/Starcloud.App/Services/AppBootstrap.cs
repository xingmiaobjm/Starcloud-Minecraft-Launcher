using Starcloud.Core.Plugins;
using Starcloud.Core.Rendering;
using Starcloud.Core.Services;
using Starcloud.Core.Services.Multiplayer;
using Starcloud.Core.Services.P2P;

namespace Starcloud.App.Services;

/// <summary>
/// 初始化/关闭编排：数据校验加载 → 内核服务图 → 具体服务 → 插件运行时。
/// 字段与方法原样搬自 AppServices 的两个 partial；AppServices 保留组合根与服务图属性，
/// 通过 internal setter 由这里填充。启动、关闭、失败回滚三条路径的行为必须与搬迁前逐字一致。
/// </summary>
internal sealed class AppBootstrap(AppServices services)
{
    private readonly object _initializationGate = new();
    private Task? _initialization;
    private bool _shutdownRequested;
    private Task? _shutdownTask;
    private LauncherKernelServices? _kernelServices;

    /// <summary>内核延迟加载插件清单（插件页展示）；未初始化时为空表。</summary>
    internal IReadOnlyDictionary<string, string> DeferredKernelPlugins => _kernelServices?.DeferredPlugins
        ?? new Dictionary<string, string>();

    internal Task InitializeCoreAsync()
    {
        lock (_initializationGate)
        {
            if (_shutdownRequested) return Task.FromException(new ObjectDisposedException(nameof(AppServices), "启动器服务正在关闭或已经关闭。"));
            return _initialization ??= Task.Run(async () =>
            {
                // Detect unreadable data before Core's tolerant loaders can replace it on save.
                services.Data.Load();
                UiMotion.Configure(services.Settings.UiAnimationSpeed);
                services.Accounts = AccountStore.Load();
                await InitializeKernelServicesAsync().ConfigureAwait(false);
                try
                {
                    services.Installer = new InstallerService(services.Download);
                    services.Java = new JavaService(services.Download,
                        () => JavaService.ResolveProvider(services.Kernel));
                    services.Launcher = new GameLauncher(services.Installer, services.Java);
                    services.LaunchAccount = new LaunchAccountService(services.Accounts, () => services.Settings);
                    services.Preflight = new LaunchPreflightService(services.Installer, services.Download, services.Manifest);
                    services.StarcloudId = new StarcloudIdService();
                    // 设备互联与公网传输优化：构造后挂到下载管线的对等源；开关由设置页即时生效。
                    var saves = new SaveService();
                    services.DeviceLink = new DeviceLinkService(
                        () => services.Settings,
                        services.StarcloudId,
                        new SaveLibraryService(services.Manifest, saves),
                        saves)
                    {
                        Log = message => LauncherLog.Write("p2p", message),
                    };
                    services.DeviceLink.RegisterProbe("蓝牙", LinkProbes.BluetoothAsync);
                    services.DeviceLink.RegisterProbe("星闪（NearLink）", LinkProbes.NearLinkAsync);
                    services.InternetP2P = new InternetP2PService(() => services.Settings, services.StarcloudId)
                    {
                        Log = message => LauncherLog.Write("p2p", message),
                    };
                    services.Download.PeerSource = () => services.DeviceLink;
                    services.Download.InternetPeerSource = () => services.InternetP2P;
                    services.Download.FileObtained = services.InternetP2P.RecordObtained;
                    services.StarcloudId.SessionChanged += () => services.ApplyP2PSettings(services.Settings);
                    services.ApplyP2PSettings(services.Settings);
                    services.Multiplayer = new MultiplayerService(
                        services.Download,
                        () => services.Settings,
                        () => services.Accounts.Accounts.FirstOrDefault(a => a.IsDefault)?.Username
                              ?? services.Accounts.Accounts.FirstOrDefault()?.Username,
                        () => _ = services.UpdateSettingsAsync(_ => { }));
                    await InitializePluginRuntimeAsync().ConfigureAwait(false);
                }
                catch
                {
                    services.Multiplayer?.Dispose();
                if (_kernelServices is not null) await _kernelServices.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            });
        }
    }

    internal void RetryInitialization()
    {
        lock (_initializationGate)
            if (!_shutdownRequested && _initialization?.IsFaulted == true) _initialization = null;
    }

    /// <summary>Terminal, idempotent shutdown. The application lifetime owner explicitly calls this on exit.</summary>
    internal Task ShutdownAsync()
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
                services.InternetP2P?.Dispose();
                if (services.DeviceLink is not null) await services.DeviceLink.DisposeAsync().ConfigureAwait(false);
                if (_kernelServices is not null) await _kernelServices.DisposeAsync().ConfigureAwait(false);
            });
        }
    }

    private async Task InitializeKernelServicesAsync()
    {
        var graph = await LauncherKernelServices.StartAsync(LauncherPaths.DataDir, () => services.Settings).ConfigureAwait(false);
        _kernelServices = graph;
        services.Kernel = graph.Kernel;
        services.Download = graph.Download;
        services.ResourceCache = graph.ResourceCache;
        services.Manifest = graph.Manifest;
        services.Skins = graph.Skins;
    }

    private async Task InitializePluginRuntimeAsync()
    {
        var graph = _kernelServices ?? throw new InvalidOperationException("内核服务图尚未初始化。");
        var version = typeof(AppServices).Assembly.GetName().Version ?? new Version(0, 0, 0);
        services.PluginHost = graph.CreatePluginHost($"{version.Major}.{version.Minor}.{version.Build}",
            LauncherPaths.PluginLogsDir, Path.Combine(AppContext.BaseDirectory, "Assets", "pluginsdk", "starcloud_host.py"),
            new PluginHostServices
            {
                Settings = () => services.Settings,
                Manifest = services.Manifest,
                Installer = services.Installer,
                Download = services.Download,
                Accounts = services.Accounts,
                LaunchAccount = services.LaunchAccount,
                Tasks = TaskCenterService.Instance,
                // Shared Nova write execution and a native UI bridge are not supplied by this service graph yet.
                // Keep them absent rather than providing a stub that reports success.
                Tools = null,
                Bridge = null,
                SaveSettings = null,
            });
        graph.BindPluginPage(services.PluginHost);
        // 启动时把外部插件真正登记进内核，并按统一状态恢复已启用项。
        await graph.RegisterExternalPluginsAsync(LauncherPaths.DataDir).ConfigureAwait(false);
    }
}
