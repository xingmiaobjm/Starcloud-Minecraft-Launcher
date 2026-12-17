// .netplug 全链路回归：包校验 → 内核登记 → 独立 ALC 加载 → 提供契约 → 停用可回收。
//
// 测试用的程序集插件由 tests/fixtures/DotnetPluginFixture 构建，只复制 DLL、不被测试工程引用；
// 因此能真正验证「插件依赖自己的 ALC、宿主程序集共享、卸载后类型不残留」。

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using Starcloud.Core.Plugins;
using Starcloud.Core.Plugins.Adapters;
using Starcloud.Core.Plugins.Dotnet;
using Starcloud.Stellaria.Kernel;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Stellaria.Kernel.Plugins;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class DotnetPluginLoadingTests : IDisposable
{
    private const string PluginId = "test.fixture.java";
    private const string LauncherVersion = "1.0.0";
    private const string FixtureType = "DotnetPluginFixture.FixtureJavaRuntimePlugin";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "sc-netplug-tests", Guid.NewGuid().ToString("N"));

    public DotnetPluginLoadingTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
        GC.SuppressFinalize(this);
    }

    private static string FixtureDll => Path.Combine(AppContext.BaseDirectory, "fixtures", "DotnetPluginFixture.dll");

    [Fact]
    public void 扫描_识别netplug包_映射Java运行时领域()
    {
        var packageDir = StagePackage();

        var candidates = ExternalPluginCatalog.Scan(Path.Combine(_root, "plugins"), LauncherVersion);

        var candidate = Assert.Single(candidates, c => c.Id == PluginId);
        Assert.Equal(PluginOrigin.Dotnet, candidate.Origin);
        Assert.Equal(PluginTrust.Unsigned, candidate.Trust);
        Assert.Null(candidate.ValidationError);
        Assert.True(candidate.Runnable);
        Assert.Contains(typeof(IJavaRuntimeProvider), candidate.Descriptor.Provides);
        Assert.Contains(PluginDomains.JavaRuntime, candidate.Descriptor.Domains);
        Assert.Equal(packageDir, candidate.Directory);
    }

    [Fact]
    public async Task 激活_从独立ALC加载并提供契约_停用后可回收()
    {
        var packageDir = StagePackage();
        var kernel = new KernelHost(new KernelOptions { DataRoot = _root });
        try
        {
            // 插件引用必须只在辅助方法的栈帧里存在：Debug 下 JIT 会把局部变量
            // 的活跃区间拉到方法结束，测试方法自己的栈槽会把 ALC 钉住（探针验证过）。
            var refs = await ActivateAndReleaseAsync(kernel, packageDir);

            Assert.True(refs.EntryBeforeDeactivate);
            Assert.True(refs.EntryAfterDeactivate);
            Assert.False(kernel.TryGet<IJavaRuntimeProvider>(out _));

            CollectUntilCollected(refs.Context, refs.Assembly, refs.Entry, refs.Provider);

            Assert.False(refs.Provider.IsAlive);
            Assert.False(refs.Entry.IsAlive);
            Assert.False(refs.Assembly.IsAlive);
            Assert.False(refs.Context.IsAlive);
        }
        finally
        {
            await kernel.StopAsync();
        }
    }

    private sealed record ActivationRefs(
        WeakReference Context,
        WeakReference Assembly,
        WeakReference Entry,
        WeakReference Provider,
        bool EntryBeforeDeactivate,
        bool EntryAfterDeactivate);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<ActivationRefs> ActivateAndReleaseAsync(KernelHost kernel, string packageDir)
    {
        var manifest = PluginManifest.ParseFile(Path.Combine(packageDir, "manifest.json"))!;
        DotnetPluginAdapter? adapter = null;
        kernel.Register(DotnetPluginPackage.ToDescriptor(manifest, PluginTrust.Unsigned), _ =>
        {
            adapter = new DotnetPluginAdapter(manifest, packageDir);
            return adapter;
        });

        var provider = kernel.Get<IJavaRuntimeProvider>();
        Assert.Equal("java.fixture", provider.Id);
        Assert.NotNull(adapter!.Entry);

        // ALC 与插件实例都必须在停用后失去强引用。
        var contextRef = CaptureContext(provider);
        var assemblyRef = new WeakReference(provider.GetType().Assembly);
        var entryRef = new WeakReference(adapter.Entry!);
        var providerRef = new WeakReference(provider);
        var before = adapter.Entry is not null;
        provider = null;

        await kernel.DeactivateAsync(PluginId);

        var after = adapter.Entry is null;
        adapter = null;
        return new ActivationRefs(contextRef, assemblyRef, entryRef, providerRef, before, after);
    }

    [Fact]
    public async Task 激活_入口程序集缺失_给出明确错误()
    {
        var packageDir = StagePackage(entryAssembly: "Missing.dll");

        var error = await ActivationErrorAsync(packageDir);
        Assert.Contains("缺少入口程序集", error);
    }

    [Fact]
    public async Task 激活_入口类型未实现IPlugin_拒绝加载()
    {
        var packageDir = StagePackage(entryType: "DotnetPluginFixture.FixtureNotAPlugin");

        var error = await ActivationErrorAsync(packageDir);
        Assert.Contains("未实现 IPlugin", error);
    }

    [Fact]
    public void 清单_dotnet必须声明entry与引擎区间()
    {
        var manifest = new PluginManifest
        {
            Id = PluginId,
            Name = "fixture",
            Version = "1.0.0",
            ApiVersion = "2.0",
            Runtime = "dotnet",
        };

        var errors = manifest.Validate(LauncherVersion);

        Assert.Contains(errors, e => e.Contains("entry.assembly"));
        Assert.Contains(errors, e => e.Contains("entry.type"));
        Assert.Contains(errors, e => e.Contains("engines.starcloud"));
    }

    [Fact]
    public void 清单_拒绝越界入口与不支持api()
    {
        var unsupported = new PluginManifest
        {
            Id = PluginId,
            Name = "fixture",
            Version = "1.0.0",
            ApiVersion = "3.0",
            Runtime = "dotnet",
        };
        Assert.Contains(unsupported.Validate(LauncherVersion), e => e.Contains("apiVersion"));

        var escaping = new PluginManifest
        {
            Id = PluginId,
            Name = "fixture",
            Version = "1.0.0",
            ApiVersion = "2.0",
            Runtime = "dotnet",
            Entry = new PluginEntry { Assembly = "../evil.dll", Type = FixtureType },
            Engines = new PluginEngines { Starcloud = ">=0.1.0" },
        };
        Assert.Contains(escaping.Validate(LauncherVersion), e => e.Contains("entry.assembly"));
    }

    [Fact]
    public void 包_入口路径越出目录时拒绝()
    {
        var dir = Path.Combine(_root, "escape");
        Directory.CreateDirectory(dir);
        var manifest = new PluginManifest
        {
            Id = PluginId,
            Name = "fixture",
            Version = "1.0.0",
            ApiVersion = "2.0",
            Runtime = "dotnet",
            Entry = new PluginEntry { Assembly = "../outside.dll", Type = FixtureType },
            Engines = new PluginEngines { Starcloud = ">=0.1.0" },
        };

        Assert.False(DotnetPluginPackage.TryOpen(dir, manifest, out _, out var error));
        Assert.Contains("entry.assembly", error);
    }

    // ── 工具 ──

    private async Task<string> ActivationErrorAsync(string packageDir)
    {
        var manifest = PluginManifest.ParseFile(Path.Combine(packageDir, "manifest.json"))!;
        var kernel = new KernelHost(new KernelOptions { DataRoot = _root });
        try
        {
            kernel.Register(DotnetPluginPackage.ToDescriptor(manifest, PluginTrust.Unsigned),
                _ => new DotnetPluginAdapter(manifest, packageDir));

            Assert.False(await kernel.ActivateAsync(PluginId));
            return kernel.Plugins.Single(p => p.Descriptor.Id == PluginId).Error ?? "";
        }
        finally
        {
            await kernel.StopAsync();
        }
    }

    /// <summary>在临时 plugins/unpacked/&lt;id&gt; 里造一个真实包（DLL + 清单 + 完整性）。</summary>
    private string StagePackage(string entryAssembly = "DotnetPluginFixture.dll", string entryType = FixtureType)
    {
        var pluginsRoot = Path.Combine(_root, "plugins");
        var dir = Path.Combine(pluginsRoot, "unpacked", PluginId);
        Directory.CreateDirectory(dir);
        File.Copy(FixtureDll, Path.Combine(dir, "DotnetPluginFixture.dll"), overwrite: true);

        var manifest = new
        {
            id = PluginId,
            name = "测试 Java 运行时",
            version = "1.0.0",
            apiVersion = "2.0",
            author = "tests",
            runtime = "dotnet",
            entry = new { assembly = entryAssembly, type = entryType },
            engines = new { starcloud = ">=0.1.0" },
            domains = new[] { PluginDomains.JavaRuntime },
            permissions = Array.Empty<string>(),
        };
        File.WriteAllText(Path.Combine(dir, "manifest.json"), JsonSerializer.Serialize(manifest));

        var integrity = PluginIntegrity.Compute(dir, PluginId, "1.0.0");
        File.WriteAllText(Path.Combine(dir, PluginIntegrity.FileName), JsonSerializer.Serialize(integrity));
        return dir;
    }

    /// <summary>卸载是异步完成的：强制多轮阻塞 GC 后再断言弱引用。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CollectUntilCollected(params WeakReference[] refs)
    {
        for (var i = 0; i < 20; i++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            if (!refs.Any(r => r.IsAlive)) return;
            Thread.Sleep(10);
        }
    }

    /// <summary>在独立方法里取 ALC 弱引用，避免测试方法的局部变量把上下文钉住。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CaptureContext(IJavaRuntimeProvider provider)
    {
        var context = AssemblyLoadContext.GetLoadContext(provider.GetType().Assembly);
        Assert.NotNull(context);
        Assert.NotSame(AssemblyLoadContext.Default, context);
        return new WeakReference(context);
    }
}
