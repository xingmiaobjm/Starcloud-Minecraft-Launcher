// Phase 5：插件市场多仓库在页面模型上的接线（仓库筛选、保存自定义仓库名并重新加载）。

using Starcloud.App.Services.Contracts;
using Starcloud.App.Views;
using Starcloud.Core.Plugins.Market;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.App.Tests;

public class PluginsMarketModelTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "sc-plugins-market-tests", Guid.NewGuid().ToString("N"));

    public PluginsMarketModelTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
        GC.SuppressFinalize(this);
    }

    private PluginsPageBackend Backend() => new(_root, "0.0.0", new PluginsPageRuntime(null, null));

    private sealed class FakeSettingsStore : ISettingsStore
    {
        public LauncherSettings Current { get; } = new();
        public event Action? Changed;
        public int UpdateCount { get; private set; }
        public Task<LauncherSettings> ReadAsync() => Task.FromResult(Current);
        public Task UpdateAsync(Action<LauncherSettings> update)
        {
            update(Current);
            UpdateCount++;
            Changed?.Invoke();
            return Task.CompletedTask;
        }
        public Task SaveSelectionAsync(string root, string instanceId) => Task.CompletedTask;
        public Task SelectAccountAsync(string mode, string? uuid) => Task.CompletedTask;
        public Task ChangeDirectoryAsync(string path) => Task.CompletedTask;
        public Task SetHomeModeAsync(string mode) => Task.CompletedTask;
    }

    private sealed class FakeMarket : IPluginMarketSource
    {
        public List<IReadOnlyList<PluginMarketSource>> Requests { get; } = [];
        public List<PluginsMarketEntry> Entries { get; } = [];
        public List<MarketSourceFailure> Failures { get; } = [];

        public Task<PluginsMarketFetchResult> FetchAsync(
            IReadOnlyList<PluginMarketSource> sources,
            CancellationToken ct = default)
        {
            Requests.Add(sources.Select(s => s.Clone()).ToList());
            var enabled = sources.Where(s => s.Enabled).ToList();
            return Task.FromResult(new PluginsMarketFetchResult(Entries, Failures, enabled));
        }

        public Task<string> DownloadAsync(PluginsMarketEntry entry, CancellationToken ct = default) =>
            Task.FromResult("");
    }

    private static PluginsMarketEntry Entry(string id, string sourceId, string sourceName, bool official = false) => new()
    {
        Id = id,
        Name = "插件 " + id,
        Version = "1.0.0",
        Category = "应用插件",
        DownloadUrl = $"https://plugins.example.com/{id}.mclplug",
        Official = official,
        SourceId = sourceId,
        SourceName = sourceName,
    };

    [Fact]
    public async Task 仓库下拉显示全部与各启用仓库并按选中仓库筛选()
    {
        var settings = new FakeSettingsStore();
        settings.Current.PluginMarketSources =
        [
            new PluginMarketSource { Id = "official", Name = "官方改名", Url = "https://a.example/plugins.json", Enabled = true },
            new PluginMarketSource { Id = "team", Name = "团队仓库", Url = "https://b.example/plugins.json", Enabled = true },
            new PluginMarketSource { Id = "off", Name = "停用仓库", Url = "https://c.example/plugins.json", Enabled = false },
        ];
        var market = new FakeMarket();
        market.Entries.Add(Entry("com.example.a", "official", "官方改名", official: true));
        market.Entries.Add(Entry("com.example.b", "team", "团队仓库"));
        var model = new PluginsPageModel(Backend(), market, settings);

        await model.OpenMarketAsync();

        Assert.Equal(["全部仓库", "官方改名", "团队仓库"], model.MarketSourceOptions.Select(o => o.Name).ToArray());
        Assert.Equal(2, model.MarketTotalCount);
        Assert.Equal("全部仓库", model.SelectedMarketSource?.Name);

        model.SelectedMarketSource = model.MarketSourceOptions.Single(o => o.Id == "team");

        Assert.Equal(1, model.MarketTotalCount);
        var group = Assert.Single(model.MarketGroups);
        var row = Assert.Single(group.Items);
        Assert.Equal("com.example.b", row.Id);
        Assert.True(model.MarketHasFilter);
    }

    [Fact]
    public async Task 保存自定义仓库名后持久化并在重新打开时继续使用()
    {
        var settings = new FakeSettingsStore();
        var market = new FakeMarket();
        market.Entries.Add(Entry("com.example.a", "official", "镜像仓库"));
        var model = new PluginsPageModel(Backend(), market, settings);
        await model.OpenMarketAsync();
        Assert.Equal(PluginMarketSourceDefaults.OfficialName, market.Requests[0].Single().Name);

        var saved = await model.SaveMarketSourcesAsync(
        [
            new PluginMarketSource { Id = "official", Name = "镜像仓库", Url = "https://mirror.example/plugins.json", Enabled = true },
            new PluginMarketSource { Id = "team", Name = "团队仓库", Url = "https://team.example/plugins.json", Enabled = false },
        ]);

        Assert.True(saved);
        Assert.Equal(1, settings.UpdateCount);
        Assert.Equal(["镜像仓库", "团队仓库"], settings.Current.PluginMarketSources.Select(s => s.Name).ToArray());
        // 保存后市场已重新拉取，使用的就是持久化后的名称。
        Assert.Equal(["镜像仓库", "团队仓库"], market.Requests[^1].Select(s => s.Name).ToArray());
        Assert.Equal(["全部仓库", "镜像仓库"], model.MarketSourceOptions.Select(o => o.Name).ToArray());

        // 新建页面模型读取同一份设置，自定义名称仍然生效。
        var reloaded = new PluginsPageModel(Backend(), new FakeMarket(), settings);
        var names = (await reloaded.ReadMarketSourcesAsync()).Select(s => s.Name).ToArray();
        Assert.Equal(["镜像仓库", "团队仓库"], names);
    }

    [Fact]
    public async Task 部分仓库失败仍展示成功仓库的条目()
    {
        var settings = new FakeSettingsStore();
        settings.Current.PluginMarketSources =
        [
            new PluginMarketSource { Id = "ok", Name = "好仓库", Url = "https://ok.example/plugins.json", Enabled = true },
            new PluginMarketSource { Id = "bad", Name = "坏仓库", Url = "https://bad.example/plugins.json", Enabled = true },
        ];
        var market = new FakeMarket();
        market.Entries.Add(Entry("com.example.ok", "ok", "好仓库"));
        market.Failures.Add(new MarketSourceFailure("bad", "坏仓库", "https://bad.example/plugins.json", "请求超时（25 秒）"));
        var model = new PluginsPageModel(Backend(), market, settings);

        await model.OpenMarketAsync();

        Assert.False(model.HasMarketError);
        Assert.False(model.IsMarketErrorBlocking);
        Assert.Equal(1, model.MarketTotalCount);
        Assert.Contains(model.MarketGroups, g => g.Items.Any(e => e.Id == "com.example.ok"));
    }

    [Fact]
    public async Task 所有仓库失败时进入可重试错误态且保留失败源名()
    {
        var settings = new FakeSettingsStore();
        settings.Current.PluginMarketSources =
        [
            new PluginMarketSource { Id = "bad1", Name = "坏仓库一", Url = "https://bad1.example/plugins.json", Enabled = true },
            new PluginMarketSource { Id = "bad2", Name = "坏仓库二", Url = "https://bad2.example/plugins.json", Enabled = true },
        ];
        var market = new FakeMarket();
        market.Failures.Add(new MarketSourceFailure("bad1", "坏仓库一", "https://bad1.example/plugins.json", "服务返回 HTTP 500"));
        market.Failures.Add(new MarketSourceFailure("bad2", "坏仓库二", "https://bad2.example/plugins.json", "请求超时（25 秒）"));
        var model = new PluginsPageModel(Backend(), market, settings);

        await model.OpenMarketAsync();

        Assert.True(model.HasMarketError);
        Assert.True(model.IsMarketErrorBlocking);
        Assert.Contains("坏仓库一", model.MarketError);
        Assert.Contains("坏仓库二", model.MarketError);
        Assert.Contains("HTTP 500", model.MarketError);
    }
}
