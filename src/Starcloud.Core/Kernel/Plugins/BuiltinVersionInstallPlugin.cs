using Starcloud.Core.Application.Contracts;
using Starcloud.Launcher.Contracts;
using Starcloud.Core.Application.Services;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Stellaria.Kernel.Plugins;
using Starcloud.Core.Services;

namespace Starcloud.Stellaria.Kernel.Plugins;

/// <summary>
/// 内置版本安装插件：把 InstallerService / ForgeInstallerService / FabricService
/// 收敛成 UI 可直接消费的版本安装与加载器目录契约。
/// </summary>
public sealed class BuiltinVersionInstallPlugin(Func<LauncherSettings> settings) : PluginBase
{
    public const string PluginId = "starcloud.version-install";

    public static PluginDescriptor Descriptor { get; } = new()
    {
        Id = PluginId,
        Name = "版本安装",
        Version = "1.0.0",
        Description = "原版与加载器安装、加载器构建目录、副本命名（UI 用例契约）",
        Kind = PluginKind.Engine,
        Activation = PluginActivation.Eager,
        Builtin = true,
        // 随启动器分发的官方插件：星云创新签名（构建期注入公钥校验）。
        Trust = PluginTrust.Verified,
        Provides = [typeof(ILoaderOptionCatalog), typeof(IVersionInstallCoordinator)],
        Depends = LauncherContractsPlugin.DependsOn((BuiltinDownloadPlugin.PluginId, "^1.0.0")),
        Permissions = ["net.http", "fs.write:minecraft"],
    };

    public override Task InitializeAsync(IPluginContext context, CancellationToken ct = default)
    {
        base.InitializeAsync(context, ct);
        var download = context.Kernel.Get<DownloadService>();
        var java = new JavaService(download, () => JavaService.ResolveProvider(context.Kernel));
        var installer = new InstallerService(download);
        var forge = new ForgeInstallerService(download, java);
        var fabric = new FabricService(download);

        context.Services.Add<ILoaderOptionCatalog>(new LoaderOptionCatalog(settings, forge, fabric));
        context.Services.Add<IVersionInstallCoordinator>(
            new VersionInstallCoordinator(settings, installer, forge));
        return Task.CompletedTask;
    }
}
