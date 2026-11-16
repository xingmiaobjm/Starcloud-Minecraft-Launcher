// Mod 名称中文翻译：内存 → 磁盘缓存 → 联网解析（MC 百科搜索页第一条模组条目标题）。
// 移植自 WinUI 版实现，行为保持一致：缓存优先，未命中先显示原名并后台解析。

using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using Starcloud.Core.Services;

namespace Starcloud.App.Views.Shared;

/// <summary>
/// Mod 名称中文翻译（来源：MC 百科搜索页第一条模组条目的标题）。缓存优先：内存 → 磁盘
/// （mod_title_cache.json，英文原名 → 中文名）→ 联网解析；未命中先显示原名并后台解析，
/// 下一次列表刷新即显示中文；解析失败（无网络 / 页面结构变化）静默保留原名。
/// </summary>
public static class ModTitleHelper
{
    /// <summary>英文名 → 中文名；null = 已查过但无翻译（占位防重复请求）。
    /// 并发词典：后台预热与构建行数据的线程会同时读写。</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> Cache = [];
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private static bool _loaded;

    static ModTitleHelper() =>
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Starcloud Launcher)");

    private static string CachePath => Path.Combine(LauncherPaths.DataDir, "mod_title_cache.json");

    /// <summary>显示标题：命中翻译显示中文，否则原名（未命中的顺手发起后台解析）。</summary>
    /// <summary>测试可关闭联网解析（只保留缓存查询），避免 headless 测试触发真实网络。</summary>
    internal static bool NetworkResolveEnabled { get; set; } = true;

    public static string Display(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return title;
        EnsureLoaded();
        if (Cache.TryGetValue(title, out var zh)) return zh ?? title;
        Cache[title] = null;   // 占位，避免同名重复请求
        if (NetworkResolveEnabled) _ = ResolveAsync(title);
        return title;
    }

    /// <summary>异步取翻译：命中直接返回；未命中解析后返回（无翻译返回 null，供详情窗标题即时更新）。</summary>
    public static async Task<string?> GetAsync(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        EnsureLoaded();
        if (Cache.TryGetValue(title, out var zh)) return zh;
        Cache[title] = null;   // 占位，避免同名重复请求
        return await ResolveAsync(title);
    }

    /// <summary>
    /// 启动时后台预热：mod_title_cache.json 可能几 MB，读盘 + 反序列化不该发生在
    /// 用户点开下载页的那一帧。在 App 初始化时调用一次即可，之后 Display 纯内存。
    /// </summary>
    public static void Warmup() => Task.Run(EnsureLoaded);

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!File.Exists(CachePath)) return;
            var map = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(CachePath));
            if (map is null) return;
            foreach (var (k, v) in map) Cache[k] = v;
        }
        catch { /* 缓存损坏从零开始 */ }
    }

    private static async Task<string?> ResolveAsync(string title)
    {
        try
        {
            var url = $"https://search.mcmod.cn/s?key={Uri.EscapeDataString(title)}";
            var html = await Http.GetStringAsync(url);
            // 条目结构：<a ... href="https://www.mcmod.cn/class/3124.html"><em>Fabric</em><em>API</em></a>
            // 页面 URL 为 /class/<id>.html，关键词以 <em> 高亮分词包裹；相邻 <em> 之间补空格还原词距
            var m = Regex.Match(html, @"href=""[^""]*/class/\d+\.html""[^>]*>(.*?)</a>",
                RegexOptions.Singleline);
            if (!m.Success) return null;
            var zh = System.Net.WebUtility.HtmlDecode(
                Regex.Replace(Regex.Replace(m.Groups[1].Value, @"</em>\s*<em>", " "), "</?em>", "")).Trim();
            if (string.IsNullOrWhiteSpace(zh)) return null;
            await Gate.WaitAsync();
            try
            {
                Cache[title] = zh;
                File.WriteAllText(CachePath, JsonSerializer.Serialize(
                    Cache.Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => kv.Value!)));
            }
            finally { Gate.Release(); }
            return zh;
        }
        catch { return null; /* 翻译是尽力而为 */ }
    }
}
