// 外部插件进入内核：manifest → PluginDescriptor 映射 + .mclplug 生命周期。

using Starcloud.Stellaria.Kernel;
using Starcloud.Core.Plugins;
using Starcloud.Core.Plugins.Adapters;
using Starcloud.Core.Plugins.Portable;
using Xunit;

namespace Starcloud.Core.Tests;

public class ExternalPluginAdapterTests
{
    private static string Temp()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sc-ext-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void Mclplug_映射为内核描述()
    {
        var manifest = new PluginManifest
        {
            Id = "com.example.hello",
            Name = "Hello",
            Version = "1.2.3",
            Author = "作者",
            Description = "示例",
            Permissions = ["launcher:ui_panel"],
        };

        var descriptor = ExternalPluginAdapters.ToDescriptor(manifest);
        Assert.Equal("com.example.hello", descriptor.Id);
        Assert.Equal("1.2.3", descriptor.Version);
        Assert.Equal(PluginKind.Ui, descriptor.Kind);
        Assert.Equal(PluginActivation.Lazy, descriptor.Activation);
        Assert.False(descriptor.Builtin);
        Assert.Equal([PluginPlatforms.Any], descriptor.Platforms);
        Assert.Contains("launcher:ui_panel", descriptor.Permissions);
        Assert.True(Starcloud.Stellaria.Kernel.PluginVersionRange.Satisfies(descriptor.Version, "^1.0"));
    }

    [Fact]
    public void Scplug_映射为内核描述且保留平台()
    {
        var manifest = new PortablePluginManifest
        {
            SpecVersion = 1,
            ApiVersion = 1,
            Id = "com.example.card",
            Name = "Card",
            Version = "2.0.0-beta",
            Author = "作者",
            Platforms = ["android"],
            Permissions = ["ui.panel"],
        };

        var descriptor = ExternalPluginAdapters.ToDescriptor(manifest);
        Assert.Equal("2.0.0", descriptor.Version);   // 预发布后缀归一化
        Assert.Equal(["android"], descriptor.Platforms);
        Assert.Equal(PluginKind.Ui, descriptor.Kind);
    }

    [Fact]
    public async Task Mclplug_适配器激活即启动_停用即停止()
    {
        var root = Temp();
        try
        {
            var pluginDir = Path.Combine(root, "unpacked", "com.example.hello");
            Directory.CreateDirectory(pluginDir);
            File.WriteAllText(Path.Combine(pluginDir, "main.js"), "function onLoad(ctx) {}");
            var manifest = new PluginManifest
            {
                Id = "com.example.hello",
                Name = "Hello",
                Version = "1.0.0",
                ApiVersion = "1.0",
                Author = "作者",
            };

            using var host = new PluginHost("0.4.0", Path.Combine(root, "logs"), Path.Combine(root, "unused.py"));
            var adapter = new ManifestPluginAdapter(host, manifest, pluginDir);
            var descriptor = ExternalPluginAdapters.ToDescriptor(manifest);

            var kernel = new KernelHost(new KernelOptions { DataRoot = root, Platform = "windows-x64" });
            kernel.Register(descriptor, _ => adapter);
            await kernel.StartAsync();

            // Ui 类懒激活：取一次让它启动
            Assert.Single(kernel.Plan().Order);
            var activated = await kernel.ActivateAsync(manifest.Id);
            Assert.True(activated, kernel.Plugins.Single().Error);
            Assert.True(host.IsLoaded(manifest.Id));

            await kernel.DisableAsync(manifest.Id);
            Assert.False(host.IsLoaded(manifest.Id));
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
}
