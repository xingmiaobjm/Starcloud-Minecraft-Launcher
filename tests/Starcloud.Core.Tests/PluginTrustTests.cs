// 插件信任与权限裁决测试（对应 README「插件信任与执行权限」一节）。
//
// 关键不变量：
//   ① 内核没有「内置即全权」——随包分发只影响分发方式，不影响权限；
//   ② 最高执行权限只给通过官方签名校验的插件；
//   ③ 未签名插件拿不到宿主信任级能力；
//   ④ 加载路径必须重新校验整包完整性（装完改代码不能绕过）。

using Starcloud.Stellaria.Kernel;
using Starcloud.Stellaria.Kernel.Contracts;
using Xunit;

namespace Starcloud.Core.Tests;

public class PluginTrustTests : IDisposable
{
    private readonly string _dir;

    public PluginTrustTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "sc-trust-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* 测试清理可忽略 */ }
        GC.SuppressFinalize(this);
    }

    private KernelHost NewKernel(bool allowTrusted = true, params Type[] trustedContracts)
        => new(new KernelOptions
        {
            DataRoot = _dir,
            AllowTrustedHostPlugins = allowTrusted,
            TrustedContracts = new HashSet<Type>(trustedContracts),
        });

    private interface IHostFs { string Read(string path); }
    private sealed class HostFs : IHostFs { public string Read(string path) => "host"; }

    private sealed class Ping { }

    // ── ① 没有「内置即全权」──

    [Fact]
    public void 随包分发不等于全权_未签名插件拿不到宿主信任能力()
    {
        var grant = new PluginGrant
        {
            Trust = PluginTrust.Unsigned,
            Declared = ["host.fs.read", "launcher:ui_panel"],
        };
        var resolved = grant.Resolve();

        Assert.DoesNotContain("host.fs.read", resolved);   // 宿主信任级被剔除
        Assert.Contains("launcher:ui_panel", resolved);     // 白名单内能力保留
        Assert.False(grant.IsTrustedHost);
    }

    [Fact]
    public void 未签名插件声明通配符也不能拿到全权()
    {
        var grant = new PluginGrant { Trust = PluginTrust.Unsigned, Declared = ["*"] };
        Assert.Empty(grant.Resolve());
        Assert.False(grant.IsTrustedHost);
    }

    [Fact]
    public void 官方签名插件拥有最高执行权限()
    {
        var grant = new PluginGrant
        {
            Trust = PluginTrust.Verified,
            Declared = [],
            AllowTrustedHost = true,
        };
        Assert.True(grant.IsTrustedHost);
        Assert.True(grant.CanUse("host.fs.read"));
        Assert.True(grant.CanUse("launcher:ui_panel"));
    }

    [Fact]
    public void 签名无效的插件拿不到任何权限()
    {
        var grant = new PluginGrant { Trust = PluginTrust.Invalid, Declared = ["launcher:ui_panel"] };
        Assert.Empty(grant.Resolve());
        Assert.False(grant.IsTrustedHost);
    }

    [Fact]
    public void 宿主未开启信任时签名插件也不拿宿主能力()
    {
        var grant = new PluginGrant
        {
            Trust = PluginTrust.Verified,
            Declared = ["host.fs.read"],
            AllowTrustedHost = false,   // 宿主没开开关
        };
        Assert.False(grant.IsTrustedHost);
        Assert.DoesNotContain("host.fs.read", grant.Resolve());
    }

    // ── ② 内核能力门控 ──

    [Fact]
    public async Task 未签名插件不能注册宿主信任级契约()
    {
        var kernel = NewKernel(allowTrusted: true, trustedContracts: [typeof(IHostFs)]);
        try
        {
            kernel.Register(new PluginDescriptor
            {
                Id = "untrusted.plugin",
                Name = "未签名插件",
                Trust = PluginTrust.Unsigned,
                Permissions = ["host.fs.read"],
            }, ctx => new DelegatePlugin(() => ctx.Services.Add<IHostFs>(new HostFs())));

            var activated = await kernel.ActivateAsync("untrusted.plugin");
            Assert.False(activated);
            Assert.Contains("宿主信任", kernel.Plugins.Single(p => p.Descriptor.Id == "untrusted.plugin").Error);
        }
        finally { await kernel.StopAsync(); }
    }

    [Fact]
    public async Task 官方签名插件可以注册宿主信任级契约()
    {
        var kernel = NewKernel(allowTrusted: true, trustedContracts: [typeof(IHostFs)]);
        try
        {
            kernel.Register(new PluginDescriptor
            {
                Id = "signed.plugin",
                Name = "签名插件",
                Trust = PluginTrust.Verified,
                Permissions = ["host.fs.read"],
            }, ctx => new DelegatePlugin(() => ctx.Services.Add<IHostFs>(new HostFs())));

            Assert.True(await kernel.ActivateAsync("signed.plugin"));
            Assert.True(kernel.Services.TryGet<IHostFs>(out _));
        }
        finally { await kernel.StopAsync(); }
    }

    [Fact]
    public async Task 未签名插件不能挂UI贡献点()
    {
        var kernel = NewKernel();
        try
        {
            kernel.Register(new PluginDescriptor
            {
                Id = "no.ui.plugin",
                Name = "无UI权限",
                Trust = PluginTrust.Unsigned,
                Permissions = [KernelPermissions.Events],   // 只有事件权限
            }, ctx => new DelegatePlugin(() =>
                ctx.Contributions.Add(new Contribution(ContributionKind.NavItem, ctx.Descriptor.Id, "x", "示例"))));

            var activated = await kernel.ActivateAsync("no.ui.plugin");
            Assert.False(activated);
            Assert.Contains("ui_panel", kernel.Plugins.Single(p => p.Descriptor.Id == "no.ui.plugin").Error);
        }
        finally { await kernel.StopAsync(); }
    }

    [Fact]
    public async Task 未签名插件不能订阅事件()
    {
        var kernel = NewKernel();
        try
        {
            kernel.Register(new PluginDescriptor
            {
                Id = "no.events.plugin",
                Name = "无事件权限",
                Trust = PluginTrust.Unsigned,
                Permissions = [KernelPermissions.UiPanel],
            }, ctx => new DelegatePlugin(() => ctx.Subscribe<Ping>(_ => { })));

            var activated = await kernel.ActivateAsync("no.events.plugin");
            Assert.False(activated);
            Assert.Contains("events", kernel.Plugins.Single(p => p.Descriptor.Id == "no.events.plugin").Error);
        }
        finally { await kernel.StopAsync(); }
    }

    [Fact]
    public async Task 未签名插件不能冒充别的插件挂贡献()
    {
        var kernel = NewKernel();
        try
        {
            kernel.Register(new PluginDescriptor
            {
                Id = "impostor.plugin",
                Name = "冒充者",
                Trust = PluginTrust.Verified,
                Permissions = [KernelPermissions.UiPanel],
            }, ctx => new DelegatePlugin(() =>
                ctx.Contributions.Add(new Contribution(ContributionKind.NavItem, "other.plugin", "x", "示例"))));

            var activated = await kernel.ActivateAsync("impostor.plugin");
            Assert.False(activated);
            Assert.Contains("其它插件", kernel.Plugins.Single(p => p.Descriptor.Id == "impostor.plugin").Error);
        }
        finally { await kernel.StopAsync(); }
    }

    // ── ③ API 版本模型统一 ──

    [Fact]
    public void 内核接受插件规范声明的API版本()
    {
        Assert.Contains("1.0", KernelVersion.SupportedApiVersions);
        Assert.Contains("2.0", KernelVersion.SupportedApiVersions);
        Assert.Equal("2.0", KernelVersion.ApiVersion);
    }

    [Fact]
    public void 未来API版本被拒绝()
    {
        var kernel = NewKernel();
        try
        {
            var ex = Assert.Throws<KernelException>(() =>
                kernel.Register(new PluginDescriptor
                {
                    Id = "future.plugin",
                    Name = "未来插件",
                    ApiVersion = "99.0",
                }, _ => new DelegatePlugin(() => { })));
            Assert.Contains("apiVersion", ex.Message);
        }
        finally { kernel.StopAsync().GetAwaiter().GetResult(); }
    }

    private sealed class DelegatePlugin(Action init) : IPlugin
    {
        private readonly Action _init = init;
        public Task InitializeAsync(IPluginContext context, CancellationToken ct = default)
        {
            _init();
            return Task.CompletedTask;
        }
        public Task ShutdownAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
}
