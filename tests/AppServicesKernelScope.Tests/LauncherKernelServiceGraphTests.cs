using System.Runtime.CompilerServices;
using System.Text.Json;
using Starcloud.App.Services;
using Starcloud.App.Views;
using Starcloud.Core.Application.Contracts;
using Starcloud.Stellaria.Kernel;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Stellaria.Kernel.Plugins;
using Starcloud.Core.Plugins;
using Starcloud.Core.Services;
using Xunit;

namespace AppServicesKernelScope.Tests;

public static class KernelScopeData
{
    public static string Root { get; } = Directory.CreateTempSubdirectory("stellaria-kernel-scope-").FullName;
    public static string OriginalPluginState { get; } = "{\"plugins\":{\"com.test.unreviewed\":{\"enabled\":true,\"version\":\"1.0.0\"}}}";
    [ModuleInitializer]
    public static void Initialize()
    {
        Environment.SetEnvironmentVariable("STARCLOUD_DATA_DIR", Root);
        var game = Path.Combine(Root, "minecraft"); Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(Root, "launcher.settings.json"), JsonSerializer.Serialize(new LauncherSettings { DotMinecraft = game }));
        var plugin = Path.Combine(Root, "plugins", "unpacked", "com.test.unreviewed"); Directory.CreateDirectory(plugin);
        File.WriteAllText(Path.Combine(plugin, "manifest.json"), JsonSerializer.Serialize(new PluginManifest
        { Id = "com.test.unreviewed", Name = "Must remain stopped", Author = "Tests", Version = "1.0.0", ApiVersion = "1.0", Permissions = ["launcher:notification"] }));
        File.WriteAllText(Path.Combine(plugin, "main.js"), "function onLoad(ctx) { ctx.ui.notify('not authorized at startup', 'must not execute'); }");
        File.WriteAllText(Path.Combine(Root, "plugins", "plugin-state.json"), OriginalPluginState);
    }
}

public sealed class LauncherKernelServiceGraphTests
{
    [Fact]
    public async Task Concurrent_initialization_uses_one_real_graph_and_binds_the_actual_shared_hosts()
    {
        var app = AppServices.Instance; var first = app.InitializeCoreAsync();
        Assert.Same(first, app.InitializeCoreAsync());
        await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => app.InitializeCoreAsync()));
        Assert.Same(app.Download, app.Kernel.Get<DownloadService>());
        Assert.Same(app.ResourceCache, app.Kernel.Get<ResourceCacheService>());
        Assert.Same(app.Manifest, app.Kernel.Get<ManifestService>());
        Assert.Same(app.Skins, app.Kernel.Get<ISkinLibrary>());
        Assert.Same(app.Kernel, PluginsPageRuntimeBinding.Current?.Kernel);
        Assert.Same(app.PluginHost, PluginsPageRuntimeBinding.Current?.Host);
        var services = Assert.IsType<PluginHostServices>(app.PluginHost.Services);
        Assert.Same(app.Download, services.Download); Assert.Same(app.Manifest, services.Manifest);
        Assert.Same(app.Installer, services.Installer); Assert.Same(app.Accounts, services.Accounts);
        Assert.Same(app.LaunchAccount, services.LaunchAccount); Assert.Same(TaskCenterService.Instance, services.Tasks);
        var kernel = app.Kernel; var host = app.PluginHost; await app.InitializeCoreAsync();
        Assert.Same(kernel, app.Kernel); Assert.Same(host, app.PluginHost);
        Assert.Equal(app.Kernel.Plugins.Count, app.Kernel.Plugins.Select(p => p.Descriptor.Id).Distinct().Count());
    }

    [Fact]
    public async Task Available_builtin_plugins_really_activate_and_publish_their_contracts()
    {
        var settings = new LauncherSettings();
        await using var graph = await LauncherKernelServices.StartAsync(KernelScopeData.Root, () => settings);
        Assert.NotNull(graph.Kernel.Get<IDownloadEngine>()); Assert.NotNull(graph.Kernel.Get<IVersionCatalog>());
        Assert.NotNull(graph.Kernel.Get<IIconCache>()); Assert.NotNull(graph.Kernel.Get<ITranslationEngine>());
        Assert.NotNull(graph.Kernel.Get<ILoaderDetector>());
        Assert.NotNull(graph.Kernel.Get<ILoaderOptionCatalog>());
        Assert.NotNull(graph.Kernel.Get<IVersionInstallCoordinator>());
        Assert.Same(graph.ProjectionLibrary, graph.Kernel.Get<IProjectionLibrary>());
        Assert.Same(graph.Projections, graph.Kernel.Get<IProjectionEngine>());
        Assert.Same(graph.LlmGateway, graph.Kernel.Get<ILlmGateway>());
        Assert.Same(graph.Skins, graph.Kernel.Get<ISkinLibrary>());
        Assert.All(graph.Kernel.Plugins.Where(p => p.Descriptor.Id != BuiltinSaveSyncPlugin.PluginId), p => Assert.Equal(PluginState.Active, p.State));
        Assert.NotEmpty(graph.Kernel.Contributions.Of(ContributionKind.Page));
        Assert.NotEmpty(graph.Kernel.Contributions.Of(ContributionKind.NavItem));
    }

    [Fact]
    public async Task Sidecar_backend_plugin_is_registered_in_desktop_kernel_graph()
    {
        var settings = new LauncherSettings { LaunchSidecarId = "does-not-exist" };
        await using var graph = await LauncherKernelServices.StartAsync(KernelScopeData.Root, () => settings);
        Assert.Contains(graph.Kernel.Plugins, p => p.Descriptor.Id == BuiltinSidecarLaunchPlugin.PluginId);
        // 边车 id 找不到对应插件时不能顶替默认 launch.process。
        Assert.Equal(BuiltinLaunchProcessPlugin.PluginId, graph.Kernel.Get<IGameLaunchBackend>().Id);
    }

    [Fact]
    public async Task Configured_sidecar_plugin_takes_over_desktop_kernel_launch_backend()
    {
        var pluginDir = Path.Combine(KernelScopeData.Root, "plugins", "unpacked", "com.test.sidecar");
        var statePath = Path.Combine(KernelScopeData.Root, "plugins", "plugin-state.json");
        var originalState = File.ReadAllText(statePath);
        Directory.CreateDirectory(pluginDir);
        try
        {
            File.WriteAllText(Path.Combine(pluginDir, "mock-sidecar.bin"), "");
            File.WriteAllText(Path.Combine(pluginDir, "manifest.json"), JsonSerializer.Serialize(new
            {
                id = "com.test.sidecar",
                name = "模拟边车插件",
                version = "1.0.0",
                apiVersion = "2.0",
                author = "tests",
                engines = new { starcloud = ">=0.1.0" },
                contributes = new
                {
                    sidecar = new
                    {
                        id = "test.sidecar",
                        name = "模拟边车",
                        command = "mock-sidecar.bin",
                        protocol = "starcloud.launch.v1",
                    },
                },
            }));
            var settings = new LauncherSettings { LaunchSidecarId = "test.sidecar" };

            // 未启用时未找到边车，必须回落默认 launch.process。
            await using (var disabledGraph = await LauncherKernelServices.StartAsync(KernelScopeData.Root, () => settings))
            {
                Assert.Equal(BuiltinLaunchProcessPlugin.PluginId, disabledGraph.Kernel.Get<IGameLaunchBackend>().Id);
            }

            File.WriteAllText(statePath, "{\"plugins\":{\"com.test.unreviewed\":{\"enabled\":true,\"version\":\"1.0.0\"}," +
                "\"com.test.sidecar\":{\"enabled\":true,\"version\":\"1.0.0\"}}}");

            await using (var enabledGraph = await LauncherKernelServices.StartAsync(KernelScopeData.Root, () => settings))
            {
                Assert.Equal(Starcloud.Core.Services.Launch.SidecarLaunchBackend.BackendId,
                    enabledGraph.Kernel.Get<IGameLaunchBackend>().Id);
            }

            // 禁用后重启内核必须回落 launch.process。
            File.WriteAllText(statePath, "{\"plugins\":{\"com.test.unreviewed\":{\"enabled\":true,\"version\":\"1.0.0\"}," +
                "\"com.test.sidecar\":{\"enabled\":false,\"version\":\"1.0.0\"}}}");
            await using (var disabledAgainGraph = await LauncherKernelServices.StartAsync(KernelScopeData.Root, () => settings))
            {
                Assert.Equal(BuiltinLaunchProcessPlugin.PluginId, disabledAgainGraph.Kernel.Get<IGameLaunchBackend>().Id);
            }
        }
        finally
        {
            File.WriteAllText(statePath, originalState);
            Directory.Delete(pluginDir, recursive: true);
        }
    }

    [Fact]
    public async Task Missing_cross_device_service_stays_registered_without_starting_a_listener()
    {
        await using var graph = await LauncherKernelServices.StartAsync(KernelScopeData.Root, () => new LauncherSettings());
        var sync = Assert.Single(graph.Kernel.Plugins, p => p.Descriptor.Id == BuiltinSaveSyncPlugin.PluginId);
        Assert.Equal(PluginState.Registered, sync.State); Assert.Equal(PluginActivation.Lazy, sync.Descriptor.Activation);
        Assert.True(graph.DeferredPlugins.ContainsKey(sync.Descriptor.Id)); Assert.False(graph.Kernel.TryGet<ISaveSync>(out _));
        Assert.Null(graph.Download.InternetPeerSource);
        Assert.DoesNotContain(graph.Kernel.Services.Snapshot, s => s.Instance.GetType().Name is "DeviceLinkService" or "InternetP2PService" or "SaveSyncService");
    }

    [Fact]
    public async Task Explicit_activation_of_unavailable_sync_reports_a_real_dependency_failure()
    {
        await using var graph = await LauncherKernelServices.StartAsync(KernelScopeData.Root, () => new LauncherSettings());
        Assert.False(await graph.Kernel.ActivateAsync(BuiltinSaveSyncPlugin.PluginId));
        var sync = Assert.Single(graph.Kernel.Plugins, p => p.Descriptor.Id == BuiltinSaveSyncPlugin.PluginId);
        Assert.Equal(PluginState.Failed, sync.State); Assert.Contains("跨设备链路", sync.Error);
        Assert.False(graph.Kernel.TryGet<ISaveSync>(out _));
    }

    [Fact]
    public async Task Startup_registers_and_restores_persisted_enabled_third_party_plugins()
    {
        var app = AppServices.Instance; await app.InitializeCoreAsync();
        // 插件页的统一启停状态是权威来源：重启后已启用插件应恢复运行。
        Assert.True(app.PluginHost.IsLoaded("com.test.unreviewed"));
        Assert.Equal(KernelScopeData.OriginalPluginState, File.ReadAllText(LauncherPaths.PluginStateFile));
        var snapshot = new PluginsPageBackend(LauncherPaths.DataDir, "0.4.0", PluginsPageRuntimeBinding.Current).Scan();
        Assert.Equal(app.Kernel.Plugins.Count, snapshot.KernelRows.Count);
        var plugin = Assert.Single(snapshot.Plugins, p => p.Id == "com.test.unreviewed");
        Assert.True(plugin.ConfiguredEnabled); Assert.True(plugin.Running); Assert.True(plugin.CanToggle);
    }

    [Fact]
    public async Task Settings_replacement_keeps_the_kernel_and_plugin_host_on_the_current_snapshot()
    {
        var app = AppServices.Instance; await app.InitializeCoreAsync();
        var original = app.Settings.ResourceCacheEnabled; var download = app.Download; var manifest = app.Manifest;
        try
        {
            await app.UpdateSettingsAsync(s => s.ResourceCacheEnabled = !original);
            Assert.Equal(!original, app.ResourceCache.Enabled);
            Assert.Equal(!original, app.PluginHost.Services!.Settings().ResourceCacheEnabled);
            Assert.Same(app.Settings, app.PluginHost.Services.Settings()); Assert.Same(download, app.Download); Assert.Same(manifest, app.Manifest);
        }
        finally { await app.UpdateSettingsAsync(s => s.ResourceCacheEnabled = original); }
    }

    [Fact]
    public async Task Existing_disk_lock_still_serializes_settings_updates()
    {
        var app = AppServices.Instance; await app.InitializeCoreAsync(); var original = app.Settings.DownloadMaxRetries;
        try
        {
            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => app.UpdateSettingsAsync(s => s.DownloadMaxRetries++)));
            Assert.Equal(original + 8, (await app.ReadSettingsAsync()).DownloadMaxRetries);
            using var disk = JsonDocument.Parse(File.ReadAllText(LauncherPaths.SettingsFile));
            Assert.Equal(JsonValueKind.Object, disk.RootElement.ValueKind);
        }
        finally { await app.UpdateSettingsAsync(s => s.DownloadMaxRetries = original); }
    }

    [Fact]
    public async Task External_host_is_singleton_for_the_graph_and_rejects_a_second_manifest_service()
    {
        var settings = new LauncherSettings();
        await using var graph = await LauncherKernelServices.StartAsync(KernelScopeData.Root, () => settings);
        var services = new PluginHostServices { Settings = () => settings, Download = graph.Download, Manifest = graph.Manifest };
        var host = graph.CreatePluginHost("0.4.0", Path.Combine(KernelScopeData.Root, "logs"), "unused.py", services);
        Assert.Same(host, graph.CreatePluginHost("0.4.0", "unused", "unused.py", services));
        Assert.Equal(0, host.LoadedCount);
        Assert.Throws<ArgumentException>(() => graph.CreatePluginHost("0.4.0", "unused", "unused.py", services with { Manifest = new ManifestService(graph.Download) }));
    }

    [Fact]
    public async Task Binding_rejects_a_foreign_host_and_disposal_stops_real_kernel_plugins()
    {
        var previous = PluginsPageRuntimeBinding.Current;
        var settings = new LauncherSettings(); var graph = await LauncherKernelServices.StartAsync(KernelScopeData.Root, () => settings);
        try
        {
            using var foreign = new PluginHost("0.4.0", "unused", "unused.py");
            Assert.Throws<ArgumentException>(() => graph.BindPluginPage(foreign));
            var host = graph.CreatePluginHost("0.4.0", Path.Combine(KernelScopeData.Root, "logs"), "unused.py", new PluginHostServices { Settings = () => settings, Download = graph.Download, Manifest = graph.Manifest });
            graph.BindPluginPage(host); Assert.Same(graph.Kernel, PluginsPageRuntimeBinding.Current?.Kernel); Assert.Same(host, PluginsPageRuntimeBinding.Current?.Host);
            await graph.DisposeAsync(); Assert.Null(PluginsPageRuntimeBinding.Current?.Kernel);
            Assert.All(graph.Kernel.Plugins.Where(p => p.Descriptor.Id != BuiltinSaveSyncPlugin.PluginId), p => Assert.Equal(PluginState.Stopped, p.State));
        }
        finally { await graph.DisposeAsync(); PluginsPageRuntimeBinding.Bind(previous?.Kernel, previous?.Host); }
    }

    [Fact]
    public async Task Shutdown_before_initialization_is_terminal_and_does_not_create_services()
    {
        var previous = PluginsPageRuntimeBinding.Current;
        var app = (AppServices)Activator.CreateInstance(typeof(AppServices), nonPublic: true)!;
        var shutdown = app.ShutdownAsync(); Assert.Same(shutdown, app.ShutdownAsync()); await shutdown;
        Assert.Null(app.Kernel); Assert.Null(app.PluginHost); Assert.Same(previous, PluginsPageRuntimeBinding.Current);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => app.InitializeCoreAsync());
        app.RetryInitialization();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => app.InitializeCoreAsync());
    }

    [Fact]
    public async Task Shutdown_waits_for_inflight_initialization_and_stops_the_real_graph_once()
    {
        var previous = PluginsPageRuntimeBinding.Current;
        var app = (AppServices)Activator.CreateInstance(typeof(AppServices), nonPublic: true)!;
        try
        {
            var initialization = app.InitializeCoreAsync(); var shutdown = app.ShutdownAsync();
            Assert.Same(shutdown, app.ShutdownAsync());
            await initialization; await shutdown;
            Assert.NotNull(app.Kernel); Assert.Equal(0, app.PluginHost.LoadedCount);
            Assert.All(app.Kernel.Plugins.Where(p => p.Descriptor.Id != BuiltinSaveSyncPlugin.PluginId), p => Assert.Equal(PluginState.Stopped, p.State));
            Assert.NotSame(app.Kernel, PluginsPageRuntimeBinding.Current?.Kernel);
            await Assert.ThrowsAsync<ObjectDisposedException>(() => app.InitializeCoreAsync());
        }
        finally { await app.ShutdownAsync(); PluginsPageRuntimeBinding.Bind(previous?.Kernel, previous?.Host); }
    }

    [Fact]
    public async Task Binding_cleanup_failure_does_not_skip_kernel_shutdown_and_repeated_disposal_shares_completion()
    {
        var previous = PluginsPageRuntimeBinding.Current; var settings = new LauncherSettings();
        var graph = await LauncherKernelServices.StartAsync(KernelScopeData.Root, () => settings);
        void FailOnUnbind() { if (PluginsPageRuntimeBinding.Current?.Kernel is null) throw new InvalidOperationException("intentional cleanup failure"); }
        try
        {
            var host = graph.CreatePluginHost("0.4.0", Path.Combine(KernelScopeData.Root, "logs"), "unused.py", new PluginHostServices { Settings = () => settings, Download = graph.Download, Manifest = graph.Manifest });
            graph.BindPluginPage(host); PluginsPageRuntimeBinding.Changed += FailOnUnbind;
            var shutdown = graph.DisposeAsync().AsTask(); Assert.Same(shutdown, graph.DisposeAsync().AsTask());
            await Assert.ThrowsAsync<AggregateException>(() => shutdown);
            Assert.All(graph.Kernel.Plugins.Where(p => p.Descriptor.Id != BuiltinSaveSyncPlugin.PluginId), p => Assert.Equal(PluginState.Stopped, p.State));
        }
        finally
        {
            PluginsPageRuntimeBinding.Changed -= FailOnUnbind;
            try { await graph.DisposeAsync(); } catch (AggregateException) { }
            PluginsPageRuntimeBinding.Bind(previous?.Kernel, previous?.Host);
        }
    }

    [Fact]
    public async Task Cancelled_initialization_does_not_publish_a_runtime_binding()
    {
        var previous = PluginsPageRuntimeBinding.Current; using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LauncherKernelServices.StartAsync(KernelScopeData.Root, () => new LauncherSettings(), ct: cancellation.Token));
        Assert.Same(previous, PluginsPageRuntimeBinding.Current);
    }
}
