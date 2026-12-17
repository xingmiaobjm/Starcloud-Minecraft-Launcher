namespace Starcloud.SeedMap;

public sealed record SeedMapStructureMarker(int Kind, string Name, uint ColorArgb, int X, int Z);

/// <summary>结构 / 出生点等叠加层的查询辅助，负责按缩放过滤与限制扫描面积。</summary>
public static class SeedMapOverlays
{
    /// <summary>结构扫描的最大方块面积，超过时只查视口中心的一块，避免拖慢交互。</summary>
    public const long MaxStructureArea = 16_000_000;

    /// <summary>视口覆盖的方块范围（左、上、右、下）。</summary>
    public static (int X0, int Z0, int X1, int Z1) ViewBlockRect(SeedMapView view)
    {
        var halfWidth = view.ViewportWidth * 0.5 * view.Bpp;
        var halfHeight = view.ViewportHeight * 0.5 * view.Bpp;
        var x0 = (int)Math.Floor(view.CenterX - halfWidth);
        var z0 = (int)Math.Floor(view.CenterZ - halfHeight);
        var x1 = (int)Math.Ceiling(view.CenterX + halfWidth);
        var z1 = (int)Math.Ceiling(view.CenterZ + halfHeight);
        return (x0, z0, x1, z1);
    }

    public static SeedMapStructureMarker[] QueryStructures(SeedMapView view, bool enabled)
    {
        if (!enabled) return [];
        var mask = SeedMapStructureCatalog.MaskFor(view.Bpp);
        if (mask == 0) return [];

        var (x0, z0, x1, z1) = ViewBlockRect(view);
        (x0, z0, x1, z1) = ClampArea(x0, z0, x1, z1, MaxStructureArea);

        var markers = SeedMapRenderer.QueryStructures(
            view.Seed, view.Mc, view.Dim, x0, z0, x1, z1, mask);

        var result = new SeedMapStructureMarker[markers.Count];
        for (var i = 0; i < markers.Count; i++)
        {
            var marker = markers[i];
            var feature = SeedMapStructureCatalog.ByKind(marker.Kind);
            result[i] = new SeedMapStructureMarker(
                marker.Kind,
                feature?.Name ?? marker.Name,
                feature?.ColorArgb ?? 0xFFFFB900,
                marker.X,
                marker.Z);
        }
        return result;
    }

    public static (int X, int Z)? QuerySpawn(long seed, int mc)
    {
        var rc = SeedMapNative.Spawn(mc, seed, out var x, out var z);
        return rc == 0 ? (x, z) : null;
    }

    private static (int X0, int Z0, int X1, int Z1) ClampArea(
        int x0, int z0, int x1, int z1, long maxArea)
    {
        var width = (long)x1 - x0;
        var height = (long)z1 - z0;
        if (width <= 0 || height <= 0 || width * height <= maxArea)
            return (x0, z0, x1, z1);

        var scale = Math.Sqrt((double)maxArea / ((double)width * height));
        var newWidth = Math.Max(1, (int)(width * scale));
        var newHeight = Math.Max(1, (int)(height * scale));
        var centerX = (x0 + x1) / 2;
        var centerZ = (z0 + z1) / 2;
        return (
            centerX - newWidth / 2,
            centerZ - newHeight / 2,
            centerX + newWidth / 2,
            centerZ + newHeight / 2);
    }
}
