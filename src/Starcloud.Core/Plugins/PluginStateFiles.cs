// 统一插件启停状态读取：plugin-state.json 是唯一权威来源；
// 旧版 portable-state.json 仅用于一次性迁移读取。

using System.Text.Json;

namespace Starcloud.Core.Plugins;

public static class PluginStateFiles
{
    /// <summary>读取已启用状态；没有任何记录返回 null。</summary>
    public static bool? ReadEnabled(string pluginsRoot, string pluginId)
    {
        var unified = Path.Combine(pluginsRoot, "plugin-state.json");
        if (TryReadUnified(unified, pluginId, out var enabled)) return enabled;

        // 迁移：旧版 .scplug 状态文件（plugins/portable/portable-state.json 或 plugins/portable-state.json）
        foreach (var legacy in new[]
                 {
                     Path.Combine(pluginsRoot, "portable", "portable-state.json"),
                     Path.Combine(pluginsRoot, "portable-state.json"),
                 })
        {
            if (TryReadMap(legacy, pluginId, out enabled)) return enabled;
        }
        return null;
    }

    public static bool IsEnabled(string pluginsRoot, string pluginId, bool fallback) =>
        ReadEnabled(pluginsRoot, pluginId) ?? fallback;

    private static bool TryReadUnified(string path, string pluginId, out bool enabled)
    {
        enabled = false;
        try
        {
            if (!File.Exists(path)) return false;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("plugins", out var plugins) ||
                plugins.ValueKind != JsonValueKind.Object ||
                !plugins.TryGetProperty(pluginId, out var entry) ||
                entry.ValueKind != JsonValueKind.Object ||
                !entry.TryGetProperty("enabled", out var value))
                return false;
            enabled = value.ValueKind == JsonValueKind.True;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryReadMap(string path, string pluginId, out bool enabled)
    {
        enabled = false;
        try
        {
            if (!File.Exists(path)) return false;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty(pluginId, out var value))
                return false;
            enabled = value.ValueKind == JsonValueKind.True;
            return true;
        }
        catch
        {
            return false;
        }
    }
}
