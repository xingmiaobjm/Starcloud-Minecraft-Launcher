// Java 运行时领域回归：
//   · java.runtime 领域映射到 IJavaRuntimeProvider 契约，内置插件 java.temurin 登记为提供者；
//   · JavaService.DownloadRuntimeAsync 优先使用用户选中的第三方提供者，请求参数完整；
//   · TemurinMirror 支持 JRE 目录/文件名解析（macOS 默认装 JRE）。

using Starcloud.Core.Services;
using Starcloud.Launcher.Contracts;
using Starcloud.Stellaria.Kernel;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Stellaria.Kernel.Plugins;
using Xunit;

namespace Starcloud.Core.Tests;

public class JavaRuntimeProviderTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "sc-java-runtime-tests", Guid.NewGuid().ToString("N"));

    public JavaRuntimeProviderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void Java运行时领域_映射到契约()
    {
        var domain = PluginDomains.Find(PluginDomains.JavaRuntime);
        Assert.NotNull(domain);
        Assert.Equal("java.runtime", domain!.Id);
        Assert.Equal(typeof(IJavaRuntimeProvider), domain.Contract);
        Assert.False(domain.OfficialSignatureOnly);
        Assert.Equal(typeof(IJavaRuntimeProvider), PluginDomains.ContractFor("java.runtime"));
    }

    [Fact]
    public async Task 内置Temurin提供者_登记到内核并可被选中()
    {
        var kernel = new KernelHost(new KernelOptions { DataRoot = _dir });
        try
        {
            kernel.Register(LauncherContractsPlugin.Descriptor, _ => new LauncherContractsPlugin());
            kernel.Register(BuiltinDownloadPlugin.Descriptor, _ => new BuiltinDownloadPlugin(() => new LauncherSettings()));
            kernel.Register(BuiltinJavaRuntimePlugin.Descriptor, _ => new BuiltinJavaRuntimePlugin());

            var provider = new FakeProvider("macos.zulu-jre");
            kernel.Register(new PluginDescriptor
            {
                Id = "macos.zulu-jre",
                Name = "macOS Zulu JRE",
                Kind = PluginKind.Engine,
                Domains = [PluginDomains.JavaRuntime],
                Provides = [typeof(IJavaRuntimeProvider)],
            }, ctx => new DelegatePlugin(() => ctx.Services.Add<IJavaRuntimeProvider>(provider)));

            await kernel.StartAsync();

            var contract = typeof(IJavaRuntimeProvider).FullName!;
            Assert.Contains(BuiltinJavaRuntimePlugin.PluginId, kernel.Providers(contract));
            Assert.Contains("macos.zulu-jre", kernel.Providers(contract));

            // 内置与第三方都出现在提供者列表；用户显式切换后立即生效
            Assert.Equal(2, kernel.Providers(contract).Count);
            kernel.SetProvider(contract, BuiltinJavaRuntimePlugin.PluginId);
            Assert.Equal(BuiltinJavaRuntimePlugin.PluginId, kernel.Get<IJavaRuntimeProvider>().Id);
            Assert.Equal(BuiltinJavaRuntimePlugin.PluginId, JavaService.ResolveProvider(kernel)?.Id);

            kernel.SetProvider(contract, "macos.zulu-jre");
            Assert.Equal("macos.zulu-jre", kernel.Get<IJavaRuntimeProvider>().Id);
            Assert.Equal("macos.zulu-jre", JavaService.ResolveProvider(kernel)?.Id);
        }
        finally { await kernel.StopAsync(); }
    }

    [Fact]
    public async Task 下载运行时_优先走选中的第三方提供者()
    {
        var exe = Path.Combine(_dir, "fake-java");
        await File.WriteAllTextAsync(exe, "fake");
        var provider = new FakeProvider("macos.zulu-jre")
        {
            Result = new JavaRuntimeInstall(exe, 21, "openjdk version \"21.0.4\"", "macos.zulu-jre"),
        };
        var downloader = new DownloadService(() => new LauncherSettings());
        var java = new JavaService(downloader, () => provider);

        var result = await java.DownloadRuntimeAsync(21, progress: null);

        Assert.Equal(exe, result);
        Assert.NotNull(provider.LastRequest);
        Assert.Equal(21, provider.LastRequest!.MajorVersion);
        Assert.Equal(PlatformInfo.AdoptiumOs, provider.LastRequest.Os);
        Assert.Equal(PlatformInfo.AdoptiumArch, provider.LastRequest.Arch);
        Assert.Equal(LauncherPaths.JavaDir, provider.LastRequest.InstallRoot);
        Assert.Equal(OperatingSystem.IsMacOS(), provider.LastRequest.PreferJre);
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public void Temurin提供者_能力矩阵()
    {
        var provider = new TemurinRuntimeProvider(new TemurinRuntimeInstaller(
            new DownloadService(() => new LauncherSettings())));

        Assert.Equal("java.temurin", provider.Id);
        Assert.True(provider.CanProvide(new JavaRuntimeRequest(17, "mac", "aarch64", _dir, true)));
        Assert.True(provider.CanProvide(new JavaRuntimeRequest(21, "windows", "x64", _dir, false)));
        Assert.True(provider.CanProvide(new JavaRuntimeRequest(8, "linux", "x64", _dir, false)));
        Assert.False(provider.CanProvide(new JavaRuntimeRequest(0, "linux", "x64", _dir, false)));
        Assert.False(provider.CanProvide(new JavaRuntimeRequest(21, "mac", "x86", _dir, true)));
        Assert.False(provider.CanProvide(new JavaRuntimeRequest(21, "solaris", "x64", _dir, false)));
    }

    [Fact]
    public void 镜像解析_支持JRE()
    {
        const string html = """
<a href="OpenJDK21U-jdk_aarch64_mac_hotspot_21.0.5_11.tar.gz">jdk</a>
<a href="OpenJDK21U-jre_aarch64_mac_hotspot_21.0.5_11.tar.gz">jre</a>
<a href="OpenJDK21U-jre_aarch64_mac_hotspot_21.0.4_7.tar.gz">jre old</a>
""";
        var url = TemurinMirror.PickLatest(html, 21, "mac", "aarch64", "jre");
        Assert.NotNull(url);
        Assert.EndsWith("OpenJDK21U-jre_aarch64_mac_hotspot_21.0.5_11.tar.gz", url);
        Assert.StartsWith("https://mirrors.tuna.tsinghua.edu.cn/Adoptium/21/jre/aarch64/mac/", url);

        // 默认 imageType=jdk 不误选 JRE 包
        var jdkUrl = TemurinMirror.PickLatest(html, 21, "mac", "aarch64");
        Assert.NotNull(jdkUrl);
        Assert.Contains("OpenJDK21U-jdk_aarch64_mac", jdkUrl);
    }

    [Fact]
    public void 运行时目录名_兼容JRE后缀()
    {
        Assert.Equal(21, JavaService.ParseRuntimeDirMajor("21"));
        Assert.Equal(21, JavaService.ParseRuntimeDirMajor("21-jre"));
        Assert.Equal(0, JavaService.ParseRuntimeDirMajor("custom"));
    }

    private sealed class FakeProvider(string id) : IJavaRuntimeProvider
    {
        public string Id { get; } = id;
        public string DisplayName => "Fake " + Id;
        public JavaRuntimeRequest? LastRequest { get; private set; }
        public JavaRuntimeInstall? Result { get; init; }
        public int Calls { get; private set; }

        public bool CanProvide(JavaRuntimeRequest request) => true;

        public Task<JavaRuntimeInstall> EnsureRuntimeAsync(JavaRuntimeRequest request,
            IProgress<BatchProgress>? progress = null, CancellationToken ct = default)
        {
            Calls++;
            LastRequest = request;
            return Task.FromResult(Result ?? new JavaRuntimeInstall("missing", request.MajorVersion, "fake", Id));
        }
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
