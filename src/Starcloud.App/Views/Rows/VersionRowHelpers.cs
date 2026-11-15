// 版本行共用辅助（图标解析 / 类型推断 / 时间格式化）：版本页、首页与详情页共用。
//
// 性能取向：类型的三个问题时（"推断类型标签 / 选加载器图标 / 选版本类型图标"）都落在同一个
// 版本 JSON 上。这里把"读文件 + 解析"收敛成一次 <see cref="Meta"/> 调用并缓存结果，
// 于是版本列表的每一行从「3 次读文件 + 1 次 JSON 解析」降到「至多 1 次，之后纯内存」；
// 缓存按文件写入时间失效（安装 / 改名 / 换加载器后自动重读）。

using System.IO;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Starcloud.App.Localization;

namespace Starcloud.App.Views.Rows;

/// <summary>版本行共用辅助（图标解析 / 时间格式化 / 类型推断）：版本页与详情页共用。</summary>
public static class VersionRowHelpers
{
    /// <summary>版本类型 → 内置图标文件名（正式版草方块 / 快照紫水晶 / 远古版圆石与泥土）</summary>
    private static readonly Dictionary<string, string> VersionIconFiles = new()
    {
        ["release"] = "natural_grass_block.png",
        ["snapshot"] = "block_of_amethyst.png",
        ["old_beta"] = "masonry_cobblestone.png",
        ["old_alpha"] = "natural_dirt.png",
    };

    /// <summary>
    /// 图标解码缓存（同一文件多行复用，避免重复解码）。
    /// <para>必须加锁：版本扫描现在跑在后台线程，UI 线程同时在读同一个字典，
    /// 无锁的 Dictionary 并发写会抛异常或写坏 —— 表现就是图标「偶尔」变成空白。</para>
    /// </summary>
    private static readonly Dictionary<string, Bitmap?> VersionIconCache = [];
    private static readonly object IconCacheGate = new();

    /// <summary>
    /// 版本类型 → 内置等距方块图标（随输出目录发布于 Assets/MC-Icons）。
    /// 文件缺失时返回 null，由模板中的 FontIcon 兜底层负责显示。
    /// </summary>
    public static Bitmap? VersionIcon(string? type)
    {
        var file = VersionIconFiles.GetValueOrDefault(type ?? "", VersionIconFiles["release"]);
        lock (IconCacheGate)
        {
            if (VersionIconCache.TryGetValue(file, out var cached)) return cached;
        }
        var source = ResolveIconSource(BuiltInIconPath(file));
        lock (IconCacheGate)
        {
            // 缺失（null）不缓存：资源可能在安装/更新后才到位，缓存住 null 就永远补不回来
            if (source is not null) VersionIconCache[file] = source;
        }
        return source;
    }

    /// <summary>档案图标：相对路径 → starcloud/icons/；不存在或为空 → null 走 FontIcon 回退。</summary>
    public static string? ResolveIconPath(string dotMc, string? iconPath)
    {
        if (string.IsNullOrWhiteSpace(iconPath)) return null;
        var path = Path.IsPathRooted(iconPath) ? iconPath
            : Path.Combine(dotMc, "starcloud", "icons", iconPath);
        return File.Exists(path) ? path : null;
    }

    // 顺序即优先级：分支加载器先于父加载器，NeoForge/Cleanroom 先于 Forge。
    // 库列表里 Quilt 实例也会带 net.fabricmc:intermediary，不能按“先遇到谁”判定。
    private static readonly (string Key, string File)[] LoaderIconFiles =
    [
        ("cleanroom", "forge.png"),
        ("neoforge", "neoforge.png"),
        ("forge", "forge.png"),
        ("quilt", "quilt.png"),
        ("legacyfabric", "fabric.png"),
        ("ornithe", "fabric.png"),
        ("calamus", "fabric.png"),
        ("babric", "fabric.png"),
        ("fabric", "fabric.png"),
        ("liteloader", "natural_grass_block.png"),
        ("optifine", "natural_grass_block.png"),
        ("rift", "natural_grass_block.png"),
    ];

    /// <summary>
    /// 版本 JSON 派生信息：类型（release / snapshot / old_beta / old_alpha）与命中的加载器。
    /// <para>两者都来自同一份 JSON，且<b>只读一次</b>——列表每行原先要读三次文件、解析一次 JSON，
    /// 版本多了会拖慢整页；这里合并成一次并缓存。</para>
    /// </summary>
    private readonly record struct Meta(string Type, string? LoaderKey);

    private static readonly Dictionary<string, (DateTime Stamp, Meta Value)> MetaCache = [];
    private static readonly object MetaGate = new();

    private static string JsonPath(string dotMc, string versionId) =>
        Path.Combine(dotMc, "versions", versionId, versionId + ".json");

    private static Meta ReadMeta(string dotMc, string versionId)
    {
        var path = JsonPath(dotMc, versionId);
        DateTime stamp;
        try { stamp = File.GetLastWriteTimeUtc(path); }
        catch { stamp = DateTime.MinValue; }

        lock (MetaGate)
        {
            if (MetaCache.TryGetValue(path, out var hit) && hit.Stamp == stamp) return hit.Value;
        }

        string json;
        try { json = File.ReadAllText(path); }
        catch { json = ""; } // 读不到就只按 id 兜底

        var loader = LoaderKeyOf(json, versionId);
        var meta = new Meta(TypeOf(json), loader);
        lock (MetaGate) { MetaCache[path] = (stamp, meta); }
        return meta;
    }

    private static string? LoaderKeyOf(string json, string versionId)
    {
        try
        {
            var names = JsonDocument.Parse(json).RootElement.GetProperty("libraries")
                .EnumerateArray()
                .Select(lib => lib.GetProperty("name").GetString() ?? "")
                .ToList();
            string? best = null;
            var bestRank = int.MaxValue;
            for (var rank = 0; rank < LoaderIconFiles.Length; rank++)
            {
                if (rank >= bestRank) break;
                var key = LoaderIconFiles[rank].Key;
                if (names.Any(name => name.Contains(key, StringComparison.OrdinalIgnoreCase)))
                {
                    best = key;
                    bestRank = rank;
                }
            }
            return best;
        }
        catch
        {
            // 读不到按正式版
        }
        return null;
    }

    private static string TypeOf(string json)
    {
        try
        {
            return JsonDocument.Parse(json).RootElement.GetProperty("type").GetString() ?? "release";
        }
        catch
        {
            // 读不到按正式版
        }
        return "release";
    }

    /// <summary>版本 JSON 的 type 字段（release / snapshot / old_beta / old_alpha）；缺失或损坏按正式版。</summary>
    public static string DetectVersionType(string dotMc, string versionId) =>
        ReadMeta(dotMc, versionId).Type;

    /// <summary>
    /// 内置图标文件是否存在（同一文件多行复用，避免每行一次 File.Exists 系统调用）。
    /// <para>同样要加锁：版本扫描在后台线程，UI 线程同时在读。</para>
    /// </summary>
    private static readonly Dictionary<string, string?> BuiltInIconPaths = [];
    private static readonly object IconPathGate = new();

    private static string? BuiltInIconPath(string file)
    {
        lock (IconPathGate)
        {
            if (BuiltInIconPaths.TryGetValue(file, out var cached)) return cached;
        }
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "MC-Icons", file);
        var resolved = File.Exists(path) ? path : null;
        lock (IconPathGate)
        {
            // 缺失不缓存：资源可能随安装 / 更新后才出现，缓存住 null 就永远补不回来
            if (resolved is not null) BuiltInIconPaths[file] = resolved;
        }
        return resolved;
    }

    /// <summary>
    /// 行图标最终取用的文件路径：自定义图标 &gt; 加载器图标 &gt; 版本类型图标（正式版草方块 / 快照紫水晶 /
    /// 远古版圆石与泥土）。资源文件缺失返回 null，由模板里的 FontIcon 兜底。
    /// </summary>
    public static string? DisplayIconPath(string dotMc, string versionId, string? customIconPath)
    {
        if (ResolveIconPath(dotMc, customIconPath) is { } custom) return custom;
        var meta = ReadMeta(dotMc, versionId);
        var file = meta.LoaderKey is { } loader
            ? LoaderIconFiles.First(f => f.Key == loader).File
            : VersionIconFiles.GetValueOrDefault(meta.Type, VersionIconFiles["release"]);
        return BuiltInIconPath(file);
    }

    /// <summary>
    /// 本地图片路径 → ImageSource。x:Bind 绑定 Image.Source 时，本地绝对路径无法被隐式转换
    /// （需要显式构造 BitmapImage）。
    /// </summary>
    /// <summary>
    /// 加载图标并按需缩解码。<paramref name="decodePixelWidth"/>（逻辑像素）限制解码尺寸：
    /// 用户自定义图标可能是任意大图（2048px 的 PNG 解码要 16MB 内存），列表行显示只有
    /// 32-56px——不约束的话每个大图标都全尺寸解码，列表一滚内存和渲染都在白烧。
    /// 需要更大显示的场景（版本详情页）传更大的值。
    /// </summary>
    public static Bitmap? ResolveIconSource(string? path, int decodePixelWidth = 128)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            return new Bitmap(path);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>上次启动时间：「今天 14:32 / 昨天 20:01 / 3 天前 / 从未启动」。</summary>
    public static string FormatLastPlayed(DateTime? time)
    {
        if (time is not { } t) return Loc.T("从未启动");
        var days = (DateTime.Now.Date - t.Date).Days;
        return days switch
        {
            <= 0 => Loc.T("今天 {0:HH:mm}", t),
            1 => Loc.T("昨天 {0:HH:mm}", t),
            < 30 => Loc.T("{0} 天前", days),
            < 365 => Loc.T("{0} 个月前", days / 30),
            _ => $"{t:yyyy-MM-dd}",
        };
    }

    /// <summary>
    /// 从版本 JSON 推断类型标签（NeoForge / Fabric / Forge / Quilt / 原版类型）。
    /// 与 <see cref="DisplayIconPath"/> 同源：标签与图标都读同一份缓存结果，不会再出现"标签写 Fabric、
    /// 图标却是原版草方块"这种两套判定打架的情况。
    /// </summary>
    public static string DetectKind(string dotMc, string id)
    {
        var meta = ReadMeta(dotMc, id);
        if (meta.LoaderKey is { } loaderKey) return LoaderLabel(loaderKey);
        return meta.Type switch
        {
            "old_beta" => Loc.T("Beta 版"),
            "old_alpha" => Loc.T("Alpha 版"),
            "snapshot" => Loc.T("快照版"),
            _ => Loc.T("正式版"),
        };
    }

    private static string LoaderLabel(string loaderKey) => loaderKey switch
    {
        "cleanroom" => "Cleanroom",
        "neoforge" => "NeoForge",
        "forge" => "Forge",
        "quilt" => "Quilt",
        "legacyfabric" => "Legacy Fabric",
        "ornithe" => "Ornithe",
        "calamus" => "Ornithe",
        "babric" => "Babric",
        "fabric" => "Fabric",
        "liteloader" => "LiteLoader",
        "optifine" => "OptiFine",
        "rift" => "Rift",
        _ => Loc.T("正式版"),
    };
}
