// 设置页回归：Java 运行时领域出现第二个提供者（如 macOS JRE 插件）时，服务页自动列出并可切换。

using Starcloud.App.Views;
using Starcloud.Core.Services;
using Starcloud.Stellaria.Kernel;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Stellaria.Kernel.Plugins;
using Xunit;

namespace Starcloud.App.Tests;

public class JavaRuntimeSetupPageTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "sc-java-runtime-page-tests", Guid.NewGuid().ToString("N"));

    public JavaRuntimeSetupPageTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task 服务页_列出Java运行时领域并可切换提供者()
    {
        var kernel = new KernelHost(new KernelOptions { DataRoot = _dir });
        try
        {
            kernel.Register(BuiltinDownloadPlugin.Descriptor, _ => new BuiltinDownloadPlugin(() => new LauncherSettings()));
            kernel.Register(BuiltinJavaRuntimePlugin.Descriptor, _ => new BuiltinJavaRuntimePlugin());
            kernel.Register(new PluginDescriptor
            {
                Id = "macos.zulu-jre",
                Name = "macOS Zulu JRE",
                Kind = PluginKind.Engine,
                Domains = [PluginDomains.JavaRuntime],
                Provides = [typeof(IJavaRuntimeProvider)],
            }, ctx => new DelegatePlugin(() => ctx.Services.Add<IJavaRuntimeProvider>(new FakeProvider())));

            await kernel.StartAsync();

            var model = new ServicesPageModel();
            model.Reload(kernel);

            var row = Assert.Single(model.Rows, r => r.Title == "Java 运行时");
            Assert.True(row.CanSelect);
            Assert.Contains(BuiltinJavaRuntimePlugin.PluginId, row.Providers);
            Assert.Contains("macos.zulu-jre", row.Providers);

            row.SelectedProvider = BuiltinJavaRuntimePlugin.PluginId;
            Assert.Equal(BuiltinJavaRuntimePlugin.PluginId, kernel.SelectedProvider(typeof(IJavaRuntimeProvider)));
            row.SelectedProvider = "macos.zulu-jre";
            Assert.Equal("macos.zulu-jre", kernel.SelectedProvider(typeof(IJavaRuntimeProvider)));
            Assert.Contains("macos.zulu-jre", row.CurrentText);
        }
        finally { await kernel.StopAsync(); }
    }

    private sealed class FakeProvider : IJavaRuntimeProvider
    {
        public string Id => "macos.zulu-jre";
        public string DisplayName => "macOS Zulu JRE";
        public bool CanProvide(JavaRuntimeRequest request) => request.Os == "mac";
        public Task<JavaRuntimeInstall> EnsureRuntimeAsync(JavaRuntimeRequest request,
            IProgress<BatchProgress>? progress = null, CancellationToken ct = default) =>
            Task.FromResult(new JavaRuntimeInstall("/tmp/java", request.MajorVersion, "fake", Id));
    }

    private sealed class DelegatePlugin(Action init) : IPlugin
    {
        public Task InitializeAsync(IPluginContext context, CancellationToken ct = default)
        {
            init();
            return Task.CompletedTask;
        }
        public Task ShutdownAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
}
