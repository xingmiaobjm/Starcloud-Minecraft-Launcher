using Starcloud.App.Shell;
using Starcloud.Launcher.Contracts;
using Xunit;

namespace Starcloud.App.Tests;

public class LauncherContractsDependencyTests
{
    [Fact]
    public void 外壳插件依赖启动器契约插件()
    {
        Assert.True(BuiltinShellPlugin.Descriptor.Depends.ContainsKey(LauncherContractsPlugin.PluginId));
    }
}
