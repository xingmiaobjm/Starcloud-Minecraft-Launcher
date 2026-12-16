// Phase 5：多插件市场源并发拉取、按 id 去重保留最高版本、单源超时/错误降级、默认源回落与名称持久化。

using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Starcloud.Core.Plugins.Market;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.Core.Tests;

public class MarketSourceClientTests
{
    private static PluginMarketSource Source(string id, string name, string url, bool enabled = true) =>
        new() { Id = id, Name = name, Url = url, Enabled = enabled };

    private static string Catalog(params (string Id, string Version)[] plugins) =>
        JsonSerializer.Serialize(new
        {
            plugins = plugins.Select(p => new
            {
                id = p.Id,
                name = "插件 " + p.Id,
                version = p.Version,
                description = "测试插件",
                author = "Starcloud",
                category = "utility",
                download_url = $"https://plugins.example.com/{p.Id}.mclplug",
                sha256 = new string('a', 64),
                size = 2048,
                official = false,
                api_version = "2.0",
                permissions = new[] { "launcher:network" },
            }),
        });

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }

    [Fact]
    public async Task 两源并发拉取并按来源标记条目()
    {
        var started = 0;
        var bothStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new StubHandler(async (req, ct) =>
        {
            // 两个请求必须同时进入处理器才算并发；串行实现会在 WaitAsync 处超时失败。
            if (Interlocked.Increment(ref started) == 2) bothStarted.TrySetResult();
            await bothStarted.Task.WaitAsync(TimeSpan.FromSeconds(3), ct);
            var host = req.RequestUri!.Host;
            return host == "one.example"
                ? Json(Catalog(("com.example.one", "1.0.0")))
                : Json(Catalog(("com.example.two", "1.0.0")));
        }));
        var client = new MarketSourceClient(http, TimeSpan.FromSeconds(5));

        var result = await client.FetchAsync(
        [
            Source("a", "仓库甲", "https://one.example/plugins.json"),
            Source("b", "仓库乙", "https://two.example/plugins.json"),
        ]);

        Assert.Empty(result.Failures);
        Assert.Equal(2, result.Sources.Count);
        Assert.Equal(2, result.Entries.Count);
        Assert.Equal("仓库甲", result.Entries.Single(e => e.Id == "com.example.one").SourceName);
        Assert.Equal("b", result.Entries.Single(e => e.Id == "com.example.two").SourceId);
        Assert.Equal("仓库乙", result.Entries.Single(e => e.Id == "com.example.two").SourceName);
        Assert.Contains("launcher:network", result.Entries[0].Permissions);
    }

    [Fact]
    public async Task 同一插件按id去重并保留最高版本()
    {
        using var http = new HttpClient(new StubHandler((req, _) =>
        {
            var body = req.RequestUri!.Host == "old.example"
                ? Catalog(("com.example.dup", "1.9.0"), ("com.example.old", "1.0.0"))
                : Catalog(("com.example.dup", "1.10.0"), ("com.example.new", "2.0.0"));
            return Task.FromResult(Json(body));
        }));
        var client = new MarketSourceClient(http, TimeSpan.FromSeconds(5));

        var result = await client.FetchAsync(
        [
            Source("old", "旧仓库", "https://old.example/plugins.json"),
            Source("new", "新仓库", "https://new.example/plugins.json"),
        ]);

        Assert.Empty(result.Failures);
        Assert.Equal(3, result.Entries.Count);
        var dup = Assert.Single(result.Entries, e => e.Id == "com.example.dup");
        Assert.Equal("1.10.0", dup.Version);
        Assert.Equal("new", dup.SourceId);
        Assert.Equal("新仓库", dup.SourceName);
        Assert.True(MarketSourceClient.CompareVersions("1.10.0", "1.9.0") > 0);
        Assert.True(MarketSourceClient.CompareVersions("v2.0.0", "2.0.0") == 0);
    }

    [Fact]
    public async Task 单源超时降级不影响其它源()
    {
        using var http = new HttpClient(new StubHandler(async (req, ct) =>
        {
            if (req.RequestUri!.Host == "slow.example")
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return Json(Catalog());
            }
            return Json(Catalog(("com.example.fast", "1.0.0")));
        }));
        var client = new MarketSourceClient(http, TimeSpan.FromMilliseconds(150));
        var watch = Stopwatch.StartNew();

        var result = await client.FetchAsync(
        [
            Source("slow", "慢仓库", "https://slow.example/plugins.json"),
            Source("fast", "快仓库", "https://fast.example/plugins.json"),
        ]);

        watch.Stop();
        Assert.Single(result.Entries, e => e.Id == "com.example.fast" && e.SourceName == "快仓库");
        var failure = Assert.Single(result.Failures);
        Assert.Equal("慢仓库", failure.SourceName);
        Assert.Equal("https://slow.example/plugins.json", failure.Url);
        Assert.Contains("超时", failure.Message);
        Assert.Equal(2, result.Sources.Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"超时降级耗时过长：{watch.Elapsed}");
    }

    [Fact]
    public async Task 单源HTTP错误被隔离且带状态码()
    {
        using var http = new HttpClient(new StubHandler((req, _) =>
        {
            if (req.RequestUri!.Host == "broken.example")
                return Task.FromResult(Json("not found", HttpStatusCode.NotFound));
            return Task.FromResult(Json(Catalog(("com.example.ok", "3.1.4"))));
        }));
        var client = new MarketSourceClient(http, TimeSpan.FromSeconds(5));

        var result = await client.FetchAsync(
        [
            Source("broken", "坏仓库", "https://broken.example/plugins.json"),
            Source("ok", "好仓库", "https://ok.example/plugins.json"),
        ]);

        var entry = Assert.Single(result.Entries);
        Assert.Equal("com.example.ok", entry.Id);
        Assert.Equal("3.1.4", entry.Version);
        var failure = Assert.Single(result.Failures);
        Assert.Equal("坏仓库", failure.SourceName);
        Assert.Contains("404", failure.Message);
    }

    [Fact]
    public async Task 禁用的仓库不参与拉取()
    {
        var calls = 0;
        using var http = new HttpClient(new StubHandler((_, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(Json(Catalog(("com.example.enabled", "1.0.0"))));
        }));
        var client = new MarketSourceClient(http, TimeSpan.FromSeconds(5));

        var result = await client.FetchAsync(
        [
            Source("on", "启用的仓库", "https://on.example/plugins.json"),
            Source("off", "停用的仓库", "https://off.example/plugins.json", enabled: false),
        ]);

        Assert.Equal(1, calls);
        Assert.Single(result.Sources);
        Assert.Equal("on", result.Sources[0].Id);
        Assert.Empty(result.Failures);
        Assert.Single(result.Entries);
    }

    [Fact]
    public void 未配置仓库时回落到官方仓库()
    {
        var effective = PluginMarketSourceDefaults.Effective([]);
        var official = Assert.Single(effective);
        Assert.Equal(PluginMarketSourceDefaults.OfficialId, official.Id);
        Assert.Equal(PluginMarketSourceDefaults.OfficialName, official.Name);
        Assert.True(official.Enabled);
        Assert.Equal(PluginMarketSourceDefaults.OfficialUrl, official.Url);
    }

    [Fact]
    public void 自定义仓库名称随设置JSON持久化()
    {
        var original = new LauncherSettings
        {
            PluginMarketSources =
            [
                new PluginMarketSource
                {
                    Id = "team",
                    Name = "团队私有仓库",
                    Url = "https://plugins.team.example/v1/plugins",
                    Enabled = false,
                },
                new PluginMarketSource
                {
                    Id = "official",
                    Name = "官方镜像（改名）",
                    Url = "https://mirror.example/v1/plugins",
                    Enabled = true,
                },
            ],
        };

        var json = JsonSerializer.Serialize(original);
        Assert.Contains("plugin_market_sources", json);
        var loaded = JsonSerializer.Deserialize<LauncherSettings>(json)!;

        Assert.Equal(2, loaded.PluginMarketSources.Count);
        var team = loaded.PluginMarketSources[0];
        Assert.Equal("team", team.Id);
        Assert.Equal("团队私有仓库", team.Name);
        Assert.Equal("https://plugins.team.example/v1/plugins", team.Url);
        Assert.False(team.Enabled);

        var effective = PluginMarketSourceDefaults.Effective(loaded.PluginMarketSources);
        Assert.Equal(["团队私有仓库", "官方镜像（改名）"], effective.Select(s => s.Name).ToArray());
    }
}
