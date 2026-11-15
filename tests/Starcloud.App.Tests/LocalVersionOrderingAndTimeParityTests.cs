using System.Globalization;
using System.Reflection;
using Starcloud.App.Services;
using Starcloud.App.ViewModels;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class LocalVersionOrderingAndTimeParityTests
{
    [Theory]
    [InlineData(null, "从未启动")]
    [InlineData("2026-11-12 00:01", "今天 00:01")]
    [InlineData("2026-11-11 23:59", "昨天 23:59")]
    [InlineData("2026-11-10 23:59", "2 天前")]
    [InlineData("2026-10-14 23:59", "29 天前")]
    [InlineData("2026-10-13 23:59", "1 个月前")]
    [InlineData("2026-09-14 23:59", "1 个月前")]
    [InlineData("2026-09-13 23:59", "2 个月前")]
    [InlineData("2025-11-13 23:59", "12 个月前")]
    [InlineData("2025-11-12 23:59", "2025-11-12")]
    [InlineData("2026-11-12 23:59", "今天 23:59")]
    [InlineData("2026-11-13 14:32", "今天 14:32")]
    public void Last_played_matches_WinUI_calendar_boundaries(string? timestamp, string expected)
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            DateTime? time = timestamp is null ? null
                : DateTime.ParseExact(timestamp, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            var format = typeof(LocalVersionItem).GetMethod("FormatLastPlayed", BindingFlags.Static | BindingFlags.NonPublic)!;
            var actual = format.Invoke(null, [time, new DateTime(2026, 11, 12, 0, 5, 0)]);
            Assert.Equal(expected, Assert.IsType<string>(actual));
        }
        finally { CultureInfo.CurrentCulture = previousCulture; }
    }

    [Fact]
    public void Last_played_property_uses_the_calendar_formatter()
    {
        var item = Item("version", null, false, false);
        Assert.Equal("从未启动", item.LastPlayedText);
        // Future timestamps follow WinUI's <= 0 branch and avoid a midnight race.
        item = item with { LastPlayedAt = DateTime.Now.Date.AddDays(1).AddHours(14).AddMinutes(32) };
        Assert.Equal("今天 14:32", item.LastPlayedText);
    }

    [Fact]
    public void Versions_filters_preserve_input_order_independently_of_home_priority()
    {
        // Isolate view-model state with the actual service type; no shared settings or disk writes.
        var services = (AppServices)Activator.CreateInstance(typeof(AppServices), nonPublic: true)!;
        services.Settings.LastVersion = "a-match";
        // 独立 VM：不污染 LauncherUi 的全局状态。
        var state = new LauncherViewModel(services.SettingsStore, services.Snapshots,
            services.VersionManagement, services.LaunchCoordinator,
            services.Initialization, services.AccountAvatars);
        LocalVersionItem[] scanned =
        [
            Item("m-match", "packs", false, false),
            Item("a-match", "packs", false, true),
            Item("z-other", null, true, false),
            Item("b-match", "packs", false, false),
        ];
        typeof(LauncherViewModel).GetField("_installed", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(state, scanned);
        typeof(LauncherViewModel).GetMethod("ApplyFilters", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(state, null);

        Assert.Equal(scanned, state.FilteredVersions);
        Assert.Equal(new[] { "z-other", "a-match", "m-match", "b-match" }, state.HomeVersions.Select(i => i.Id));

        state.SearchText = "match";
        Assert.Equal(new[] { "m-match", "a-match", "b-match" }, state.FilteredVersions.Select(i => i.Id));
        state.SelectedCategory = "packs";
        Assert.Equal(new[] { "m-match", "a-match", "b-match" }, state.FilteredVersions.Select(i => i.Id));
        state.SearchText = "";
        Assert.Equal(new[] { "m-match", "a-match", "b-match" }, state.FilteredVersions.Select(i => i.Id));
        state.SelectedCategory = "未分类";
        Assert.Equal("z-other", Assert.Single(state.FilteredVersions).Id);
        state.SelectedCategory = "全部";
        Assert.Equal(scanned, state.FilteredVersions);
    }

    private static LocalVersionItem Item(string id, string? category, bool pinned, bool favorite) =>
        new(id, "unused", "vanilla", "release", null, category, false, 0, null, pinned, favorite, null, null);
}
