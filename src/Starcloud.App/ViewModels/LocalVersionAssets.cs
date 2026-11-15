using Avalonia.Media.Imaging;

namespace Starcloud.App.ViewModels;

internal static class LocalVersionAssets
{
    private static readonly Dictionary<string, (DateTime Stamp, WeakReference<Bitmap> Image)> Cache = new();

    // Shared with Download: synchronize the cache without locking during image decoding.
    internal static Bitmap? LoadVersionIcon(string root, string loader, string type, string? custom)
    {
        string? path = string.IsNullOrWhiteSpace(custom) ? null : Path.IsPathRooted(custom) ? custom
            : Path.Combine(root, "starcloud", "icons", custom);
        if (path is null || !File.Exists(path))
        {
            var file = loader switch
            {
                "forge" => "forge.png", "neoforge" => "neoforge.png", "fabric" => "fabric.png", "quilt" => "quilt.png",
                "legacyfabric" or "ornithe" or "babric" => "fabric.png",
                "cleanroom" => "forge.png",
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
