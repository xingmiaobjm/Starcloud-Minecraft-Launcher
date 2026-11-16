using Avalonia.Media.Imaging;

namespace Starcloud.App.ViewModels;

internal static class LocalVersionAssets
{
    private static readonly Dictionary<string, (DateTime Stamp, WeakReference<Bitmap> Image)> Cache = new();

    // Shared with Download: synchronize the cache without locking during image decoding.
    internal static Bitmap? LoadVersionIcon(string root, string loader, string type, string? custom, string? versionId = null)
    {
        string? path = string.IsNullOrWhiteSpace(custom) ? null : Path.IsPathRooted(custom) ? custom
            : Path.Combine(root, "starcloud", "icons", custom);
        // PCL 互认：自定义版本图标位于 <版本目录>/PCL/Logo.png（PCL 存在即视为自定义图标）。
        // 优先级：我们自己的 profile.IconPath → PCL 的 Logo.png → 加载器默认图标。
        if ((path is null || !File.Exists(path)) && !string.IsNullOrWhiteSpace(versionId))
        {
            var pclLogo = Path.Combine(root, "versions", versionId, "PCL", "Logo.png");
            if (File.Exists(pclLogo)) path = pclLogo;
        }
        if (path is null || !File.Exists(path))
        {
            var file = loader switch
            {
                // Forge 用铁砧表示（与 PCL 默认图标一致）
                "forge" => "anvil.png",
                "neoforge" => "neoforge.png", "fabric" => "fabric.png", "quilt" => "quilt.png",
                "legacyfabric" or "ornithe" or "babric" => "fabric.png",
                "cleanroom" => "anvil.png",
                "liteloader" or "optifine" or "rift" => "natural_grass_block.png",
                _ => type switch { "snapshot" => "block_of_amethyst.png", "old_beta" => "masonry_cobblestone.png",
                    "old_alpha" => "natural_dirt.png", _ => "natural_grass_block.png" },
            };
            path = Path.Combine(AppContext.BaseDirectory, "Assets", "MC-Icons", file);
        }
        if (!File.Exists(path)) return null;
        try
        {
            var stamp = File.GetLastWriteTimeUtc(path);
            lock (Cache)
                if (Cache.TryGetValue(path, out var cached) && cached.Stamp == stamp && cached.Image.TryGetTarget(out var image)) return image;
            using var stream = File.OpenRead(path);
            var bitmap = Bitmap.DecodeToWidth(stream, 96);
            lock (Cache)
            {
                if (Cache.Count > 1024)
                    foreach (var dead in Cache.Where(p => !p.Value.Image.TryGetTarget(out _)).Select(p => p.Key).ToArray()) Cache.Remove(dead);
                Cache[path] = (stamp, new WeakReference<Bitmap>(bitmap));
            }
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return null; }
    }
}
