namespace Starcloud.SeedMap;

/// <summary>单个结构图层：Cubiomes StructureType、显示名、颜色与可见的最大缩放。</summary>
public sealed record SeedMapFeature(int Kind, string Name, uint ColorArgb, int MaxBpp);

/// <summary>
/// 结构分层表。缩放越大（方块/像素越大）时只保留稀疏结构；
/// 密集结构只在放大到 4 格/像素以内时查询，避免低缩放把性能吃光。
/// </summary>
public static class SeedMapStructureCatalog
{
    private const int DenseMaxBpp = 4;
    private const int SparseMaxBpp = 16;

    public static IReadOnlyList<SeedMapFeature> All { get; } =
    [
        new(1, "沙漠神殿", 0xFFE6A700, SparseMaxBpp),
        new(2, "丛林神庙", 0xFF2E8B57, SparseMaxBpp),
        new(3, "沼泽小屋", 0xFF6B8E23, SparseMaxBpp),
        new(4, "雪屋", 0xFF8FB3D9, SparseMaxBpp),
        new(5, "村庄", 0xFF7CB342, SparseMaxBpp),
        new(6, "海底废墟", 0xFF1E88E5, DenseMaxBpp),
        new(7, "沉船", 0xFF00897B, DenseMaxBpp),
        new(8, "海底神殿", 0xFF1E88E5, SparseMaxBpp),
        new(9, "林地府邸", 0xFF8E24AA, SparseMaxBpp),
        new(10, "掠夺者前哨", 0xFFD81B60, SparseMaxBpp),
        new(11, "废弃传送门", 0xFF8D6E63, SparseMaxBpp),
        new(12, "废弃传送门（下界）", 0xFF6D4C41, DenseMaxBpp),
        new(13, "远古城市", 0xFF00897B, SparseMaxBpp),
        new(14, "埋藏的宝藏", 0xFFB71C1C, DenseMaxBpp),
        new(15, "废弃矿井", 0xFF6D4C41, DenseMaxBpp),
        new(16, "沙漠水井", 0xFFE6A700, DenseMaxBpp),
        new(17, "紫水晶洞", 0xFF8E24AA, DenseMaxBpp),
        new(18, "下界要塞", 0xFFB71C1C, SparseMaxBpp),
        new(19, "堡垒", 0xFF5E35B1, SparseMaxBpp),
        new(20, "末地城", 0xFFFDD835, SparseMaxBpp),
        new(21, "末地折跃门", 0xFFFFD54F, DenseMaxBpp),
        new(22, "末地岛屿", 0xFFB39DDB, DenseMaxBpp),
        new(23, "古迹废墟", 0xFF6D4C41, SparseMaxBpp),
        new(24, "试炼密室", 0xFF00ACC1, SparseMaxBpp),
    ];

    private static readonly Dictionary<int, SeedMapFeature> ByKindMap = All.ToDictionary(f => f.Kind);

    public static SeedMapFeature? ByKind(int kind) =>
        ByKindMap.TryGetValue(kind, out var feature) ? feature : null;

    /// <summary>当前缩放下需要查询的结构（按 MaxBpp 过滤）。</summary>
    public static IReadOnlyList<SeedMapFeature> FeaturesFor(int bpp) =>
        bpp <= 0 ? All : All.Where(f => bpp <= f.MaxBpp).ToList();

    /// <summary>当前缩放下要传给 Cubiomes 的 featureMask（0 表示不需要查询）。</summary>
    public static int MaskFor(int bpp)
    {
        var mask = 0;
        foreach (var feature in FeaturesFor(bpp))
            mask |= 1 << feature.Kind;
        return mask;
    }
}
