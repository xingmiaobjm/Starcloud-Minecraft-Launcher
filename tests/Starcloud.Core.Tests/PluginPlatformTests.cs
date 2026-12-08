// 平台声明：插件必须能说清"我支持哪些系统/架构"，内核在登记时过滤。
//
// 覆盖三类：族名（windows 匹配 windows-x64）、精确标识（android-arm64）、
// 未声明/通配（* → 不限）。不匹配必须 fail-fast，不能"装了但永远不激活"。

using Starcloud.Stellaria.Kernel;
using Xunit;

namespace Starcloud.Core.Tests;

public class PluginPlatformTests
{
    [Theory]
    [InlineData(new[] { "*" }, "windows-x64", true)]
    [InlineData(new[] { "windows" }, "windows-x64", true)]
    [InlineData(new[] { "windows-x64" }, "windows-x64", true)]
    [InlineData(new[] { "windows-arm64" }, "windows-x64", false)]
    [InlineData(new[] { "linux" }, "windows-x64", false)]
    [InlineData(new[] { "ANDROID" }, "android-arm64", true)]
    [InlineData(new[] { "android-arm64" }, "android-arm64", true)]
    [InlineData(new[] { "android-x64" }, "android-arm64", false)]
    [InlineData(new string[0], "linux-arm64", true)]
    public void Matches_族名与精确标识(string[] declared, string host, bool expected)
    {
        Assert.Equal(expected, PluginPlatforms.Matches(declared, host));
    }

    [Fact]
    public void Unknown_host_means_no_filtering()
    {
        Assert.True(PluginPlatforms.Matches(["windows"], "*"));
        Assert.True(PluginPlatforms.Matches(["windows"], ""));
    }

    [Fact]
    public void Register_在平台不匹配时直接失败()
    {
        var kernel = new KernelHost(new KernelOptions
        {
            DataRoot = TempDir(),
            Platform = "android-arm64",
        });

        var ex = Assert.Throws<KernelException>(() => kernel.Register(
            new PluginDescriptor
            {
                Id = "p.desktop-only",
                Name = "桌面专用",
                Platforms = ["windows", "linux", "macos"],
            },
            _ => new FixedPlugin(() => { })));

        Assert.Contains("android-arm64", ex.Message);
        Assert.Contains("windows", ex.Message);
    }

    [Fact]
    public void Register_族名与通配在任意架构可用()
    {
        var kernel = new KernelHost(new KernelOptions
        {
            DataRoot = TempDir(),
            Platform = "android-arm64",
        });

        kernel.Register(
            new PluginDescriptor { Id = "p.any", Name = "不限", Platforms = ["*"] },
            _ => new FixedPlugin(() => { }));
        kernel.Register(
            new PluginDescriptor { Id = "p.android", Name = "安卓", Platforms = ["android"] },
            _ => new FixedPlugin(() => { }));
        kernel.Register(
            new PluginDescriptor { Id = "p.arm", Name = "安卓 arm64", Platforms = ["android-arm64"] },
            _ => new FixedPlugin(() => { }));

        Assert.Equal(3, kernel.Plugins.Count);
        Assert.Equal("android-arm64", kernel.Platform);
    }

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sc-platform-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private sealed class FixedPlugin(Action initialize) : IPlugin
    {
        public Task InitializeAsync(IPluginContext context, CancellationToken ct = default)
        {
            initialize();
            return Task.CompletedTask;
        }

        public Task ShutdownAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
}
