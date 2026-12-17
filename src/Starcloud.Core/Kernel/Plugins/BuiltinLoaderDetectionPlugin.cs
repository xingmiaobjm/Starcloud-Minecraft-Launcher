using Starcloud.Launcher.Contracts;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Core.Services.Loaders;

namespace Starcloud.Stellaria.Kernel.Plugins;

/// <summary>
/// 内置加载器识别插件：把第二代码路径的识别器注册成 ILoaderDetector。
/// 外部插件可以注册更高优先级的同契约实现来覆盖它。
/// </summary>
public sealed class BuiltinLoaderDetectionPlugin : PluginBase
{
    public const string PluginId = "starcloud.loader-detection";

    public static PluginDescriptor Descriptor { get; } = new()
    {
        Id = PluginId,
        Name = "加载器识别",
        Version = "1.0.0",
        Description = "沿 inheritsFrom / mmc-pack 识别 Forge、NeoForge、Fabric、Quilt、Legacy Fabric、Ornithe、Babric、LiteLoader、OptiFine、Cleanroom、Rift",
        Kind = PluginKind.Engine,
        Activation = PluginActivation.Eager,
        Builtin = true,
        Domains = [PluginDomains.LoaderDetection],
        // 随启动器分发的官方插件：星云创新签名（构建期注入公钥校验）。
        Trust = PluginTrust.Verified,
        Provides = [typeof(ILoaderDetector)],
        Depends = LauncherContractsPlugin.DependsOn(),
        Permissions = ["fs.read:minecraft"],
    };

    public override Task InitializeAsync(IPluginContext context, CancellationToken ct = default)
    {
        base.InitializeAsync(context, ct);
        var detector = new SecondGenerationLoaderDetector();
        context.Services.Add<ILoaderDetector>(detector);
        // 过渡期：调用点可以按具体类型取，等所有调用点迁移到契约后删掉。
        context.Services.AddBuiltin(typeof(SecondGenerationLoaderDetector), detector);
        return Task.CompletedTask;
    }
}
