// 测试用 .netplug 插件：注册一个假的 Java 运行时提供者，用来验证
// 「包 → 安装 → 独立 ALC 加载 → 内核拿到契约 → 停用卸载」全链路。

using Starcloud.Core.Services;
using Starcloud.Stellaria.Kernel;
using Starcloud.Stellaria.Kernel.Contracts;

namespace DotnetPluginFixture;

/// <summary>实现 IJavaRuntimeProvider 的测试提供者（不下载任何东西）。</summary>
public sealed class FixtureJavaRuntimeProvider : IJavaRuntimeProvider
{
    /// <summary>测试断言用的固定 id。</summary>
    public const string FixedId = "java.fixture";

    public string Id => FixedId;

    public string DisplayName => "Fixture Java 运行时";

    public bool CanProvide(JavaRuntimeRequest request) => request.MajorVersion > 0;

    public Task<JavaRuntimeInstall> EnsureRuntimeAsync(
        JavaRuntimeRequest request, IProgress<BatchProgress>? progress = null, CancellationToken ct = default)
    {
        progress?.Report(new BatchProgress("fixture", 1, 1, 0, 0, 0, null));
        return Task.FromResult(new JavaRuntimeInstall(
            Path.Combine(Path.GetTempPath(), "fixture-java", "bin", "java"),
            request.MajorVersion,
            "fixture-1.0",
            FixedId));
    }
}

/// <summary>插件入口：注册契约并在停用时记录（测试只验证契约消失，不读跨 ALC 的静态字段）。</summary>
public sealed class FixtureJavaRuntimePlugin : PluginBase
{
    public override Task InitializeAsync(IPluginContext context, CancellationToken ct = default)
    {
        base.InitializeAsync(context, ct);
        context.Services.Add<IJavaRuntimeProvider>(new FixtureJavaRuntimeProvider());
        return Task.CompletedTask;
    }
}

/// <summary>不实现 IPlugin 的入口类型：用于验证加载器的拒绝路径。</summary>
public sealed class FixtureNotAPlugin
{
    public string Name => "not a plugin";
}

/// <summary>什么都不注册的插件：用于隔离「服务注册是否把 ALC 钉住」。</summary>
public sealed class FixtureEmptyPlugin : PluginBase
{
}
