using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Starcloud.App.Services;
using Starcloud.App.Services.Contracts;
using Starcloud.App.ViewModels;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.App.Tests;

/// <summary>
/// SavesLibraryViewModel 契约 seam：fake ISettingsStore（含 Changed 触发）+ fake 操作工厂。
/// 操作实例用真实 SavesLibraryOperations + 临时目录（重扫路径无法完全离盘，其余用例不碰磁盘）。
/// LauncherUi.State 的 IsBusy/PropertyChanged 属已知遗留读取，用与生产一致的 EnsureCreated 满足。
/// </summary>
[Collection("Version detail")] // LauncherUi.State 是共享单例，与相关集成测试串行避免忙标志互扰
public class SavesLibraryContractTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public void Search_and_version_filters_stay_unchanged()
    {
        var saves = new[]
        {
            new SaveInfo("folder", "Forest", null, 10, null, "", false, "root"),
            new SaveInfo("forest-copy", "World", null, 20, null, "全部", true, "root"),
            new SaveInfo("other", "World", null, 30, null, "fabric", true, "root")
        };
        Assert.Equal(2, SavesLibraryViewModel.Filter(saves, " FOREST ", null).Count);
        Assert.Same(saves[0], Assert.Single(SavesLibraryViewModel.Filter(saves, "forest", "")));
        Assert.Same(saves[1], Assert.Single(SavesLibraryViewModel.Filter(saves, "forest", "全部")));
        Assert.Empty(SavesLibraryViewModel.Filter(saves, "forest", "fabric"));
    }

    [AvaloniaFact]
    public async Task SettingsChanged_triggers_rescan_and_refills_rows()
    {
        using var temp = new TempRoot();
        var settings = new LauncherSettings { DotMinecraft = temp.Root };
        var store = new FakeSettingsStore(settings);
        var services = new FakeSavesLibraryServices(store)
        {
            NextOperations = () => new SavesLibraryOperations(new ManifestService(new DownloadService(() => settings)))
        };
        LauncherUi.EnsureCreated(AppServices.Instance);
        var vm = new SavesLibraryViewModel(services);
        vm.Attach();
        try
        {
            await vm.RefreshAsync().WaitAsync(Timeout);
            Assert.True(vm.CanEdit);
            Assert.Empty(vm.FilteredSaves);
            Assert.Equal(1, services.OperationsRequested);

            temp.WriteWorld("World", "森林世界");
            store.FireChanged();
            await WaitForAsync(() => vm.FilteredSaves.Count == 1);

            Assert.Equal(2, services.OperationsRequested); // 设置变更确实又触发了一次重扫
            Assert.Null(vm.ErrorText);
            Assert.Equal("森林世界", vm.FilteredSaves[0].Name);
            vm.SearchText = "找不到的词";
            Assert.Empty(vm.FilteredSaves);
            vm.SearchText = "";
            Assert.Single(vm.FilteredSaves);
        }
        finally { vm.Detach(); }
    }

    [AvaloniaFact]
    public async Task RunOperationAsync_skips_when_library_not_loaded()
    {
        var services = new FakeSavesLibraryServices(new FakeSettingsStore(new LauncherSettings { DotMinecraft = "C:\\saves-fake" }));
        LauncherUi.EnsureCreated(AppServices.Instance);
        var vm = new SavesLibraryViewModel(services);
        var invoked = false;
        await vm.RunOperationAsync("备份失败", (_, _) => { invoked = true; return "不应执行"; }).WaitAsync(Timeout);
        Assert.False(invoked);
        Assert.Equal(0, services.OperationsRequested);
        Assert.Null(vm.StatusText);
    }

    [AvaloniaFact]
    public async Task RunOperationAsync_skips_second_operation_while_busy()
    {
        using var temp = new TempRoot();
        var (vm, services) = await CreateLoadedAsync(temp);
        var entered = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var first = vm.RunOperationAsync("备份失败", (_, _) => { entered.SetResult(); release.Task.Wait(); return "已完成"; });
        await entered.Task.WaitAsync(Timeout);
        var secondInvoked = false;
        await vm.RunOperationAsync("备份失败", (_, _) => { secondInvoked = true; return "不应执行"; }).WaitAsync(Timeout);
        Assert.False(secondInvoked);                   // 忙碌中第二个操作被跳过
        Assert.Equal(2, services.OperationsRequested); // 被跳过的操作不再新建 operations
        release.SetResult();
        await first.WaitAsync(Timeout);
        Assert.Equal("已完成", vm.StatusText);
        Assert.Null(vm.ErrorText);
    }

    [AvaloniaFact]
    public async Task RunOperationAsync_reports_exact_error_and_preserves_it_across_refresh()
    {
        using var temp = new TempRoot();
        var (vm, services) = await CreateLoadedAsync(temp);
        await vm.RunOperationAsync("备份失败", (_, _) => throw new InvalidOperationException("世界被占用"), refresh: true).WaitAsync(Timeout);
        Assert.Equal("备份失败：世界被占用", vm.ErrorText); // refresh:true 的重扫成功后仍保留操作错误
        Assert.Null(vm.StatusText);
        Assert.Equal(3, services.OperationsRequested);     // 首扫 + 操作 + 失败后的重扫
    }

    [AvaloniaFact]
    public async Task Detach_stops_rescanning_on_settings_changed()
    {
        using var temp = new TempRoot();
        var settings = new LauncherSettings { DotMinecraft = temp.Root };
        var store = new FakeSettingsStore(settings);
        var services = new FakeSavesLibraryServices(store)
        {
            NextOperations = () => new SavesLibraryOperations(new ManifestService(new DownloadService(() => settings)))
        };
        LauncherUi.EnsureCreated(AppServices.Instance);
        var vm = new SavesLibraryViewModel(services);
        vm.Attach();
        await vm.RefreshAsync().WaitAsync(Timeout);
        vm.Detach();
        store.FireChanged();
        await PumpAsync();
        Assert.Equal(1, services.OperationsRequested); // 退订后设置变更不再触发重扫
    }

    private static async Task<(SavesLibraryViewModel Vm, FakeSavesLibraryServices Services)> CreateLoadedAsync(TempRoot temp)
    {
        var settings = new LauncherSettings { DotMinecraft = temp.Root };
        var store = new FakeSettingsStore(settings);
        var services = new FakeSavesLibraryServices(store)
        {
            NextOperations = () => new SavesLibraryOperations(new ManifestService(new DownloadService(() => settings)))
        };
        LauncherUi.EnsureCreated(AppServices.Instance);
        var vm = new SavesLibraryViewModel(services);
        for (var attempt = 0; attempt < 5 && !vm.CanEdit; attempt++)
        {
            await vm.RefreshAsync().WaitAsync(Timeout);
            await PumpAsync();
        }
        Assert.True(vm.CanEdit, "存档库未能完成首次加载。");
        return (vm, services);
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100; i++)
        {
            if (condition()) return;
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.Fail("等待重扫完成超时。");
    }

    private static async Task PumpAsync(int rounds = 5)
    {
        for (var i = 0; i < rounds; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
    }

    private sealed class FakeSettingsStore(LauncherSettings settings) : ISettingsStore
    {
        public LauncherSettings Current { get; private set; } = settings;
        public event Action? Changed;
        public Task<LauncherSettings> ReadAsync() => Task.FromResult(Current);
        public Task UpdateAsync(Action<LauncherSettings> update) { update(Current); Changed?.Invoke(); return Task.CompletedTask; }
        public Task SaveSelectionAsync(string root, string instanceId) => Task.CompletedTask;
        public Task SelectAccountAsync(string mode, string? uuid) => Task.CompletedTask;
        public Task ChangeDirectoryAsync(string path) => Task.CompletedTask;
        public Task SetHomeModeAsync(string mode) => Task.CompletedTask;
        public void FireChanged() => Changed?.Invoke();
    }

    private sealed class FakeSavesLibraryServices(FakeSettingsStore store) : ISavesLibraryServices
    {
        public Func<SavesLibraryOperations>? NextOperations { get; set; }
        public int OperationsRequested;

        public ISettingsStore Settings => store;
        public Func<SavesLibraryOperations> Operations => () =>
        {
            Interlocked.Increment(ref OperationsRequested);
            return NextOperations is { } create ? create() : null!;
        };
        public Func<Task> RefreshLauncher { get; set; } = () => Task.CompletedTask;
    }

    private sealed class TempRoot : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "stellaria-saves-contract-" + Guid.NewGuid().ToString("N"));

        public TempRoot() => Directory.CreateDirectory(Root);

        public void WriteWorld(string folder, string name)
        {
            var directory = Path.Combine(Root, "saves", folder);
            Directory.CreateDirectory(directory);
            using var gz = new GZipStream(File.Create(Path.Combine(directory, "level.dat")), CompressionMode.Compress);
            using var writer = new BinaryWriter(gz, Encoding.UTF8);
            writer.Write((byte)10); WriteString(writer, ""); writer.Write((byte)10); WriteString(writer, "Data");
            writer.Write((byte)8); WriteString(writer, "LevelName"); WriteString(writer, name);
            writer.Write((byte)4); WriteString(writer, "LastPlayed");
            Span<byte> number = stackalloc byte[8]; BinaryPrimitives.WriteInt64BigEndian(number, 1000); writer.Write(number);
            writer.Write((byte)0); writer.Write((byte)0);
        }

        private static void WriteString(BinaryWriter writer, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value); Span<byte> length = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)bytes.Length); writer.Write(length); writer.Write(bytes);
        }

        public void Dispose()
        {
            var resolved = Path.GetFullPath(Root);
            var temporary = Path.GetFullPath(Path.GetTempPath());
            if (!resolved.StartsWith(temporary, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(resolved).StartsWith("stellaria-saves-contract-", StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected test cleanup path.");
            if (Directory.Exists(resolved)) Directory.Delete(resolved, true);
        }
    }
}
