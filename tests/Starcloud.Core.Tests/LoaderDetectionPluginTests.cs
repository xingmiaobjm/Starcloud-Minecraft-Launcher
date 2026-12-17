using Starcloud.Launcher.Contracts;
using Starcloud.Stellaria.Kernel;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Stellaria.Kernel.Plugins;
using Xunit;

namespace Starcloud.Core.Tests;

public class LoaderDetectionPluginTests
{
    [Fact]
    public async Task 加载器识别作为系统插件注册并激活()
    {
        var root = Path.Combine(Path.GetTempPath(), "sc-loader-plugin-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        var kernel = new KernelHost(new KernelOptions { DataRoot = root });
        try
        {
            kernel.Register(LauncherContractsPlugin.Descriptor, _ => new LauncherContractsPlugin());
            kernel.Register(BuiltinLoaderDetectionPlugin.Descriptor, _ => new BuiltinLoaderDetectionPlugin());
            await kernel.StartAsync();

            var detector = kernel.Get<ILoaderDetector>();
            Assert.NotNull(detector);
            var info = detector.ResolveFromId("fabric-loader-0.15.11-1.20.1");
            Assert.Equal(LoaderKinds.Fabric, info.Kind);
            Assert.Equal("1.20.1", info.McVersion);

            var runtime = Assert.Single(kernel.Plugins, p => p.Descriptor.Id == BuiltinLoaderDetectionPlugin.PluginId);
            Assert.Equal(PluginState.Active, runtime.State);
        }
        finally
        {
            await kernel.StopAsync();
            Directory.Delete(root, true);
        }
    }
}
