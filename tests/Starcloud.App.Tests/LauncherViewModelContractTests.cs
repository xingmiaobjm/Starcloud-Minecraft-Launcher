using Starcloud.App.Services;
using Starcloud.App.Services.Contracts;
using Starcloud.App.ViewModels;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.App.Tests;

/// <summary>页面/ViewModel 契约 seam：不启动 AppServices、不碰真实磁盘/网络。</summary>
public class LauncherViewModelContractTests
{
    [Fact]
    public async Task 快照与启动只依赖契约()
    {
        var settings = new LauncherSettings { LastVersion = "1.20.1", DotMinecraft = "C:\\fake" };
        var account = new StoredAccount { Uuid = "00000000-0000-0000-0000-000000000001", Username = "Tester", Type = "offline", IsDefault = true };
        var item = new LocalVersionItem("1.20.1", "C:\\fake", "vanilla", "release",
            "1.20.1", null, false, 0, null, false, false, null, null);
        var state = new FakeSettingsStore(settings);
        var snapshot = new FakeSnapshotService(new LauncherSnapshot(
            "C:\\fake", ["C:\\fake"], [item], [account], "1.20.1", "offline", "installed", null));
        var launch = new FakeLaunchCoordinator();
        var vm = new LauncherViewModel(state, snapshot, new FakeVersionManagement(),
            launch, new FakeInitialization(), new FakeAvatarService());

        await vm.InitializeAsync();

        Assert.Single(vm.InstalledVersions);
        Assert.Equal("1.20.1", vm.SelectedVersion?.Id);
        Assert.Equal("Tester", vm.SelectedAccount?.Username);

        await vm.LaunchVersionAsync(item);

        Assert.True(launch.Called);
        Assert.Equal("1.20.1", launch.LastVersion);
    }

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
        public bool Called { get; private set; }
        public string? LastVersion { get; private set; }
        public event Action<LocalVersionItem, int, string>? GameExited;
        public Task<LaunchStarted> LaunchAsync(LocalVersionItem item, string mode, string? uuid,
            IProgress<string> progress, CancellationToken ct)
        {
            Called = true; LastVersion = item.Id;
            return Task.FromResult(new LaunchStarted(1234, true));
        }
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
