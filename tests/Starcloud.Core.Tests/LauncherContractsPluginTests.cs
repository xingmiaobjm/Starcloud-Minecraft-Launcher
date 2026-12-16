// 启动器契约插件回归：启动器契约不再挂在通用内核程序集里，
// 并且所有由组合根登记的启动器插件都声明依赖 starcloud.launcher-contracts。

using Starcloud.Core.Services;
using Starcloud.Launcher.Contracts;
using Starcloud.Stellaria.Kernel;
using Xunit;

namespace Starcloud.Core.Tests;

public class LauncherContractsPluginTests
{
    [Fact]
    public void 启动器契约已从内核迁到独立插件程序集()
    {
        Assert.Equal("Starcloud.LauncherContracts", typeof(ILaunchProfile).Assembly.GetName().Name);
        Assert.Equal("Starcloud.LauncherContracts", typeof(IRenderBackend).Assembly.GetName().Name);
        Assert.Equal("Starcloud.LauncherContracts", typeof(IRendererCatalog).Assembly.GetName().Name);
        Assert.Equal("Starcloud.LauncherContracts", typeof(IInputMapping).Assembly.GetName().Name);

        var kernelAssembly = typeof(KernelHost).Assembly;
        Assert.Null(kernelAssembly.GetType("Starcloud.Stellaria.Kernel.Contracts.ILaunchProfile"));
        Assert.Null(kernelAssembly.GetType("Starcloud.Stellaria.Kernel.Contracts.IRenderBackend"));
        Assert.Null(kernelAssembly.GetType("Starcloud.Stellaria.Kernel.Contracts.IRendererCatalog"));
        Assert.Null(kernelAssembly.GetType("Starcloud.Stellaria.Kernel.Contracts.IInputMapping"));
    }

    [Fact]
    public void 组合根登记的所有启动器插件都依赖契约插件()
    {
        var root = Path.Combine(Path.GetTempPath(), "sc-contracts-" + Guid.NewGuid().ToString("N"));
        try
        {
            var kernel = KernelComposition.Create(new KernelCompositionOptions
            {
                DataRoot = root,
                Platform = "windows-x64",
                Settings = () => new LauncherSettings(),
                IncludeDesktopHost = true,
            });

            var descriptors = kernel.Plugins.Select(p => p.Descriptor).ToList();
            var contracts = Assert.Single(descriptors, d => d.Id == LauncherContractsPlugin.PluginId);
            Assert.Equal(LauncherContractsPlugin.PluginVersion, contracts.Version);

            var launcherPlugins = descriptors
                .Where(d => d.Id != LauncherContractsPlugin.PluginId)
                .ToList();
            Assert.NotEmpty(launcherPlugins);
            foreach (var descriptor in launcherPlugins)
            {
                Assert.True(
                    descriptor.Depends.ContainsKey(LauncherContractsPlugin.PluginId),
                    $"{descriptor.Id} 未声明依赖 {LauncherContractsPlugin.PluginId}");
            }
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
