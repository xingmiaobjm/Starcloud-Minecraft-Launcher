// 外部插件适配器：把 .mclplug（代码插件）与 .scplug（声明式）映射成内核的一等插件。
//
// 以前两套体系互不相通：外部插件有自己的 manifest 与宿主，内核看不到、注册不了。
// 现在统一成 PluginDescriptor + IPlugin：
//   .mclplug → ManifestPluginAdapter（Initialize 时交给 PluginHost 启动，Shutdown 时停）
//   .scplug  → 由 PortablePluginStore 安装，内核侧只登记描述（声明式，无代码可跑）
// 平台/版本/权限都在描述里体现，依赖解析与插件页用同一张表。

using Starcloud.Stellaria.Kernel;
using Starcloud.Core.Plugins.Portable;

namespace Starcloud.Core.Plugins.Adapters;

public static class ExternalPluginAdapters
{
    /// <summary>.mclplug → 内核描述（Ui 类、懒激活、平台不限）。</summary>
    public static PluginDescriptor ToDescriptor(PluginManifest manifest) => new()
    {
        Id = manifest.Id,
        Name = manifest.Name,
        Version = NormalizeVersion(manifest.Version),
        // 保留插件清单里的真实 API 版本：内核要按它做兼容判定，
        // 覆盖成内核版本等于绕过检查。
        ApiVersion = manifest.ApiVersion.Length > 0 ? manifest.ApiVersion : KernelVersion.ApiVersion,
        Description = manifest.Description,
        Author = manifest.Author,
        Kind = PluginKind.Ui,
        Activation = PluginActivation.Lazy,
        Builtin = false,
        Provides = [],
        Platforms = [PluginPlatforms.Any],
        Permissions = [.. manifest.Permissions],
    };

    /// <summary>.scplug → 内核描述（声明式页面/面板，平台取自 manifest）。</summary>
    public static PluginDescriptor ToDescriptor(PortablePluginManifest manifest) => new()
    {
        Id = manifest.Id,
        Name = manifest.Name,
        Version = NormalizeVersion(manifest.Version),
        // .scplug 的 apiVersion 是整数（当前规范只支持 1），转成字符串版本号参与内核兼容判定。
        // 覆盖成内核版本等于绕过检查。
        ApiVersion = $"{manifest.ApiVersion}.0",
        Description = manifest.Description,
        Author = manifest.Author,
        Kind = PluginKind.Ui,
        Activation = PluginActivation.Lazy,
        Builtin = false,
        Provides = [],
        Platforms = manifest.Platforms.Count == 0 ? [PluginPlatforms.Any] : [.. manifest.Platforms],
        Permissions = [.. manifest.Permissions],
    };

    private static string NormalizeVersion(string? version) =>
        Starcloud.Stellaria.Kernel.PluginVersionRange.TryParse(version, out var parsed)
            ? $"{parsed.Major}.{Math.Max(parsed.Minor, 0)}.{Math.Max(parsed.Build, 0)}"
            : "1.0.0";
}

/// <summary>
/// .mclplug 的内核适配：激活 = 在共享 PluginHost 里启动，停用 = 停止（可逆）。
/// </summary>
public sealed class ManifestPluginAdapter(
    PluginHost host, PluginManifest manifest, string directory) : PluginBase
{
    public override Task InitializeAsync(IPluginContext context, CancellationToken ct = default)
    {
        base.InitializeAsync(context, ct);
        var error = host.Start(manifest, directory);
        if (error is not null)
            throw new KernelException($"外部插件启动失败：{error.Message}");
        return Task.CompletedTask;
    }

    public override Task ShutdownAsync(CancellationToken ct = default)
    {
        host.Stop(manifest.Id);
        return Task.CompletedTask;
    }
}

/// <summary>
/// .scplug 的内核适配：声明式插件没有代码入口，激活即"已安装且可运行"。
/// 页面/面板由 PortablePluginStore 与外壳渲染，内核只负责登记与依赖关系。
/// </summary>
public sealed class PortablePluginAdapter(PortablePluginManifest manifest) : PluginBase
{
    public PortablePluginManifest Manifest { get; } = manifest;
}
