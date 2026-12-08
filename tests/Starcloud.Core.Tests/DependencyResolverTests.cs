// 依赖解析：硬依赖/能力契约/可选/冲突/顶替/循环 与确定性顺序。

using System.Collections.Generic;
using Starcloud.Stellaria.Kernel;
using Xunit;

namespace Starcloud.Core.Tests;

public class DependencyResolverTests
{
    private interface IThing { string Name { get; } }
    private sealed class Thing(string name) : IThing { public string Name => name; }

    private static KernelHost NewKernel(out string dir,
        IReadOnlyDictionary<string, string>? selection = null)
    {
        dir = Path.Combine(Path.GetTempPath(), "sc-dep-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return new KernelHost(new KernelOptions
        {
            DataRoot = dir,
            ProviderSelection = selection ?? new Dictionary<string, string>(),
            ContractAliases = new Dictionary<string, Type> { ["thing"] = typeof(IThing) },
        });
    }

    private static PluginDescriptor Descriptor(
        string id,
        PluginKind kind = PluginKind.Engine,
        Dictionary<string, string>? depends = null,
        Dictionary<string, string>? requires = null,
        Dictionary<string, string>? optional = null,
        string[]? conflicts = null,
        string[]? replaces = null,
        string version = "1.0.0")
        => new()
        {
            Id = id,
            Name = id,
            Version = version,
            Kind = kind,
            Depends = depends ?? new Dictionary<string, string>(),
            Requires = requires ?? new Dictionary<string, string>(),
            Optional = optional ?? new Dictionary<string, string>(),
            Conflicts = conflicts ?? [],
            Replaces = replaces ?? [],
        };

    private sealed class Noop : PluginBase { }
    private sealed class Provide(IPluginContext ctx, string name) : PluginBase
    {
        public override Task InitializeAsync(IPluginContext context, CancellationToken ct = default)
        {
            base.InitializeAsync(context, ct);
            ctx.Services.Add<IThing>(new Thing(name));
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task 能力契约_唯一提供者会先激活且依赖者可用()
    {
        var kernel = NewKernel(out var dir);
        try
        {
            kernel.Register(DescriptorWithProvides("p.provider"), ctx => new Provide(ctx, "x"));
            kernel.Register(new PluginDescriptor
            {
                Id = "p.consumer",
                Name = "用能力",
                Requires = new Dictionary<string, string> { ["thing"] = "^1.0" },
            }, _ => new Noop());

            await kernel.StartAsync();
            var order = kernel.Plan().Order.Select(p => p.Descriptor.Id).ToList();
            Assert.True(order.IndexOf("p.provider") < order.IndexOf("p.consumer"));
            Assert.Equal(PluginState.Active, kernel.Plugins.Single(p => p.Descriptor.Id == "p.consumer").State);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task 能力契约_多提供者未选择时拒绝()
    {
        var kernel = NewKernel(out var dir);
        try
        {
            kernel.Register(DescriptorWithProvides("p.a"), ctx => new Provide(ctx, "a"));
            kernel.Register(DescriptorWithProvides("p.b"), ctx => new Provide(ctx, "b"));
            kernel.Register(new PluginDescriptor
            {
                Id = "p.consumer",
                Name = "用能力",
                Requires = new Dictionary<string, string> { ["thing"] = "^1.0" },
            }, _ => new Noop());

            await kernel.StartAsync();
            var consumer = kernel.Plugins.Single(p => p.Descriptor.Id == "p.consumer");
            Assert.Equal(PluginState.Unavailable, consumer.State);
            Assert.Contains("多个提供者", consumer.Error);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task 能力契约_选择后可用()
    {
        var selection = new Dictionary<string, string> { ["thing"] = "p.b" };
        var kernel = NewKernel(out var dir, selection);
        try
        {
            kernel.Register(DescriptorWithProvides("p.a"), ctx => new Provide(ctx, "a"));
            kernel.Register(DescriptorWithProvides("p.b"), ctx => new Provide(ctx, "b"));
            kernel.Register(new PluginDescriptor
            {
                Id = "p.consumer",
                Name = "用能力",
                Requires = new Dictionary<string, string> { ["thing"] = "^1.0" },
            }, _ => new Noop());

            await kernel.StartAsync();
            Assert.Equal(PluginState.Active, kernel.Plugins.Single(p => p.Descriptor.Id == "p.consumer").State);
            Assert.Equal(PluginState.Active, kernel.Plugins.Single(p => p.Descriptor.Id == "p.b").State);
            Assert.Equal("p.b", kernel.ProviderOf(typeof(IThing))?.Descriptor.Id);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task 可选能力缺失只降级()
    {
        var kernel = NewKernel(out var dir);
        try
        {
            kernel.Register(new PluginDescriptor
            {
                Id = "p.optional",
                Name = "可选",
                Optional = new Dictionary<string, string> { ["thing"] = "^1.0" },
            }, _ => new Noop());

            await kernel.StartAsync();
            Assert.Equal(PluginState.Active, kernel.Plugins.Single().State);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task 冲突_注册更晚的一方不可用()
    {
        var kernel = NewKernel(out var dir);
        try
        {
            kernel.Register(Descriptor("p.first", conflicts: ["p.second"]), _ => new Noop());
            kernel.Register(Descriptor("p.second", conflicts: ["p.first"]), _ => new Noop());

            await kernel.StartAsync();
            Assert.Equal(PluginState.Active, kernel.Plugins.Single(p => p.Descriptor.Id == "p.first").State);
            Assert.Equal(PluginState.Unavailable, kernel.Plugins.Single(p => p.Descriptor.Id == "p.second").State);
            Assert.Contains("冲突", kernel.Plugins.Single(p => p.Descriptor.Id == "p.second").Error);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task 顶替_目标不进入计划()
    {
        var kernel = NewKernel(out var dir);
        try
        {
            kernel.Register(Descriptor("p.old"), _ => new Noop());
            kernel.Register(Descriptor("p.new", replaces: ["p.old"]), _ => new Noop());

            await kernel.StartAsync();
            Assert.Equal(PluginState.Active, kernel.Plugins.Single(p => p.Descriptor.Id == "p.new").State);
            Assert.Equal(PluginState.Registered, kernel.Plugins.Single(p => p.Descriptor.Id == "p.old").State);
            Assert.Contains("p.old", kernel.Plan().Replaced);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task 循环依赖_两边都不可用()
    {
        var kernel = NewKernel(out var dir);
        try
        {
            kernel.Register(Descriptor("p.a", depends: new() { ["p.b"] = "*" }), _ => new Noop());
            kernel.Register(Descriptor("p.b", depends: new() { ["p.a"] = "*" }), _ => new Noop());

            await kernel.StartAsync();
            Assert.All(kernel.Plugins, p => Assert.Equal(PluginState.Unavailable, p.State));
            Assert.All(kernel.Plugins, p => Assert.Contains("循环", p.Error));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void 版本区间_支持常见写法()
    {
        Assert.True(PluginVersionRange.Satisfies("1.2.3", "^1.0.0"));
        Assert.False(PluginVersionRange.Satisfies("2.0.0", "^1.0.0"));
        Assert.True(PluginVersionRange.Satisfies("1.2.9", "~1.2.0"));
        Assert.False(PluginVersionRange.Satisfies("1.3.0", "~1.2.0"));
        Assert.True(PluginVersionRange.Satisfies("1.2.3-beta", "1.2.3"));
        Assert.True(PluginVersionRange.Satisfies("2.0.0", ">= 2.0"));
        Assert.False(PluginVersionRange.Satisfies("1.9.9", ">= 2.0"));
        Assert.True(PluginVersionRange.Satisfies("1.0.0", "*"));
        Assert.False(PluginVersionRange.Satisfies("garbage", "^1.0"));
    }

    private static PluginDescriptor DescriptorWithProvides(string id) => new()
    {
        Id = id,
        Name = id,
        Provides = [typeof(IThing)],
    };
}
