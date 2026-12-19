using System.Text.Json;

namespace Starcloud.Core.Services;

/// <summary>翻译缓存落盘：译文是旁路能力，读写失败都静默当无缓存处理。</summary>
internal static class TranslationDiskCache
{
    public static Dictionary<string, string> Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new(StringComparer.Ordinal);
            var map = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
            return map is null
                ? new(StringComparer.Ordinal)
                : new Dictionary<string, string>(map, StringComparer.Ordinal);
        }
        catch
        {
            return new(StringComparer.Ordinal);
        }
    }

    public static void Save(string path, Dictionary<string, string> map)
    {
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(map));
        }
        catch
        {
            // 写缓存失败不影响本次流程
        }
    }
}
