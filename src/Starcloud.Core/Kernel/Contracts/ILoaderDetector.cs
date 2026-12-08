namespace Starcloud.Stellaria.Kernel.Contracts;

/// <summary>加载器种类常量。外部插件可以提供同名字符串，内核不限制取值。</summary>
public static class LoaderKinds
{
    public const string Vanilla = "vanilla";
    public const string Forge = "forge";
    public const string NeoForge = "neoforge";
    public const string Fabric = "fabric";
    public const string Quilt = "quilt";
    public const string LiteLoader = "liteloader";
    public const string OptiFine = "optifine";
    public const string Cleanroom = "cleanroom";
    public const string LegacyFabric = "legacyfabric";
    public const string Ornithe = "ornithe";
    public const string Babric = "babric";
    public const string Rift = "rift";
}

/// <summary>一次加载器识别的结果。</summary>
public sealed record LoaderInfo(
    string Kind,
    string? McVersion = null,
    string? LoaderVersion = null,
    IReadOnlyList<string>? AllKinds = null,
    string? Evidence = null)
{
    /// <summary>全部命中的加载器（混合加载器时包含两个以上）。</summary>
    public IReadOnlyList<string> Kinds =>
        AllKinds is { Count: > 0 } ? AllKinds : [Kind];

    public bool IsVanilla => string.Equals(Kind, LoaderKinds.Vanilla, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// 加载器识别契约。内置实现是系统插件 starcloud.loader-detection；
/// 外部插件可注册更高优先级的实现来覆盖它。
/// </summary>
public interface ILoaderDetector
{
    /// <summary>沿版本 JSON 的 inheritsFrom 链识别实例（推荐入口）。</summary>
    LoaderInfo Detect(string dotMinecraft, string versionId);

    /// <summary>只按版本 id 前缀识别，供没有内核/文件系统的场景使用。</summary>
    LoaderInfo ResolveFromId(string versionId);
}
