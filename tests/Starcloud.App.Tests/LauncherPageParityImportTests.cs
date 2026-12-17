using System.IO.Compression;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Starcloud.App.ViewModels;
using Starcloud.App.Views;
using Starcloud.App.Views.Shared;
using Starcloud.Core.Application.Services;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class LauncherPageParityImportTests
{
    [AvaloniaFact]
    public void Plain_text_buttons_center_their_content()
    {
        // Stellaria 的 Button 主题默认把内容对齐留成 Stretch，纯文字按钮会贴左显示；
        // App.xaml 的全局 Button 样式必须把它覆盖成居中，这里守住该行为。
        var button = new Button { Content = "下一步" };
        var window = new Window { Content = button };
        try
        {
            window.Show();
            window.UpdateLayout();
            Assert.Equal(HorizontalAlignment.Center, button.HorizontalContentAlignment);
            var presenter = button.GetVisualDescendants().OfType<ContentPresenter>().First();
            Assert.Equal(HorizontalAlignment.Center, presenter.HorizontalContentAlignment);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Version_page_renders_directory_actions_inside_the_button_templates()
    {
        var window = new Starcloud.App.MainWindow();
        try
        {
            window.Show();
            window.NavigateToPage("Versions");
            window.UpdateLayout();
            var page = Assert.IsType<VersionsPage>(window.FindControl<ContentControl>("PageHost")!.Content);
            // 版本页已改成「文件夹列表 + 版本列表」两栏：工具栏的导入/刷新按钮被左栏动作取代。
            foreach (var label in new[] { "添加 .minecraft 文件夹", "导入整合包" })
            {
                var text = Assert.Single(page.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == label);
                Assert.True(text.IsEffectivelyVisible);
                Assert.True(text.Bounds.Width > 0 && text.Bounds.Height > 0);
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Pages_load_production_Xaml_and_community_entries_retain_the_actual_search_hit()
    {
        Assert.IsType<DownloadBrowserViewModel>(new DownloadPage().DataContext);
        Assert.NotNull(new VersionsPage().Content);
        var hit = new ModrinthHit { ProjectId = "actual-project", Slug = "actual-slug", Title = "Sodium",
            Description = "Renderer", Downloads = 1200, Author = "Author", Loaders = ["fabric"], DateModified = new DateTime(2026, 11, 1) };
        var entry = DownloadEntry.FromProject(hit, "mod");
        Assert.Same(hit, entry.Project);
        Assert.False(entry.IsVanilla);
        Assert.Equal(hit.ProjectId, entry.Id);
        Assert.Contains("fabric", entry.Metadata);
        Assert.Contains("Author", entry.Metadata);
        Assert.Equal("查看可安装版本", entry.ActionLabel);
    }

    [AvaloniaFact]
    public async Task Real_mrpack_import_applies_client_overrides_and_publishes_an_isolated_instance()
    {
        using var fixture = new ImportFixture();
        var id = await fixture.Install("New pack");
        Assert.Equal("New pack", id);
        var installed = Path.Combine(fixture.Game, "versions", id);
        Assert.Equal("client", await File.ReadAllTextAsync(Path.Combine(installed, "config", "example.txt")));
        Assert.False(File.Exists(Path.Combine(installed, "server.properties")));
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(installed, id + ".json")));
        Assert.Equal("1.20.1", json.RootElement.GetProperty("inheritsFrom").GetString());
        Assert.Equal("isolated", new InstanceSettingsStore(fixture.Game).Get(id).Isolation);
        Assert.Empty(Directory.GetDirectories(Path.Combine(fixture.Game, "versions"), ".starcloud-import-*"));
        Assert.False(File.Exists(Path.Combine(fixture.Game, "config", "example.txt")));
    }

    [AvaloniaFact]
    public async Task Existing_instance_is_never_overwritten()
    {
        using var fixture = new ImportFixture();
        var original = Path.Combine(fixture.Game, "versions", "1.20.1", "1.20.1.json");
        var before = await File.ReadAllTextAsync(original);
        await Assert.ThrowsAsync<IOException>(() => fixture.Install("1.20.1"));
        Assert.Equal(before, await File.ReadAllTextAsync(original));
        Assert.Empty(Directory.GetDirectories(Path.Combine(fixture.Game, "versions"), ".starcloud-import-*"));
    }

    [AvaloniaFact]
    public async Task Cancelled_import_does_not_publish_an_instance()
    {
        using var fixture = new ImportFixture();
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Install("Cancelled pack", cancelled.Token));
        Assert.False(Directory.Exists(Path.Combine(fixture.Game, "versions", "Cancelled pack")));
    }

    [AvaloniaFact]
    public async Task Missing_Minecraft_dependency_and_unsupported_loaders_fail_before_creating_an_instance()
    {
        using var missing = new ImportFixture(new Dictionary<string, string>());
        await Assert.ThrowsAsync<InvalidDataException>(() => missing.Install("Missing game"));
        Assert.False(Directory.Exists(Path.Combine(missing.Game, "versions", "Missing game")));
        using var unsupported = new ImportFixture(new Dictionary<string, string> { ["minecraft"] = "1.20.1", ["unknown-loader"] = "1" });
        await Assert.ThrowsAsync<NotSupportedException>(() => unsupported.Install("Unsupported loader"));
        Assert.False(Directory.Exists(Path.Combine(unsupported.Game, "versions", "Unsupported loader")));
    }

    [AvaloniaFact]
    public async Task Invalid_instance_name_cannot_escape_the_versions_directory()
    {
        using var fixture = new ImportFixture();
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Install("../outside"));
        Assert.False(Directory.Exists(Path.Combine(fixture.Game, "outside")));
    }

    private sealed class ImportFixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "stellaria-page-parity-import-" + Guid.NewGuid().ToString("N"));
        private readonly string _pack;
        private readonly LauncherSettings _settings;
        private readonly DownloadService _download;
        public string Game { get; }
        public ImportFixture(Dictionary<string, string>? dependencies = null)
        {
            Game = Path.Combine(_root, "minecraft");
            var parent = Path.Combine(Game, "versions", "1.20.1");
            Directory.CreateDirectory(parent);
            File.WriteAllText(Path.Combine(parent, "1.20.1.json"), "{\"id\":\"1.20.1\",\"type\":\"release\"}");
            _settings = new LauncherSettings { DotMinecraft = Game };
            _download = new DownloadService(() => _settings);
            _pack = Path.Combine(_root, "test.mrpack");
            using var archive = ZipFile.Open(_pack, ZipArchiveMode.Create);
            Write(archive, "modrinth.index.json", JsonSerializer.Serialize(new
            {
                formatVersion = 1, game = "minecraft", name = "Test pack", versionId = "1", files = Array.Empty<object>(),
                dependencies = dependencies ?? new Dictionary<string, string> { ["minecraft"] = "1.20.1" }
            }));
            Write(archive, "overrides/config/example.txt", "base");
            Write(archive, "client-overrides/config/example.txt", "client");
            Write(archive, "server-overrides/server.properties", "server-only");
        }
        public Task<string> Install(string name, CancellationToken ct = default)
        {
            var installer = new InstallerService(_download);
            var coordinator = new VersionInstallCoordinator(() => _settings, installer,
                new ForgeInstallerService(_download, new JavaService(_download)));
            return MrPackFlow.InstallPackageAsync(
                _pack, name, _settings, _download, new ManifestService(_download), coordinator, ct: ct);
        }
        private static void Write(ZipArchive archive, string path, string text)
        { using var writer = new StreamWriter(archive.CreateEntry(path).Open()); writer.Write(text); }
        public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
    }
}
