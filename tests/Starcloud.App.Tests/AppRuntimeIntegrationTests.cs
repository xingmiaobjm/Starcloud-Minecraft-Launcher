using Avalonia.Headless.XUnit;
using Starcloud.App.Services;
using Starcloud.App.Views;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class AppRuntimeIntegrationTests
{
    [AvaloniaFact]
    public async Task Production_app_initialization_publishes_the_shared_kernel_and_plugin_host()
    {
        await AppServices.InitializeAsync();
        var services = AppServices.Instance;
        Assert.Same(services.Download, services.Kernel.Get<DownloadService>());
        Assert.Same(services.ResourceCache, services.Kernel.Get<ResourceCacheService>());
        Assert.Same(services.Manifest, services.Kernel.Get<ManifestService>());
        Assert.Same(services.Skins, services.Kernel.Get<ISkinLibrary>());
        Assert.Same(services.Kernel, PluginsPageRuntimeBinding.Current?.Kernel);
        Assert.Same(services.PluginHost, PluginsPageRuntimeBinding.Current?.Host);
        Assert.Same(services.Download, services.PluginHost.Services!.Download);
        Assert.Same(services.Accounts, services.PluginHost.Services.Accounts);
        Assert.NotEmpty(services.Kernel.Plugins);
        var kernel = services.Kernel;
        await AppServices.InitializeAsync();
        Assert.Same(kernel, services.Kernel);
    }
}
