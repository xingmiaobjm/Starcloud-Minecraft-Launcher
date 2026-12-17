// 外部插件目录：启动时扫描 plugins/unpacked 与 plugins/portable，
// 把 .mclplug / .netplug / .scplug 统一映射成内核插件并登记。
//
// 登记只做「描述 + 工厂」，不自动启用；是否激活由统一启停状态决定。

using Starcloud.Stellaria.Kernel;

namespace Starcloud.Core.Plugins.Adapters;

/// <summary>扫描到的一个外部插件（尚未登记进内核）。</summary>
public sealed record ExternalPluginCandidate(
    string Id,
    string Name,
    string Version,
    string Directory,
    PluginOrigin Origin,
    PluginDescriptor Descriptor,
    PluginManifest? CodeManifest,
    Portable.PortablePluginManifest? PortableManifest,
    PluginTrust Trust,
    bool OfficialSignature,
    string? ValidationError)
{
    /// <summary>能否登记 / 激活（清单无效或签名无效时 false）。</summary>
    public bool Runnable => ValidationError is null && Trust != PluginTrust.Invalid;
}

/// <summary>外部插件扫描 + 内核登记。</summary>
public static class ExternalPluginCatalog
{
    /// <summary>扫描 plugins/unpacked（.mclplug / .netplug）与 plugins/portable（.scplug）。</summary>
    public static IReadOnlyList<ExternalPluginCandidate> Scan(
        string pluginsRoot, string launcherVersion)
    {
        var candidates = new List<ExternalPluginCandidate>();
        ScanUnpacked(Path.Combine(pluginsRoot, "unpacked"), launcherVersion, candidates);
        ScanPortable(Path.Combine(pluginsRoot, "portable"), launcherVersion, candidates);
        return candidates
            .OrderBy(c => c.Origin)
            .ThenBy(c => c.Name, StringComparer.CurrentCulture)
            .ToArray();
    }

    /// <summary>把候选登记进内核；已登记或不可运行时返回 false / true（幂等）。</summary>
    public static bool TryRegister(IKernel kernel, PluginHost host, ExternalPluginCandidate candidate)
    {
        if (!candidate.Runnable || !PluginManifest.IsValidPluginId(candidate.Id)) return false;
        if (kernel.Plugins.Any(p => p.Descriptor.Id == candidate.Id)) return true;

        Func<IPluginContext, IPlugin> factory = candidate.Origin switch
        {
            PluginOrigin.Scplug when candidate.PortableManifest is { } portable =>
                _ => new PortablePluginAdapter(portable),
            PluginOrigin.Dotnet when candidate.CodeManifest is { } manifest =>
                _ => new Dotnet.DotnetPluginAdapter(manifest, candidate.Directory),
            _ when candidate.CodeManifest is { } manifest =>
                _ => new ManifestPluginAdapter(host, manifest, candidate.Directory),
            _ => throw new InvalidOperationException($"外部插件 {candidate.Id} 缺少清单"),
        };

        try
        {
            kernel.Register(candidate.Descriptor, factory);
            return true;
        }
        catch (KernelException)
        {
            // 平台 / API 版本不兼容：保留扫描结果给页面展示，不阻断其它插件。
            return false;
        }
    }

    private static void ScanUnpacked(string root, string launcherVersion,
        List<ExternalPluginCandidate> output)
    {
        if (!Directory.Exists(root)) return;
        foreach (var directory in Directory.GetDirectories(root))
        {
            if (Path.GetFileName(directory).StartsWith('.')) continue;
            var manifestPath = Path.Combine(directory, "manifest.json");
            if (!File.Exists(manifestPath)) continue;
            try
            {
                var manifest = PluginManifest.ParseFile(manifestPath);
                if (manifest is null)
                {
                    output.Add(new ExternalPluginCandidate(
                        Path.GetFileName(directory), Path.GetFileName(directory), "", directory,
                        PluginOrigin.Mcplug,
                        new PluginDescriptor { Id = Path.GetFileName(directory), Name = Path.GetFileName(directory) },
                        null, null, PluginTrust.Unsigned, false, "manifest.json 无法解析"));
                    continue;
                }
                var errors = manifest.Validate(launcherVersion);
                if (!PluginManifest.IsValidPluginId(manifest.Id) ||
                    !string.Equals(Path.GetFileName(directory), manifest.Id, StringComparison.Ordinal))
                    errors.Add("目录名与插件 id 不一致");

                // .netplug：入口必须落在包内且文件真实存在，否则只展示不可运行。
                var isDotnet = Dotnet.DotnetPluginPackage.IsDotnet(manifest);
                if (isDotnet && !Dotnet.DotnetPluginPackage.TryOpen(directory, manifest, out _, out var packageError))
                    errors.Add(packageError ?? "dotnet 插件包不可用");

                var trust = ExternalPluginAdapters.EvaluateTrust(manifest, directory);
                var descriptor = isDotnet
                    ? Dotnet.DotnetPluginPackage.ToDescriptor(manifest, trust)
                    : ExternalPluginAdapters.ToDescriptor(manifest, trust);
                output.Add(new ExternalPluginCandidate(
                    manifest.Id, manifest.Name, manifest.Version, directory,
                    isDotnet ? PluginOrigin.Dotnet : PluginOrigin.Mcplug, descriptor, manifest, null, trust,
                    trust == PluginTrust.Verified,
                    errors.Count == 0 ? null : string.Join("；", errors)));
            }
            catch (Exception ex)
            {
                output.Add(new ExternalPluginCandidate(
                    Path.GetFileName(directory), Path.GetFileName(directory), "", directory,
                    PluginOrigin.Mcplug,
                    new PluginDescriptor { Id = Path.GetFileName(directory), Name = Path.GetFileName(directory) },
                    null, null, PluginTrust.Unsigned, false, ex.Message));
            }
        }
    }

    private static void ScanPortable(string root, string launcherVersion,
        List<ExternalPluginCandidate> output)
    {
        if (!Directory.Exists(root)) return;
        var version = Version.TryParse(launcherVersion, out var parsed) ? parsed : new Version(0, 0, 0);
        foreach (var directory in Directory.GetDirectories(root))
        {
            if (Path.GetFileName(directory).StartsWith('.')) continue;
            var manifestPath = Path.Combine(directory, "manifest.json");
            if (!File.Exists(manifestPath)) continue;
            try
            {
                var manifest = Portable.PortablePluginManifest.Parse(File.ReadAllText(manifestPath));
                var validation = manifest.Validate(Portable.PortablePluginSpec.CurrentPlatform, version);
                var errors = validation.Errors.ToList();
                if (!string.Equals(Path.GetFileName(directory), manifest.Id, StringComparison.Ordinal))
                    errors.Add("目录名与插件 id 不一致");

                // .scplug 规范没有签名位：统一按未签名处理。
                var trust = PluginTrust.Unsigned;
                var descriptor = ExternalPluginAdapters.ToDescriptor(manifest, trust);
                output.Add(new ExternalPluginCandidate(
                    manifest.Id, manifest.Name, manifest.Version, directory,
                    PluginOrigin.Scplug, descriptor, null, manifest, trust, false,
                    errors.Count == 0 ? null : string.Join("；", errors)));
            }
            catch (Exception ex)
            {
                output.Add(new ExternalPluginCandidate(
                    Path.GetFileName(directory), Path.GetFileName(directory), "", directory,
                    PluginOrigin.Scplug,
                    new PluginDescriptor { Id = Path.GetFileName(directory), Name = Path.GetFileName(directory) },
                    null, null, PluginTrust.Unsigned, false, ex.Message));
            }
        }
    }
}
