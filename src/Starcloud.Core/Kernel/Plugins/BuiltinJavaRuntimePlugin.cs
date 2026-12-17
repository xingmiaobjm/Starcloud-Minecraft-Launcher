using Starcloud.Core.Services;
using Starcloud.Launcher.Contracts;
using Starcloud.Stellaria.Kernel.Contracts;

namespace Starcloud.Stellaria.Kernel.Plugins;

/// <summary>
/// 内置 Java 运行时插件：把现有 Temurin（Adoptium）/清华镜像的 JDK/JRE 下载安装逻辑
/// 登记成 <see cref="IJavaRuntimeProvider"/>，供「设置 → 服务与后端」切换第三方提供者。
/// </summary>
public sealed class BuiltinJavaRuntimePlugin : PluginBase
{
    public const string PluginId = TemurinRuntimeProvider.ProviderId;

    public static PluginDescriptor Descriptor { get; } = new()
    {
        Id = PluginId,
        Name = "Temurin Java 运行时",
        Version = "1.0.0",
        Description = "从 Adoptium/Temurin 与国内镜像下载并安装 Java 运行时（Windows/Linux/macOS，JRE/JDK）",
        Kind = PluginKind.Engine,
        Activation = PluginActivation.Eager,
        Builtin = true,
        Trust = PluginTrust.Verified,
        Domains = [PluginDomains.JavaRuntime],
        Provides = [typeof(IJavaRuntimeProvider)],
        Depends = LauncherContractsPlugin.DependsOn((BuiltinDownloadPlugin.PluginId, "^1.0.0")),
        Platforms = ["windows", "linux", "macos"],
        Permissions = ["net.http", "fs.write:launcher"],
    };

    public override Task InitializeAsync(IPluginContext context, CancellationToken ct = default)
    {
        base.InitializeAsync(context, ct);
        var downloader = context.Kernel.Get<DownloadService>();
        context.Services.Add<IJavaRuntimeProvider>(
            new TemurinRuntimeProvider(new TemurinRuntimeInstaller(downloader)));
        return Task.CompletedTask;
    }
}
