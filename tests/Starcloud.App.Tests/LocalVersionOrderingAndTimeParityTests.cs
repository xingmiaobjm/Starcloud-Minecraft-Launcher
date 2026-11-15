using System.Globalization;
using Starcloud.App.Services;
using Starcloud.App.Services.Contracts;
using Starcloud.App.ViewModels;
using Starcloud.Core.Services;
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
            Assert.Equal(expected, LocalVersionItem.FormatLastPlayed(time, new DateTime(2026, 11, 12, 0, 5, 0)));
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
    public async Task Versions_filters_preserve_input_order_independently_of_home_priority()
    {
        // 独立 VM：契约 fake 驱动公开 API，不污染 LauncherUi 的全局状态，也不写磁盘。
        LocalVersionItem[] scanned =
        [
            Item("m-match", "packs", false, false),
            Item("a-match", "packs", false, true),
            Item("z-other", null, true, false),
            Item("b-match", "packs", false, false),
        ];
        var settings = new FakeSettingsStore(new LauncherSettings { LastVersion = "a-match" });
        var snapshot = new FakeSnapshotService(new LauncherSnapshot(
            "unused", ["unused"], scanned, [], "a-match", "microsoft", "installed", null));
        var state = new LauncherViewModel(settings, snapshot, new FakeVersionManagement(),
            new FakeLaunchCoordinator(), new FakeInitialization(), new FakeAvatarService());

        await state.InitializeAsync();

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

    // 与 LauncherViewModelContractTests 相同形状的契约 fake（private 嵌套类无法跨文件复用）。
    private sealed class FakeSettingsStore(LauncherSettings settings) : ISettingsStore
    {
        public LauncherSettings Current { get; } = settings;
        public event Action? Changed;
        public Task<LauncherSettings> ReadAsync() => Task.FromResult(Current);
        public Task UpdateAsync(Action<LauncherSettings> update) { update(Current); Changed?.Invoke(); return Task.CompletedTask; }
        public Task SaveSelectionAsync(string root, string instanceId) => Task.CompletedTask;
        public Task SelectAccountAsync(string mode, string? uuid) => Task.CompletedTask;
        public Task ChangeDirectoryAsync(string path) => Task.CompletedTask;
        public Task SetHomeModeAsync(string mode) => Task.CompletedTask;
    }

    private sealed class FakeSnapshotService(LauncherSnapshot snapshot) : IVersionSnapshotService
    {
        public Task<LauncherSnapshot> GetAsync() => Task.FromResult(snapshot);
    }

    private sealed class FakeVersionManagement : IVersionManagementService
    {
        public Task DeleteAsync(LocalVersionItem item) => Task.CompletedTask;
        public Task<VersionProfile> ReadProfileAsync(LocalVersionItem item) => Task.FromResult(new VersionProfile());
        public Task UpdateProfileAsync(LocalVersionItem item, Action<VersionProfile> update) => Task.CompletedTask;
        public Task SetFlagAsync(LocalVersionItem item, bool favorite) => Task.CompletedTask;
        public Task<PreflightReport> CheckFilesAsync(LocalVersionItem item) => Task.FromResult(new PreflightReport());
        public Task RepairFilesAsync(LocalVersionItem item, IProgress<BatchProgress> progress, CancellationToken ct) => Task.CompletedTask;
        public Task<LocalVersionOperationSource> CaptureLocalVersionOperationAsync(LocalVersionItem item) => throw new NotSupportedException();
        public Task ApplyLocalVersionOperationAsync(LocalVersionOperationSource source, string newId,
            bool copy, bool copyContent, bool confirmed) => throw new NotSupportedException();
    }

    private sealed class FakeLaunchCoordinator : ILaunchCoordinator
    {
        public event Action<LocalVersionItem, int, string>? GameExited;
        public Task<LaunchStarted> LaunchAsync(LocalVersionItem item, string mode, string? uuid,
            IProgress<string> progress, CancellationToken ct) => Task.FromResult(new LaunchStarted(1234, true));
    }

    private sealed class FakeInitialization : IAppInitialization
    {
        public void RetryInitialization() { }
        public Task InitializeAsync() => Task.CompletedTask;
        public Task ShutdownAsync() => Task.CompletedTask;
    }

    private sealed class FakeAvatarService : IAccountAvatarService
    {
        public Task<byte[]?> ReadHeadAsync(StoredAccount? account) => Task.FromResult<byte[]?>(null);
    }
}
