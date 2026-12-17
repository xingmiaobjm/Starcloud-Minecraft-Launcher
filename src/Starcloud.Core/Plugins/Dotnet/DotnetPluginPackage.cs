// .netplug（.NET 程序集插件）包模型：定位入口程序集、映射内核描述。
//
// 包内容与 2.0 .mclplug 一致（manifest.json + integrity.json + 依赖文件），
// 区别只有 runtime = "dotnet" 与 entry.assembly/entry.type。安装仍走 PluginsPageBackend
// 的整包校验（防穿越 + 完整性 + 签名），这里只负责「包内的东西能不能跑」。

using Starcloud.Stellaria.Kernel;
using Starcloud.Core.Plugins.Adapters;

namespace Starcloud.Core.Plugins.Dotnet;

/// <summary>一个已解开的 .netplug 包。</summary>
public sealed class DotnetPluginPackage
{
    /// <summary>插件包扩展名。</summary>
    public const string Extension = ".netplug";

    /// <summary>清单里的运行时标识。</summary>
    public const string RuntimeId = "dotnet";

    private DotnetPluginPackage(
        string directory, PluginManifest manifest, string entryAssemblyPath, string entryTypeName)
    {
        Directory = directory;
        Manifest = manifest;
        EntryAssemblyPath = entryAssemblyPath;
        EntryTypeName = entryTypeName;
    }

    /// <summary>插件根目录（manifest.json 所在目录）。</summary>
    public string Directory { get; }

    public PluginManifest Manifest { get; }

    /// <summary>入口程序集的绝对路径。</summary>
    public string EntryAssemblyPath { get; }

    /// <summary>实现 <c>IPlugin</c> 的类型全名。</summary>
    public string EntryTypeName { get; }

    public static bool IsDotnet(PluginManifest manifest) =>
        string.Equals(manifest.Runtime, RuntimeId, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 校验入口是否落在包内且文件存在。返回 false 时 <paramref name="error"/> 是可展示的原因。
    /// </summary>
    public static bool TryOpen(
        string directory, PluginManifest manifest, out DotnetPluginPackage? package, out string? error)
    {
        package = null;
        error = null;
        if (!IsDotnet(manifest))
        {
            error = $"清单 runtime 不是 {RuntimeId}";
            return false;
        }
        if (string.IsNullOrWhiteSpace(manifest.Entry?.Assembly) ||
            string.IsNullOrWhiteSpace(manifest.Entry.Type))
            return Fail("清单缺少 entry.assembly / entry.type", out error);
        if (!PluginManifest.IsSafeRelativePath(manifest.Entry.Assembly))
            return Fail($"entry.assembly 必须是包内相对路径：{manifest.Entry.Assembly}", out error);

        var root = Path.GetFullPath(directory);
        var entryPath = Path.GetFullPath(
            Path.Combine(root, manifest.Entry.Assembly.Replace('\\', Path.DirectorySeparatorChar)));
        if (!entryPath.StartsWith(root + Path.DirectorySeparatorChar,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return Fail($"entry.assembly 越出插件目录：{manifest.Entry.Assembly}", out error);
        if (!File.Exists(entryPath))
            return Fail($"包内缺少入口程序集：{manifest.Entry.Assembly}", out error);

        package = new DotnetPluginPackage(
            root, manifest, entryPath, manifest.Entry.Type.Trim());
        return true;
    }

    /// <summary>
    /// 清单 → 内核描述。领域映射与 .mclplug 同一口径；OfficialSignatureOnly 的领域
    /// 在未验签时不会出现在 Provides 里（内核登记时还会再剔除一次）。
    /// </summary>
    public static PluginDescriptor ToDescriptor(PluginManifest manifest, PluginTrust trust) => new()
    {
        Id = manifest.Id,
        Name = manifest.Name,
        Version = ExternalPluginAdapters.NormalizeVersion(manifest.Version),
        ApiVersion = manifest.ApiVersion.Length > 0 ? manifest.ApiVersion : KernelVersion.ApiVersion,
        Description = manifest.Description,
        Author = manifest.Author,
        Kind = PluginKind.Feature,
        Activation = PluginActivation.Lazy,
        Builtin = false,
        Origin = PluginOrigin.Dotnet,
        Trust = trust,
        Domains = [.. manifest.Domains],
        Provides = ExternalPluginAdapters.ResolveProvides(manifest.Domains, trust),
        Platforms = manifest.Platforms.Length == 0 ? [PluginPlatforms.Any] : [.. manifest.Platforms],
        Permissions = [.. manifest.Permissions],
    };

    private static bool Fail(string message, out string? error)
    {
        error = message;
        return false;
    }
}
