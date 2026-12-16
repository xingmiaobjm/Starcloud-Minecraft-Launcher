// 宿主能力插件：桌面实现提供文件/进程/外壳，且必须最先激活；平台不符直接拒绝。

using System.Collections.Generic;
using Starcloud.Launcher.Contracts;
using Starcloud.Stellaria.Kernel;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Stellaria.Kernel.Plugins;
using Xunit;

namespace Starcloud.Core.Tests;

public class HostPluginTests
{
    private static string Temp()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sc-host-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public async Task 桌面宿主最先激活且能力可解析()
    {
        var kernel = new KernelHost(new KernelOptions
        {
            DataRoot = Temp(),
            Platform = "windows-x64",
            ContractAliases = new Dictionary<string, Type>
            {
                ["host.fs"] = typeof(IHostFileSystem),
            },
        });
        kernel.Register(LauncherContractsPlugin.Descriptor, _ => new LauncherContractsPlugin());
        kernel.Register(BuiltinHostPlugin.Descriptor, _ => new BuiltinHostPlugin());
        kernel.Register(new PluginDescriptor
        {
            Id = "feature.needs-host",
            Name = "依赖宿主的插件",
            Requires = new Dictionary<string, string> { ["host.fs"] = "^1.0" },
        }, _ => new Noop());

        await kernel.StartAsync();

        Assert.True(kernel.TryGet<IHostFileSystem>(out var fs));
        Assert.NotNull(fs);
        Assert.True(kernel.TryGet<IHostProcess>(out _));
        Assert.True(kernel.TryGet<IHostShell>(out _));

        var order = kernel.Plan().Order.Select(p => p.Descriptor.Id).ToList();
        Assert.True(order.IndexOf(BuiltinHostPlugin.PluginId) < order.IndexOf("feature.needs-host"));
        Assert.Equal(PluginState.Active,
            kernel.Plugins.Single(p => p.Descriptor.Id == "feature.needs-host").State);
    }

    [Fact]
    public void 桌面宿主不能在安卓平台登记()
    {
        var kernel = new KernelHost(new KernelOptions
        {
            DataRoot = Temp(),
            Platform = "android-arm64",
        });
        Assert.Throws<KernelException>(() =>
            kernel.Register(BuiltinHostPlugin.Descriptor, _ => new BuiltinHostPlugin()));
    }

    private sealed class Noop : PluginBase
    {
    }
}
