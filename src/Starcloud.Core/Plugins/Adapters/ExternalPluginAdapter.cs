// 外部插件适配器：把 .mclplug（代码插件）与 .scplug（声明式）映射成内核的一等插件。
//
// 以前两套体系互不相通：外部插件有自己的 manifest 与宿主，内核看不到、注册不了。
// 现在统一成 PluginDescriptor + IPlugin：
//   .mclplug → ManifestPluginAdapter（Initialize 时交给 PluginHost 启动，Shutdown 时停）
//   .scplug  → 由 PortablePluginStore 安装，内核侧只登记描述（声明式，无代码可跑）
// 平台/版本/权限都在描述里体现，依赖解析与插件页用同一张表。

using Starcloud.Stellaria.Kernel;
using Starcloud.Stellaria.Kernel.Plugins;
using Starcloud.Core.Plugins.Portable;

namespace Starcloud.Core.Plugins.Adapters;

public static class ExternalPluginAdapters
{
    /// <summary>
    /// 宿主验签：2.0 走整包 integrity，1.x 走 manifest 签名。
    /// 与加载路径共用同一口径，避免「安装时验过、登记时没验」。
    /// </summary>
    public static PluginTrust EvaluateTrust(PluginManifest manifest, string directory)
    {
        if (manifest.IsApi2)
        {
            var integrity = PluginIntegrity.ParseFile(Path.Combine(directory, PluginIntegrity.FileName));
            return integrity is null
                ? PluginTrust.Invalid
                : integrity.Evaluate(directory, manifest).ToKernelTrust();
        }
        var manifestPath = Path.Combine(directory, "manifest.json");
        return File.Exists(manifestPath) && manifest.VerifyOfficialSignature(manifestPath)
            ? PluginTrust.Verified
            : PluginTrust.Unsigned;
    }

    /// <summary>.mclplug → 内核描述（Ui 类、懒激活、平台不限）。</summary>
    public static PluginDescriptor ToDescriptor(PluginManifest manifest) =>
        ToDescriptor(manifest, PluginTrust.Unsigned);

    /// <summary>.mclplug → 内核描述，领域声明映射到 <see cref="PluginDescriptor.Provides"/>。</summary>
    public static PluginDescriptor ToDescriptor(PluginManifest manifest, PluginTrust trust) => new()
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
        Origin = PluginOrigin.Mcplug,
        Trust = trust,
        Domains = [.. manifest.Domains],
        Provides = ResolveProvides(manifest.Domains, trust),
        Platforms = [PluginPlatforms.Any],
        Permissions = [.. manifest.Permissions],
    };

    /// <summary>.scplug → 内核描述（声明式页面/面板，平台取自 manifest）。</summary>
    public static PluginDescriptor ToDescriptor(PortablePluginManifest manifest) =>
        ToDescriptor(manifest, PluginTrust.Unsigned);

    /// <summary>.scplug → 内核描述，领域声明映射到 <see cref="PluginDescriptor.Provides"/>。</summary>
    public static PluginDescriptor ToDescriptor(PortablePluginManifest manifest, PluginTrust trust) => new()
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
        Origin = PluginOrigin.Scplug,
        Trust = trust,
        Domains = [.. manifest.Domains],
        Provides = ResolveProvides(manifest.Domains, trust),
        Platforms = manifest.Platforms.Count == 0 ? [PluginPlatforms.Any] : [.. manifest.Platforms],
        Permissions = [.. manifest.Permissions],
    };

    /// <summary>
    /// 领域 → 契约。仅限官方签名的领域在信任不足时直接跳过，
    /// 内核登记时还会再剔除一次（双保险）。
    /// </summary>
    internal static Type[] ResolveProvides(IEnumerable<string>? domains, PluginTrust trust)
    {
        var provides = new List<Type>();
        foreach (var id in domains ?? [])
        {
            var domain = PluginDomains.Find(id);
            if (domain is null) continue;
            if (domain.OfficialSignatureOnly && trust != PluginTrust.Verified) continue;
            if (!provides.Contains(domain.Contract)) provides.Add(domain.Contract);
        }
        return [.. provides];
    }

    internal static string NormalizeVersion(string? version) =>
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
