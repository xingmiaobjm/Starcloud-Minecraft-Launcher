using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Starcloud.App.Services;
using Starcloud.App.Services.Contracts;
using Starcloud.App.ViewModels;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.App.Tests;

/// <summary>首页启动中卡片：步骤/百分比来自启动协调器的真实回报，启动结束后清空并恢复正常卡片。</summary>
public sealed class LaunchingCardTests
{
    [AvaloniaFact]
    public async Task 启动中暴露真实步骤与百分比_结束后清空恢复()
    {
        var settings = new LauncherSettings { LastVersion = "1.20.1", DotMinecraft = "C:\\fake" };
        var account = new StoredAccount { Uuid = "00000000-0000-0000-0000-000000000001", Username = "Tester", Type = "offline", IsDefault = true };
        var item = new LocalVersionItem("1.20.1", "C:\\fake", "vanilla", "release",
            "1.20.1", null, false, 0, null, false, false, null, null);
        var snapshot = new LauncherSnapshot("C:\\fake", ["C:\\fake"], [item], [account], "1.20.1", "offline", "installed", null);
        var launch = new ControllableLaunchCoordinator();
        var vm = new LauncherViewModel(new FakeSettingsStore(settings), new FakeSnapshotService(snapshot),
            new FakeVersionManagement(), launch, new FakeInitialization(), new FakeAvatarService());
        await vm.InitializeAsync();

        Assert.False(vm.IsLaunching);
        Assert.Equal("离线登录", vm.AccountModeLabel);
        Assert.Null(vm.StatusText);
        Assert.False(vm.HasLaunchPercent);
        Assert.Equal("进行中", vm.LaunchProgressText);

        var launchTask = vm.LaunchVersionAsync(item);
        Dispatcher.UIThread.RunJobs();

        Assert.True(vm.IsLaunching);
        Assert.Equal("正在准备启动…", vm.StatusText);
        Assert.False(vm.HasLaunchPercent);
        Assert.Equal("进行中", vm.LaunchProgressText);

        // 没有总体百分比的阶段：步骤照实显示，进度条保持不确定态，不编造数值。
        launch.Report("正在检查游戏文件…");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("正在检查游戏文件…", vm.StatusText);
        Assert.Null(vm.LaunchPercent);
        Assert.False(vm.HasLaunchPercent);
        Assert.Equal("进行中", vm.LaunchProgressText);

        // 补全文件阶段：百分比从协调器文案尾部解析。
        launch.Report("正在补全游戏文件… 42.4%");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("正在补全游戏文件… 42.4%", vm.StatusText);
        Assert.Equal(42.4, vm.LaunchPercent);
        Assert.True(vm.HasLaunchPercent);
        Assert.Equal(42.4, vm.LaunchProgressValue);
        Assert.Equal("42%", vm.LaunchProgressText);

        // 进入下一阶段后回到不确定态。
        launch.Report("正在启动游戏进程…");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("正在启动游戏进程…", vm.StatusText);
        Assert.Null(vm.LaunchPercent);
        Assert.False(vm.HasLaunchPercent);
        Assert.Equal("进行中", vm.LaunchProgressText);

        launch.Complete(new LaunchStarted(4321, false));
        await launchTask;
        Dispatcher.UIThread.RunJobs();

        Assert.False(vm.IsLaunching);
        Assert.Null(vm.StatusText);
        Assert.False(vm.HasStatus);
        Assert.Null(vm.LaunchPercent);
        Assert.False(vm.HasLaunchPercent);
    }

    [AvaloniaFact]
    public async Task 启动失败后卡片状态清空并保留错误()
    {
        var settings = new LauncherSettings { LastVersion = "1.20.1", DotMinecraft = "C:\\fake" };
        var account = new StoredAccount { Uuid = "00000000-0000-0000-0000-000000000001", Username = "Tester", Type = "offline", IsDefault = true };
        var item = new LocalVersionItem("1.20.1", "C:\\fake", "vanilla", "release",
            "1.20.1", null, false, 0, null, false, false, null, null);
        var snapshot = new LauncherSnapshot("C:\\fake", ["C:\\fake"], [item], [account], "1.20.1", "offline", "installed", null);
        var launch = new ControllableLaunchCoordinator();
        var vm = new LauncherViewModel(new FakeSettingsStore(settings), new FakeSnapshotService(snapshot),
            new FakeVersionManagement(), launch, new FakeInitialization(), new FakeAvatarService());
        await vm.InitializeAsync();

        var launchTask = vm.LaunchVersionAsync(item);
        Dispatcher.UIThread.RunJobs();
        launch.Report("正在补全游戏文件… 10%");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(10, vm.LaunchPercent);

        launch.Fail(new InvalidOperationException("缺少继承版本 1.19.4"));
        await launchTask;
        Dispatcher.UIThread.RunJobs();

        Assert.False(vm.IsLaunching);
        Assert.Null(vm.StatusText);
        Assert.Null(vm.LaunchPercent);
        Assert.True(vm.HasError);
        Assert.Contains("缺少继承版本 1.19.4", vm.ErrorText);
    }

    private sealed class ControllableLaunchCoordinator : ILaunchCoordinator
    {
        private readonly TaskCompletionSource<LaunchStarted> _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private IProgress<string>? _progress;

        public event Action<LocalVersionItem, int, string>? GameExited { add { } remove { } }

        public Task<LaunchStarted> LaunchAsync(LocalVersionItem item, string mode, string? uuid,
            IProgress<string> progress, CancellationToken ct)
        {
            _progress = progress;
            return _completion.Task;
        }

        public void Report(string message) => _progress!.Report(message);
        public void Complete(LaunchStarted started) => _completion.SetResult(started);
        public void Fail(Exception error) => _completion.SetException(error);
    }

    private sealed class FakeSettingsStore(LauncherSettings settings) : ISettingsStore
    {
        public LauncherSettings Current { get; } = settings;
        public event Action? Changed { add { } remove { } }
        public Task<LauncherSettings> ReadAsync() => Task.FromResult(Current);
        public Task UpdateAsync(Action<LauncherSettings> update) { update(Current); return Task.CompletedTask; }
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
