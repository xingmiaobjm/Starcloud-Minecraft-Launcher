using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Starcloud.App.Services.Contracts;
using Starcloud.App.ViewModels;
using Starcloud.App.Views;
using Starcloud.App.Views.Dialogs;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.App.Tests;

/// <summary>运行状态页/工具箱/投影工作区的契约 seam：不启动 AppServices、不碰真实进程与资源管理器。</summary>
public class RunningLabContractTests
{
    [AvaloniaFact]
    public async Task 运行状态页只依赖契约且退出事件触发列表刷新()
    {
        var services = new FakeRunningStatusServices();
        var page = new RunningStatusPage(services);
        var window = new Window { Content = page };
        try
        {
            window.Show();
            // OnLoaded 在后台任务里配置监视器；等它跑完再 RunJobs 冲掉首次渲染。
            for (var i = 0; !services.Started && i < 100; i++) await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(1, services.EnsureInitializedCount);
            Assert.NotNull(services.DotMinecraftProvider);
            Assert.Equal("C:\\fake\\.minecraft", services.DotMinecraftProvider!());
            var empty = page.FindControl<Border>("EmptyCard")!;
            var combo = page.FindControl<ComboBox>("InstanceCombo")!;
            Assert.True(empty.IsVisible);
            Assert.Null(combo.ItemsSource);

            // 会话出现 → Changed 事件 → 列表刷新出该实例并进入英雄卡片
            services.SetSessions([Session(4321, "1.21.4")]);
            services.RaiseChanged();
            Dispatcher.UIThread.RunJobs();
            Assert.False(empty.IsVisible);
            Assert.Equal(1, ((System.Collections.ICollection?)combo.ItemsSource)?.Count ?? 0);

            // 会话退出（快照与实例清空）→ 列表清空并回到空态卡片
            services.SetSessions([]);
            services.RaiseChanged();
            Dispatcher.UIThread.RunJobs();
            Assert.True(empty.IsVisible);
            Assert.Equal(0, ((System.Collections.ICollection?)combo.ItemsSource)?.Count ?? 0);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void 工具箱窗口位置经契约持久化而不触碰AppServices()
    {
        var services = new FakeToolboxWindowServices();
        var window = new ToolboxWindow(services);
        try
        {
            window.Show();
            window.Position = new Avalonia.PixelPoint(120, 88);
            window.Close();
        }
        finally
        {
            if (window.IsVisible) window.Close();
        }
        Assert.Equal(120, services.Settings.ToolboxWindowX);
        Assert.Equal(88, services.Settings.ToolboxWindowY);
    }

    [Fact]
    public async Task 投影目标移除后拒绝转移且Reveal缺失文件抛FileNotFoundException()
    {
        using var fixture = new WorkspaceFixture();
        fixture.Profile("isolated", "isolated");
        var path = fixture.File("schematics/build.nbt", "source");
        var scan = fixture.Workspace.Scan();
        var source = Assert.Single(scan.Entries);
        var target = scan.Targets.Single(t => t.VersionId == "isolated");
        Assert.True(target.Isolated);

        Directory.Delete(Path.Combine(fixture.Root, "versions", "isolated"), true);
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Workspace.TransferAsync(source, target, false));
        Assert.Equal("目标实例已经移除，请刷新列表。", failure.Message);
        Assert.True(File.Exists(path));

        // 缺失文件在进入资源管理器之前就被拒绝，测试因此不会真的打开资源管理器。
        var missing = path + ".missing";
        var reveal = Assert.Throws<FileNotFoundException>(() => ProjectionPageWorkspace.Reveal(missing));
        Assert.Equal("文件不存在。", reveal.Message);
    }

    private static GameRunInfo Session(int pid, string version) =>
        new(pid, version, DateTime.Now.AddMinutes(-2), TimeSpan.FromMinutes(2), false, default);

    private sealed class FakeRunningStatusServices : IRunningStatusServices
    {
        public int EnsureInitializedCount { get; private set; }
        public Func<string>? DotMinecraftProvider { get; private set; }
        public bool Started { get; private set; }
        private IReadOnlyList<GameRunInfo> _instances = [];

        public Task EnsureInitializedAsync() { EnsureInitializedCount++; return Task.CompletedTask; }
        public string DotMinecraft => "C:\\fake\\.minecraft";
        public event Action<GameRunInfo?>? Changed;
        public GameRunInfo? Current => _instances.FirstOrDefault();
        public IReadOnlyList<GameRunInfo> Instances => _instances;
        public GameLaunchContext? LaunchContext => null;
        public bool SamplingPaused => false;
        public bool CollectGpu { get; set; } = true;
        public int IntervalMs { get; set; } = 1000;
        public void Configure(Func<string> dotMcProvider) => DotMinecraftProvider = dotMcProvider;
        public void Start() => Started = true;
        public IReadOnlyList<GameRunSample> Samples(int last) => [];
        public IReadOnlyList<string> TailLog(int count) => [];
        public bool Select(int pid) => _instances.Any(i => i.Pid == pid);
        public void Kill(int pid) { }

        public void SetSessions(IReadOnlyList<GameRunInfo> instances) => _instances = instances;
        public void RaiseChanged() => Changed?.Invoke(Current);
    }

    private sealed class FakeToolboxWindowServices : IToolboxWindowServices
    {
        public LauncherSettings Settings { get; } = new();
        public Task UpdateAsync(Action<LauncherSettings> update) { update(Settings); return Task.CompletedTask; }
    }

    private sealed class WorkspaceFixture : IDisposable
    {
        public string Parent { get; } = Path.Combine(Path.GetTempPath(), "stellaria-running-lab-" + Guid.NewGuid().ToString("N"));
        public string Root => Path.Combine(Parent, "minecraft");
        public ProjectionPageWorkspace Workspace { get; }
        public WorkspaceFixture() { Directory.CreateDirectory(Root); Workspace = new(new LauncherSettings { DotMinecraft = Root, VersionIsolated = false }); }
        public string File(string relative, string content) { var path = Path.Combine(Root, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)!); System.IO.File.WriteAllText(path, content); return path; }
        public void Profile(string id, string isolation) { File($"versions/{id}/{id}.json", $"{{\"id\":\"{id}\"}}"); var store = new InstanceSettingsStore(Root); store.Set(id, new VersionProfile { Isolation = isolation }); store.Save(); }
        public void Dispose() { if (Directory.Exists(Parent)) Directory.Delete(Parent, true); }
    }
}
