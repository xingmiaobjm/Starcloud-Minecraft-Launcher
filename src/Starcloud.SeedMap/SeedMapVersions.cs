namespace Starcloud.SeedMap;

/// <summary>
/// 种子地图可用的图层能力。能力由版本表驱动，UI 只按表置灰，不在代码里猜版本。
/// </summary>
[Flags]
public enum SeedMapCapabilities
{
    None = 0,

    /// <summary>主世界 / 下界 / 末地切换。</summary>
    Dimensions = 1 << 0,

    /// <summary>结构尝试点。</summary>
    Structures = 1 << 1,

    /// <summary>群系地形。</summary>
    Terrain = 1 << 2,

    /// <summary>矿石分布。</summary>
    Ore = 1 << 3,

    /// <summary>洞穴 / 地下切片。</summary>
    Underground = 1 << 4,

    /// <summary>史莱姆区块。</summary>
    SlimeChunks = 1 << 5,
}

public static class SeedMapCapabilityExtensions
{
    public static bool Has(this SeedMapCapabilities capabilities, SeedMapCapabilities capability) =>
        (capabilities & capability) == capability;
}

/// <summary>
/// 启动器版本号 → Cubiomes 版本枚举的一条映射。
/// <para><see cref="LauncherId"/> 是启动器里的原版版本号，可能带加载器后缀，
/// 例如 <c>1.20.1-forge-47.2.0</c>；解析时按最长版本号匹配。</para>
/// </summary>
public sealed record SeedMapVersionEntry(
    string LauncherId,
    string Label,
    int? CubiomesId,
    SeedMapCapabilities Capabilities,
    bool Supported,
    string? UnsupportedReason)
{
    public bool Has(SeedMapCapabilities capability) => (Capabilities & capability) == capability;
}

/// <summary>
/// Cubiomes 版本能力表。当前仓库的 Cubiomes 最高到 1.21 Winter Drop，
/// 超出范围的版本显式标记为不支持，避免“看起来能画、实际画错”。
/// </summary>
public static class SeedMapVersionTable
{
    // Cubiomes biomes.h 的枚举值（稳定 ABI，P/Invoke 也按这些数字传参）。
    private const int Mc1182 = 22;
    private const int Mc1192 = 23;
    private const int Mc1194 = 24;
    private const int Mc1206 = 25;
    private const int Mc1211 = 26;
    private const int Mc1213 = 27;
    private const int Mc121Wd = 28;

    private const SeedMapCapabilities NativeLayers =
        SeedMapCapabilities.Dimensions |
        SeedMapCapabilities.Structures |
        SeedMapCapabilities.Terrain |
        SeedMapCapabilities.SlimeChunks;

    private static SeedMapVersionEntry Supported(string id, int cubiomesId, string? label = null) =>
        new(id, label ?? id, cubiomesId, NativeLayers, true, null);

    private static SeedMapVersionEntry Unsupported(string id, string reason) =>
        new(id, id, null, SeedMapCapabilities.None, false, reason);

    /// <summary>表格顺序同时是 UI 下拉框顺序（旧 → 新）。</summary>
    public static IReadOnlyList<SeedMapVersionEntry> Entries { get; } =
    [
        Supported("1.18", Mc1182),
        Supported("1.18.1", Mc1182),
        Supported("1.18.2", Mc1182),

        Supported("1.19", Mc1192),
        Supported("1.19.1", Mc1192),
        Supported("1.19.2", Mc1192),
        Supported("1.19.3", Mc1194),
        Supported("1.19.4", Mc1194),

        Supported("1.20", Mc1206),
        Supported("1.20.1", Mc1206),
        Supported("1.20.2", Mc1206),
        Supported("1.20.3", Mc1206),
        Supported("1.20.4", Mc1206),
        Supported("1.20.5", Mc1206),
        Supported("1.20.6", Mc1206),

        Supported("1.21", Mc1211),
        Supported("1.21.1", Mc1211),
        Supported("1.21.2", Mc1213),
        Supported("1.21.3", Mc1213),

        // 仓库内 Cubiomes 的最高版本；再新的版本没有对应枚举，必须置灰。
        Supported("1.21.4", Mc121Wd, "1.21.4（1.21 Winter Drop）"),

        Unsupported("1.21.5", "Cubiomes 最高支持到 1.21 Winter Drop"),
        Unsupported("1.21.6", "Cubiomes 最高支持到 1.21 Winter Drop"),
        Unsupported("1.21.7", "Cubiomes 最高支持到 1.21 Winter Drop"),
        Unsupported("1.21.8", "Cubiomes 最高支持到 1.21 Winter Drop"),
        Unsupported("1.21.9", "Cubiomes 最高支持到 1.21 Winter Drop"),
        Unsupported("1.21.10", "Cubiomes 最高支持到 1.21 Winter Drop"),
        Unsupported("1.21.11", "Cubiomes 最高支持到 1.21 Winter Drop"),
        Unsupported("1.22", "Cubiomes 最高支持到 1.21 Winter Drop"),
    ];

    /// <summary>默认版本：表里最新的受支持版本。</summary>
    public static SeedMapVersionEntry Default => Entries.Last(e => e.Supported);

    /// <summary>解析启动器版本号；无法映射时返回 null（调用方应置灰）。</summary>
    public static SeedMapVersionEntry? Resolve(string? launcherVersion)
    {
        if (string.IsNullOrWhiteSpace(launcherVersion)) return null;
        var text = launcherVersion.Trim();

        foreach (var entry in Entries)
        {
            if (string.Equals(entry.LauncherId, text, StringComparison.OrdinalIgnoreCase))
                return entry;
        }

        // 版本号可能被加载器包成 fabric-loader-…-1.20.1 / 1.20.1-forge-…；
        // 按最长版本号优先扫描，避免 "1.21" 抢先匹配 "1.21.10"。
        foreach (var entry in Entries.OrderByDescending(e => e.LauncherId.Length))
        {
            if (text.Contains(entry.LauncherId, StringComparison.OrdinalIgnoreCase))
                return entry;
        }

        return null;
    }
}
