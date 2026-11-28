using Starcloud.Core.Rendering;

namespace Starcloud.SeedMap;

/// <summary>种子地图渲染：调用 Cubiomes 取群系 id，映射官方配色并编码 PNG。</summary>
public static class SeedMapRenderer
{
    private static readonly Lazy<byte[]> Colors = new(() =>
    {
        var rgb = new byte[256 * 3];
        SeedMapNative.BiomeColors(rgb);
        return rgb;
    });

    public static (byte[] Png, int X0, int Z0) Render(
        long seed, int mc, int dim, int blocksPerPixel, int centerX, int centerZ, int w, int h)
    {
        w = Math.Clamp(w, 16, 1024);
        h = Math.Clamp(h, 16, 768);
        blocksPerPixel = ClampScale(blocksPerPixel);

        var x0 = centerX - w / 2 * blocksPerPixel;
        var z0 = centerZ - h / 2 * blocksPerPixel;

        var biomes = new short[w * h];
        var rc = SeedMapNative.Biomes(mc, seed, dim, blocksPerPixel, x0, z0, w, h, biomes);
        if (rc != 0)
            throw new InvalidOperationException($"群系生成失败（{rc}）");

        var colors = Colors.Value;
        var rgba = new byte[w * h * 4];
        for (var i = 0; i < biomes.Length; i++)
        {
            var id = biomes[i];
            if (id < 0 || id >= 256) id = 0;
            var c = id * 3;
            var p = i * 4;
            rgba[p] = colors[c];
            rgba[p + 1] = colors[c + 1];
            rgba[p + 2] = colors[c + 2];
            rgba[p + 3] = 255;
        }

        return (PngEncoder.Encode(w, h, rgba), x0, z0);
    }

    /// <summary>Cubiomes 支持的采样尺度；UI 先只用 4/16/64。</summary>
    public static int ClampScale(int bpp) =>
        bpp >= 256 ? 256 : bpp >= 64 ? 64 : bpp >= 16 ? 16 : bpp >= 4 ? 4 : 1;

    /// <summary>数字种子直取；文本种子按 Java String.hashCode 转 long。</summary>
    public static long ParseSeed(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return 0;
        if (long.TryParse(text, out var numeric)) return numeric;
        var hash = 0;
        foreach (var ch in text) hash = unchecked(31 * hash + ch);
        return hash;
    }

    public sealed record StructureMarker(int Kind, string Name, int X, int Z);

    // 下标即 Cubiomes StructureType。
    private static readonly string[] StructureNames =
    [
        "结构尝试点", "沙漠神殿", "丛林神庙", "沼泽小屋", "雪屋", "村庄", "海底废墟",
        "沉船", "海底神殿", "林地府邸", "掠夺者前哨", "废弃传送门", "废弃传送门（下界）",
        "远古城市", "埋藏的宝藏", "废弃矿井", "沙漠水井", "紫水晶洞", "下界要塞",
        "堡垒", "末地城", "末地折跃门", "末地岛屿", "古迹废墟", "试炼密室",
    ];

    /// <summary>UI 默认查询的结构类型位掩码（排除矿井/水井/晶洞/宝藏等噪声点）。</summary>
    public const int DefaultStructureMask =
        (1 << 1) | (1 << 2) | (1 << 3) | (1 << 4) | (1 << 5) | (1 << 8) |
        (1 << 9) | (1 << 10) | (1 << 11) | (1 << 13) | (1 << 18) |
        (1 << 19) | (1 << 20) | (1 << 23) | (1 << 24);

    public static IReadOnlyList<StructureMarker> QueryStructures(
        long seed, int mc, int dim, int x0, int z0, int x1, int z1,
        int kindMask = DefaultStructureMask, int max = 2048)
    {
        var buffer = new SeedMapNative.NativeStructure[max];
        var count = SeedMapNative.Structures(mc, seed, dim, x0, z0, x1, z1, kindMask, buffer, max);
        if (count <= 0) return [];
        var result = new List<StructureMarker>(count);
        for (var i = 0; i < count && i < buffer.Length; i++)
        {
            var s = buffer[i];
            var name = s.Kind >= 0 && s.Kind < StructureNames.Length
                ? StructureNames[s.Kind]
                : "结构 " + s.Kind;
            result.Add(new StructureMarker(s.Kind, name, s.X, s.Z));
        }
        return result;
    }
}
