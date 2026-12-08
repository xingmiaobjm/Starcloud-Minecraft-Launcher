// 提供者选择测试：设置页切换后，运行中的 Get/TryGet/ProviderOf 必须跟着变。
//
// 这组测试锁定「能改启动后端」的核心行为：
//   · 同一契约两个提供者；
//   · SetProvider 选中谁，Get 就返回谁（不必重启）；
//   · 清空选择后回到注册表默认（后注册/高优先级赢）。

using Starcloud.Stellaria.Kernel;
using Xunit;

namespace Starcloud.Core.Tests;

public class ProviderSelectionTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "sc-provider-tests", Guid.NewGuid().ToString("N"));

    public ProviderSelectionTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
        GC.SuppressFinalize(this);
    }

    private interface IBackend { string Name { get; } }

    private sealed class Backend(string name) : IBackend
    {
        public string Name { get; } = name;
    }

    private KernelHost NewKernel() => new(new KernelOptions { DataRoot = _dir });

    [Fact]
    public async Task 切换提供者后_Get立即返回新实现()
    {
        var kernel = NewKernel();
        try
        {
            kernel.Register(new PluginDescriptor
            {
                Id = "backend.a", Name = "A", Kind = PluginKind.Engine,
                Provides = [typeof(IBackend)],
            }, ctx => new DelegatePlugin(() => ctx.Services.Add<IBackend>(new Backend("A"))));
            kernel.Register(new PluginDescriptor
            {
                Id = "backend.b", Name = "B", Kind = PluginKind.Engine,
                Provides = [typeof(IBackend)],
            }, ctx => new DelegatePlugin(() => ctx.Services.Add<IBackend>(new Backend("B"))));

            await kernel.StartAsync();
            Assert.Equal("B", kernel.Get<IBackend>().Name);   // 默认：后注册赢

            kernel.SetProvider(typeof(IBackend).FullName!, "backend.a");
            Assert.Equal("A", kernel.Get<IBackend>().Name);   // 切换立即生效

            kernel.SetProvider(typeof(IBackend).FullName!, "backend.b");
            Assert.Equal("B", kernel.Get<IBackend>().Name);

            kernel.SetProvider(typeof(IBackend).FullName!, null);
            Assert.Equal("B", kernel.Get<IBackend>().Name);   // 清空回到默认
        }
        finally { await kernel.StopAsync(); }
    }

    [Fact]
    public async Task TryGet在有显式选择时只看选中的提供者()
    {
        var kernel = NewKernel();
        try
        {
            kernel.Register(new PluginDescriptor
            {
                Id = "backend.a", Name = "A", Kind = PluginKind.Engine,
                Provides = [typeof(IBackend)],
            }, ctx => new DelegatePlugin(() => ctx.Services.Add<IBackend>(new Backend("A"))));
            kernel.Register(new PluginDescriptor
            {
                Id = "backend.b", Name = "B", Kind = PluginKind.Engine,
                Provides = [typeof(IBackend)],
            }, ctx => new DelegatePlugin(() => ctx.Services.Add<IBackend>(new Backend("B"))));

            await kernel.StartAsync();
            kernel.SetProvider(typeof(IBackend).FullName!, "backend.a");

            Assert.True(kernel.TryGet<IBackend>(out var picked));
            Assert.Equal("A", picked!.Name);
        }
        finally { await kernel.StopAsync(); }
    }

    [Fact]
    public async Task ProviderOf跟随显式选择()
    {
        var kernel = NewKernel();
        try
        {
            kernel.Register(new PluginDescriptor
            {
                Id = "backend.a", Name = "A", Kind = PluginKind.Engine,
                Provides = [typeof(IBackend)],
            }, ctx => new DelegatePlugin(() => ctx.Services.Add<IBackend>(new Backend("A"))));
            kernel.Register(new PluginDescriptor
            {
                Id = "backend.b", Name = "B", Kind = PluginKind.Engine,
                Provides = [typeof(IBackend)],
            }, ctx => new DelegatePlugin(() => ctx.Services.Add<IBackend>(new Backend("B"))));

            await kernel.StartAsync();
            kernel.SetProvider(typeof(IBackend).FullName!, "backend.a");
            Assert.Equal("backend.a", kernel.ProviderOf(typeof(IBackend))?.Descriptor.Id);
        }
        finally { await kernel.StopAsync(); }
    }

    [Fact]
    public async Task 选中未激活的提供者时Get会懒激活它()
    {
        var kernel = NewKernel();
        try
        {
            kernel.Register(new PluginDescriptor
            {
                Id = "backend.lazy", Name = "Lazy", Kind = PluginKind.Engine,
                Activation = PluginActivation.Lazy,
                Provides = [typeof(IBackend)],
            }, ctx => new DelegatePlugin(() => ctx.Services.Add<IBackend>(new Backend("Lazy"))));
            kernel.Register(new PluginDescriptor
            {
                Id = "backend.eager", Name = "Eager", Kind = PluginKind.Engine,
                Provides = [typeof(IBackend)],
            }, ctx => new DelegatePlugin(() => ctx.Services.Add<IBackend>(new Backend("Eager"))));

            await kernel.StartAsync();
            kernel.SetProvider(typeof(IBackend).FullName!, "backend.lazy");

            Assert.Equal("Lazy", kernel.Get<IBackend>().Name);
            Assert.Equal(PluginState.Active,
                kernel.Plugins.Single(p => p.Descriptor.Id == "backend.lazy").State);
        }
        finally { await kernel.StopAsync(); }
    }

    [Fact]
    public async Task TryGetAsync按选择懒激活后端()
    {
        var kernel = NewKernel();
        try
        {
            kernel.Register(new PluginDescriptor
            {
                Id = "backend.lazy", Name = "Lazy", Kind = PluginKind.Engine,
                Activation = PluginActivation.Lazy,
                Provides = [typeof(IBackend)],
            }, ctx => new DelegatePlugin(() => ctx.Services.Add<IBackend>(new Backend("Lazy"))));
            kernel.Register(new PluginDescriptor
            {
                Id = "backend.eager", Name = "Eager", Kind = PluginKind.Engine,
                Provides = [typeof(IBackend)],
            }, ctx => new DelegatePlugin(() => ctx.Services.Add<IBackend>(new Backend("Eager"))));

            await kernel.StartAsync();
            kernel.SetProvider(typeof(IBackend).FullName!, "backend.lazy");

            var picked = await kernel.TryGetAsync<IBackend>();
            Assert.NotNull(picked);
            Assert.Equal("Lazy", picked!.Name);
        }
        finally { await kernel.StopAsync(); }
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
