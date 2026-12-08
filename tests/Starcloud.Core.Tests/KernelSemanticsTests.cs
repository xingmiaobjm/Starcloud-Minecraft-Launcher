// 内核依赖语义：apiVersion 门槛 / ProviderOf 与 Get 一致 / GetAll 激活全部 / 禁用真撤服务。
//
// 这几条是"依赖关系处理好"的底线：插件能声明版本、能被正确选中、能被彻底关掉。

using Starcloud.Stellaria.Kernel;
using Xunit;

namespace Starcloud.Core.Tests;

public class KernelSemanticsTests
{
    private interface IThing { string Name { get; } }
    private sealed class Thing(string name) : IThing { public string Name => name; }

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sc-kernel-sem-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static KernelHost NewKernel() => new(new KernelOptions { DataRoot = TempDir() });

    [Fact]
    public void ApiVersion_同主版本且次版本不高于内核才接受()
    {
        var kernel = NewKernel();
        Assert.Throws<KernelException>(() => kernel.Register(
            new PluginDescriptor { Id = "p.future", Name = "未来", ApiVersion = "99.0" },
            _ => new Noop()));
        Assert.Throws<KernelException>(() => kernel.Register(
            new PluginDescriptor { Id = "p.bad", Name = "坏版本", ApiVersion = "not-a-version" },
            _ => new Noop()));

        kernel.Register(
            new PluginDescriptor { Id = "p.ok", Name = "同版本", ApiVersion = KernelVersion.ApiVersion },
            _ => new Noop());
        Assert.Single(kernel.Plugins);
    }

    [Fact]
    public async Task ProviderOf_与Get选中同一个实现()
    {
        var kernel = NewKernel();
        kernel.Register(new PluginDescriptor
        {
            Id = "p.low",
            Name = "低",
            Provides = [typeof(IThing)],
            Activation = PluginActivation.Lazy,
        }, ctx => new AddThing(ctx, "低", priority: 10));
        kernel.Register(new PluginDescriptor
        {
            Id = "p.high",
            Name = "高",
            Provides = [typeof(IThing)],
            Activation = PluginActivation.Lazy,
        }, ctx => new AddThing(ctx, "高", priority: 50));

        var winner = kernel.Get<IThing>();
        Assert.Equal("高", winner.Name);
        Assert.Equal("p.high", kernel.ProviderOf(typeof(IThing))!.Descriptor.Id);
    }

    [Fact]
    public async Task GetAllAsync_激活全部提供者()
    {
        var kernel = NewKernel();
        foreach (var id in new[] { "p.a", "p.b" })
            kernel.Register(new PluginDescriptor
            {
                Id = id,
                Name = id,
                Provides = [typeof(IThing)],
                Activation = PluginActivation.Lazy,
            }, ctx => new AddThing(ctx, id, priority: 0));

        var all = await kernel.GetAllAsync<IThing>();
        Assert.Equal(2, all.Count);
        Assert.All(kernel.Plugins, p => Assert.Equal(PluginState.Active, p.State));
    }

    [Fact]
    public async Task DisableAsync_停用插件并撤下服务()
    {
        var kernel = NewKernel();
        kernel.Register(new PluginDescriptor
        {
            Id = "p.thing",
            Name = "服务",
            Provides = [typeof(IThing)],
        }, ctx => new AddThing(ctx, "x", priority: 0));

        await kernel.StartAsync();
        Assert.True(kernel.TryGet<IThing>(out _));

        await kernel.DisableAsync("p.thing");
        Assert.False(kernel.TryGet<IThing>(out _));
        Assert.Equal(PluginState.Disabled, kernel.Plugins.Single().State);

        kernel.Enable("p.thing");
        Assert.Equal(PluginState.Registered, kernel.Plugins.Single().State);
    }

    private sealed class Noop : PluginBase
    {
    }

    private sealed class AddThing(IPluginContext ctx, string name, int priority) : PluginBase
    {
        public override Task InitializeAsync(IPluginContext context, CancellationToken ct = default)
        {
            base.InitializeAsync(context, ct);
            ctx.Services.Add<IThing>(new Thing(name), priority);
            return Task.CompletedTask;
        }
    }
}
