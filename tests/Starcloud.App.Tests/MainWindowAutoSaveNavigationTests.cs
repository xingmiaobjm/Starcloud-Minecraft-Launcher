using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Starcloud.App.Services;
using Starcloud.App.Views;
using Starcloud.Core.Services;
using Stellaria.Controls.Controls;
using Xunit;

namespace Starcloud.App.Tests;

[Collection("Version detail")]
public sealed class MainWindowAutoSaveNavigationTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    [AvaloniaFact]
    public async Task Ordinary_void_navigation_stays_synchronous_and_async_navigation_is_awaitable()
    {
        await using var f = await Fixture.CreateAsync(openDetail: false);
        ExpandNavigation(f.Window);
        f.Window.NavigateToPage("Home");
        Assert.Equal("Home", f.Window.CurrentPage);
        Assert.False(f.Window.IsNavigationPaneOpen);
        Assert.IsType<HomePage>(f.Host.Content);

        var navigation = f.Window.NavigateToPageAsync("Versions");
        Assert.True(navigation.IsCompletedSuccessfully);
        Assert.True(await navigation);
        Assert.Equal("Versions", f.Window.CurrentPage);
        Assert.Equal("Versions", Assert.IsType<ShellRoute>(f.Navigation.SelectedItem).Id);
        Assert.Null(f.Footer.SelectedItem);
        Assert.Throws<ArgumentException>(() => f.Window.NavigateToPage("not-a-route"));
        Assert.Equal("Versions", f.Window.CurrentPage);
    }

    [AvaloniaTheory]
    [InlineData("async", "Home")]
    [InlineData("void", "Home")]
    [InlineData("sidebar", "Home")]
    [InlineData("footer", "Settings")]
    [InlineData("request", "Home")]
    [InlineData("shortcut", "Accounts")]
    public async Task Every_shell_entry_retains_invalid_draft_and_flushes_valid_draft_before_detach(string entry, string target)
    {
        await using var f = await Fixture.CreateAsync();
        var detail = f.Detail;
        var navigationBefore = f.Navigation.SelectedItem;
        var footerBefore = f.Footer.SelectedItem;
        var selectedVersionBefore = AppServices.Instance.State.SelectedVersion?.Id;
        var profileBefore = File.ReadAllText(f.StorePath);
        ExpandNavigation(f.Window);
        Text(detail, "NoteInput").Text = "retained draft";
        Text(detail, "ServerInput").Text = "bad host";

        Assert.False(await NavigateViaAsync(f, entry, target));
        Assert.Same(detail, f.Host.Content);
        Assert.Equal("VersionDetail", f.Window.CurrentPage);
        Assert.Equal(f.FirstId, detail.CurrentVersionId);
        Assert.Same(navigationBefore, f.Navigation.SelectedItem);
        Assert.Same(footerBefore, f.Footer.SelectedItem);
        Assert.Equal(selectedVersionBefore, AppServices.Instance.State.SelectedVersion?.Id);
        Assert.True(f.Window.IsNavigationPaneOpen);
        Assert.True(f.Host.IsEnabled);
        Assert.Equal("retained draft", Text(detail, "NoteInput").Text);
        Assert.Equal("bad host", Text(detail, "ServerInput").Text);
        Assert.Equal(profileBefore, File.ReadAllText(f.StorePath));

        Text(detail, "ServerInput").Text = "server.example.org:25565";
        Assert.True(await NavigateViaAsync(f, entry, target));
        Assert.Equal(target, f.Window.CurrentPage);
        Assert.NotSame(detail, f.Host.Content);
        Assert.False(f.Window.IsNavigationPaneOpen);
        Assert.True(f.Host.IsEnabled);
        var saved = f.Profile(f.FirstId);
        Assert.Equal("retained draft", saved.Note);
        Assert.Equal("server.example.org:25565", saved.ServerAddress);
        Assert.True(saved.Favorite);
        Assert.True(saved.Pinned);
        Assert.Equal(321, saved.PlaySeconds);
        var selected = target == "Settings" ? f.Footer.SelectedItem : f.Navigation.SelectedItem;
        Assert.Equal(target, Assert.IsType<ShellRoute>(selected).Id);

        // This is the actual previous editor, not a mocked save callback. A detached
        // page must not be able to persist a later stale edit to the same profile.
        Text(detail, "NoteInput").Text = "stale detached edit";
        Assert.False(await detail.FlushAutoSaveAsync());
        Assert.Equal("retained draft", f.Profile(f.FirstId).Note);
    }

    [AvaloniaFact]
    public async Task Switching_instances_validates_old_draft_saves_it_and_checks_the_loaded_instance()
    {
        await using var f = await Fixture.CreateAsync();
        var first = f.Detail;
        ExpandNavigation(f.Window);
        Text(first, "NoteInput").Text = "first instance edited";
        Text(first, "ServerInput").Text = "bad host";

        Assert.False(await f.Window.NavigateToPageAsync("version-detail", f.SecondId));
        Assert.Same(first, f.Host.Content);
        Assert.Equal(f.FirstId, first.CurrentVersionId);
        Assert.True(f.Window.IsNavigationPaneOpen);
        Assert.Equal("original note", f.Profile(f.FirstId).Note);
        Assert.Equal("original note", f.Profile(f.SecondId).Note);

        Text(first, "ServerInput").Text = null;
        Assert.True(await f.Window.NavigateToPageAsync("version-detail", f.SecondId));
        var second = f.Detail;
        Assert.NotSame(first, second);
        Assert.Equal(f.SecondId, second.CurrentVersionId);
        Assert.Equal("first instance edited", f.Profile(f.FirstId).Note);
        Assert.Equal("original note", Text(second, "NoteInput").Text);
        Assert.False(f.Window.IsNavigationPaneOpen);
        Assert.Equal("Versions", Assert.IsType<ShellRoute>(f.Navigation.SelectedItem).Id);
        Assert.False(await first.FlushAutoSaveAsync());

        Text(second, "NoteInput").Text = "same instance flush";
        Assert.True(await f.Window.NavigateToPageAsync("VersionDetail", f.SecondId));
        Assert.Same(second, f.Host.Content);
        Assert.Equal("same instance flush", f.Profile(f.SecondId).Note);
    }

    [AvaloniaFact]
    public async Task RequestNavigation_switches_instances_through_the_same_flush_boundary()
    {
        await using var f = await Fixture.CreateAsync();
        var first = f.Detail;
        Text(first, "NoteInput").Text = "request draft";
        Text(first, "ServerInput").Text = "bad host";
        AppServices.Instance.State.RequestNavigation("version-detail", f.SecondId);
        if (NavigationInFlight(f.Window) is { } rejected) Assert.False(await rejected.WaitAsync(Timeout));
        Assert.Same(first, f.Host.Content);
        Assert.Equal(f.FirstId, first.CurrentVersionId);

        Text(first, "ServerInput").Text = null;
        AppServices.Instance.State.RequestNavigation("version-detail", f.SecondId);
        if (NavigationInFlight(f.Window) is { } switching) Assert.True(await switching.WaitAsync(Timeout));
        Assert.Equal(f.SecondId, f.Detail.CurrentVersionId);
        Assert.Equal("request draft", f.Profile(f.FirstId).Note);
    }

    [AvaloniaFact]
    public async Task Missing_or_partially_loaded_target_keeps_the_original_editor_and_session()
    {
        await using var f = await Fixture.CreateAsync();
        var first = f.Detail;
        var navigationBefore = f.Navigation.SelectedItem;
        ExpandNavigation(f.Window);
        Assert.False(await f.Window.NavigateToPageAsync("version-detail"));
        Assert.False(await f.Window.NavigateToPageAsync("version-detail", "absent-" + Guid.NewGuid().ToString("N")));

        // Keep the installed-version snapshot but remove this fixture's directory.
        // OpenAsync reads a real profile then fails partway through DisplayAsync.
        var targetDirectory = f.VersionDirectory(f.SecondId);
        RequireTemp(targetDirectory);
        Directory.Delete(targetDirectory, recursive: true);
        Assert.False(await f.Window.NavigateToPageAsync("version-detail", f.SecondId));
        Assert.Same(first, f.Host.Content);
        Assert.Equal(f.FirstId, first.CurrentVersionId);
        Assert.Equal("VersionDetail", f.Window.CurrentPage);
        Assert.Same(navigationBefore, f.Navigation.SelectedItem);
        Assert.True(f.Window.IsNavigationPaneOpen);
        Assert.True(f.Host.IsEnabled);

        Text(first, "NoteInput").Text = "still editable after failed load";
        Assert.True(await first.FlushAutoSaveAsync());
        Assert.Equal("still editable after failed load", f.Profile(f.FirstId).Note);
    }

    [AvaloniaFact]
    public async Task Disk_write_failure_rejects_navigation_and_preserves_a_retryable_draft()
    {
        await using var f = await Fixture.CreateAsync();
        var detail = f.Detail;
        var original = File.ReadAllText(f.StorePath);
        using (await HoldDiskAsync()) File.WriteAllText(f.StorePath, "{broken JSON");
        try
        {
            Text(detail, "NoteInput").Text = "retry after disk failure";
            Assert.False(await f.Window.NavigateToPageAsync("Home"));
            Assert.Same(detail, f.Host.Content);
            Assert.Equal("VersionDetail", f.Window.CurrentPage);
            Assert.True(f.Host.IsEnabled);
            Assert.Equal("{broken JSON", File.ReadAllText(f.StorePath));
            Assert.Equal("retry after disk failure", Text(detail, "NoteInput").Text);
        }
        finally
        {
            using (await HoldDiskAsync()) File.WriteAllText(f.StorePath, original);
        }
        Assert.True(await f.Window.NavigateToPageAsync("Home"));
        Assert.Equal("retry after disk failure", f.Profile(f.FirstId).Note);
    }

    [AvaloniaFact]
    public async Task Repeated_navigation_during_real_disk_write_cannot_replace_the_first_destination()
    {
        await using var f = await Fixture.CreateAsync();
        var detail = f.Detail;
        ExpandNavigation(f.Window);
        Task<bool>? firstNavigation = null;
        try
        {
            using (await HoldDiskAsync())
            {
                Text(detail, "NoteInput").Text = "blocked disk draft";
                firstNavigation = f.Window.NavigateToPageAsync("Home");
                Assert.False(firstNavigation.IsCompleted);
                Assert.Same(detail, f.Host.Content);
                Assert.False(f.Host.IsEnabled);
                Assert.False(await f.Window.NavigateToPageAsync("Settings"));
                f.Footer.SelectedItem = Route(f.Footer, "Settings");
                AppServices.Instance.State.RequestNavigation("accounts");
                Assert.Same(firstNavigation, NavigationInFlight(f.Window));
                Assert.Equal("Versions", Assert.IsType<ShellRoute>(f.Navigation.SelectedItem).Id);
                Assert.Null(f.Footer.SelectedItem);
                Assert.True(f.Window.IsNavigationPaneOpen);
            }
            Assert.True(await firstNavigation.WaitAsync(Timeout));
            Assert.Equal("Home", f.Window.CurrentPage);
            Assert.Equal("blocked disk draft", f.Profile(f.FirstId).Note);
            Assert.Equal("Home", Assert.IsType<ShellRoute>(f.Navigation.SelectedItem).Id);
            Assert.Null(f.Footer.SelectedItem);
            Assert.True(f.Host.IsEnabled);
        }
        finally { if (firstNavigation is not null) await firstNavigation.WaitAsync(Timeout); }
    }

    [AvaloniaTheory]
    [InlineData("native")]
    [InlineData("button")]
    [InlineData("async")]
    public async Task Every_close_entry_blocks_invalid_data_then_saves_before_closing(string entry)
    {
        await using var f = await Fixture.CreateAsync();
        var detail = f.Detail;
        ExpandNavigation(f.Window);
        Text(detail, "NoteInput").Text = "draft before close";
        Text(detail, "ServerInput").Text = "bad host";
        Assert.False(await CloseViaAsync(f.Window, entry).WaitAsync(Timeout));
        Assert.True(f.Window.IsVisible);
        Assert.Same(detail, f.Host.Content);
        Assert.Equal("VersionDetail", f.Window.CurrentPage);
        Assert.Equal(f.FirstId, detail.CurrentVersionId);
        Assert.Equal("original note", f.Profile(f.FirstId).Note);
        Assert.Equal("draft before close", Text(detail, "NoteInput").Text);
        Assert.True(f.Window.IsNavigationPaneOpen);
        Assert.True(f.Host.IsEnabled);

        Task<bool>? closing = null;
        try
        {
            using (await HoldDiskAsync())
            {
                Text(detail, "ServerInput").Text = null;
                closing = CloseViaAsync(f.Window, entry);
                Assert.Same(closing, f.Window.CloseWithFlushAsync());
                f.Window.Close();
                Assert.Same(closing, f.Window.CloseWithFlushAsync());
                Assert.False(closing.IsCompleted);
                Assert.True(f.Window.IsVisible);
                Assert.False(f.Host.IsEnabled);
                Assert.False(await f.Window.NavigateToPageAsync("Home"));
                AppServices.Instance.State.RequestNavigation("versions");
                Assert.Same(detail, f.Host.Content);
            }
            Assert.True(await closing.WaitAsync(Timeout));
            Assert.False(f.Window.IsVisible);
            Assert.Equal("draft before close", f.Profile(f.FirstId).Note);
            Assert.Null(f.Profile(f.FirstId).ServerAddress);
            Assert.False(await detail.FlushAutoSaveAsync());
        }
        finally { if (closing is not null) await closing.WaitAsync(Timeout); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Native_close_waits_for_navigation_or_instance_load_and_prevents_its_commit(bool switchInstance)
    {
        await using var f = await Fixture.CreateAsync();
        var detail = f.Detail;
        Task<bool>? navigation = null, closing = null;
        try
        {
            using (await HoldDiskAsync())
            {
                // The ordinary route blocks in the old draft's write; the instance
                // route has no dirty draft and blocks in the new editor's real read.
                if (!switchInstance) Text(detail, "NoteInput").Text = "save before native close";
                navigation = switchInstance
                    ? f.Window.NavigateToPageAsync("version-detail", f.SecondId)
                    : f.Window.NavigateToPageAsync("Home");
                Assert.False(navigation.IsCompleted);
                f.Window.Close();
                closing = f.Window.CloseWithFlushAsync();
                Assert.Same(closing, f.Window.CloseWithFlushAsync());
                Assert.False(closing.IsCompleted);
                Assert.Same(detail, f.Host.Content);
                Assert.False(f.Host.IsEnabled);
                Assert.True(f.Window.IsVisible);
                Assert.False(await f.Window.NavigateToPageAsync("Settings"));
            }
            Assert.False(await navigation.WaitAsync(Timeout));
            Assert.True(await closing.WaitAsync(Timeout));
            Assert.False(f.Window.IsVisible);
            Assert.Equal("VersionDetail", f.Window.CurrentPage);
            Assert.Same(detail, f.Host.Content);
            Assert.Equal(switchInstance ? "original note" : "save before native close", f.Profile(f.FirstId).Note);
        }
        finally
        {
            if (navigation is not null) await navigation.WaitAsync(Timeout);
            if (closing is not null) await closing.WaitAsync(Timeout);
        }
    }

    [AvaloniaFact]
    public async Task Another_closing_handler_can_veto_without_cancelling_the_editors_save_session()
    {
        await using var f = await Fixture.CreateAsync();
        var detail = f.Detail;
        EventHandler<WindowClosingEventArgs> veto = (_, e) => e.Cancel = true;
        f.Window.Closing += veto;
        try
        {
            Text(detail, "NoteInput").Text = "saved before veto";
            Assert.False(await f.Window.CloseWithFlushAsync().WaitAsync(Timeout));
            Assert.True(f.Window.IsVisible);
            Assert.Same(detail, f.Host.Content);
            Assert.True(f.Host.IsEnabled);
            Assert.Equal("saved before veto", f.Profile(f.FirstId).Note);
            Text(detail, "NoteInput").Text = "edited after veto";
            Assert.True(await detail.FlushAutoSaveAsync());
            Assert.Equal("edited after veto", f.Profile(f.FirstId).Note);
        }
        finally { f.Window.Closing -= veto; }
        Assert.True(await f.Window.CloseWithFlushAsync().WaitAsync(Timeout));
    }

    private static async Task<bool> NavigateViaAsync(Fixture f, string entry, string target)
    {
        switch (entry)
        {
            case "async": return await f.Window.NavigateToPageAsync(target).WaitAsync(Timeout);
            case "void": f.Window.NavigateToPage(target); break;
            case "sidebar": f.Navigation.SelectedItem = Route(f.Navigation, target); break;
            case "footer": f.Footer.SelectedItem = Route(f.Footer, target); break;
            case "request": AppServices.Instance.State.RequestNavigation(target.ToLowerInvariant()); break;
            case "shortcut":
                var button = f.Window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, target));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                break;
            default: throw new ArgumentOutOfRangeException(nameof(entry));
        }
        // Void/event entry points expose no awaitable result. Observe the same real
        // operation rather than launching a second navigation or waiting a fixed delay.
        if (NavigationInFlight(f.Window) is { } pending) return await pending.WaitAsync(Timeout);
        return f.Window.CurrentPage == target;
    }

    private static Task<bool> CloseViaAsync(MainWindow window, string entry)
    {
        switch (entry)
        {
            case "native": window.Close(); break;
            case "button": window.FindControl<Button>("CloseButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); break;
            case "async": break;
            default: throw new ArgumentOutOfRangeException(nameof(entry));
        }
        return window.CloseWithFlushAsync();
    }

    private static ShellRoute Route(StellariaList list, string id) => list.ItemsSource!.Cast<ShellRoute>().Single(route => route.Id == id);
    private static TextBox Text(VersionDetailPage page, string name) => page.FindControl<TextBox>(name)!;
    private static void ExpandNavigation(MainWindow window)
    {
        if (!window.IsNavigationPaneOpen)
            window.FindControl<Button>("NavigationToggle")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(window.IsNavigationPaneOpen);
    }
    private static Task<bool>? NavigationInFlight(MainWindow window) =>
        (Task<bool>?)typeof(MainWindow).GetField("_shellNavigation", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window);
    private static SemaphoreSlim DiskGate() => (SemaphoreSlim)typeof(AppServices)
        .GetField("_diskGate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(AppServices.Instance)!;
    private static async Task<IDisposable> HoldDiskAsync()
    {
        var gate = DiskGate();
        Assert.True(await gate.WaitAsync(Timeout));
        return new DiskLease(gate);
    }
    private sealed class DiskLease(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
    private static void RequireTemp(string path)
    {
        var prefix = Path.GetFullPath(TestAppBuilder.TestRoot) + Path.DirectorySeparatorChar;
        Assert.True(Path.GetFullPath(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase),
            "The test may only access the headless bootstrap's temporary directory.");
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public string FirstId { get; } = "shell-first-" + Guid.NewGuid().ToString("N");
        public string SecondId { get; } = "shell-second-" + Guid.NewGuid().ToString("N");
        private string? _root;
        public MainWindow Window { get; private set; } = null!;
        public ContentControl Host => Window.FindControl<ContentControl>("PageHost")!;
        public StellariaList Navigation => Window.FindControl<StellariaList>("NavigationList")!;
        public StellariaList Footer => Window.FindControl<StellariaList>("FooterList")!;
        public VersionDetailPage Detail => Assert.IsType<VersionDetailPage>(Host.Content);
        public string StorePath => Path.Combine(_root!, "starcloud", "version-settings.json");
        public string VersionDirectory(string id)
        {
            Assert.True(id == FirstId || id == SecondId);
            var path = Path.Combine(_root!, "versions", id);
            RequireTemp(path);
            return path;
        }
        public VersionProfile Profile(string id) => new InstanceSettingsStore(_root!).Get(id);

        public static async Task<Fixture> CreateAsync(bool openDetail = true)
        {
            // Check redirection BEFORE touching the singleton service graph.
            RequireTemp(LauncherPaths.DataDir);
            await AppServices.InitializeAsync().WaitAsync(Timeout);
            var f = new Fixture { _root = Path.GetFullPath(AppServices.Instance.Settings.DotMinecraft) };
            RequireTemp(f._root);
            try
            {
                using (await HoldDiskAsync())
                {
                    var store = new InstanceSettingsStore(f._root);
                    foreach (var id in new[] { f.FirstId, f.SecondId })
                    {
                        var directory = f.VersionDirectory(id);
                        Directory.CreateDirectory(directory);
                        File.WriteAllText(Path.Combine(directory, id + ".json"), JsonSerializer.Serialize(new
                        { id, type = "release", mainClass = "net.minecraft.client.main.Main" }));
                        store.Set(id, new VersionProfile
                        { Isolation = "isolated", Note = "original note", Favorite = true, Pinned = true, PlaySeconds = 321 });
                    }
                    store.Save();
                }
                await AppServices.Instance.State.RefreshAsync().WaitAsync(Timeout);
                Assert.Contains(AppServices.Instance.State.InstalledVersions, item => item.Id == f.FirstId);
                Assert.Contains(AppServices.Instance.State.InstalledVersions, item => item.Id == f.SecondId);
                f.Window = new MainWindow();
                f.Window.Show();
                Assert.True(await f.Window.NavigateToPageAsync("Versions").WaitAsync(Timeout));
                if (openDetail)
                {
                    Assert.True(await f.Window.NavigateToPageAsync("version-detail", f.FirstId).WaitAsync(Timeout));
                    Assert.Equal(f.FirstId, f.Detail.CurrentVersionId);
                }
                return f;
            }
            catch
            {
                await f.DisposeAsync();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (Window is not null)
            {
                if (NavigationInFlight(Window) is { } pending) await pending.WaitAsync(Timeout);
                if (Window.IsVisible && Host.Content is VersionDetailPage detail)
                {
                    Text(detail, "ServerInput").Text = null;
                }
                Assert.True(await Window.CloseWithFlushAsync().WaitAsync(Timeout));
            }
            if (_root is null) return;
            RequireTemp(_root);
            using (await HoldDiskAsync())
            {
                // Reload, then remove only this fixture's IDs. Never restore a whole
                // shared profile file over another test's or launcher's changes.
                var store = new InstanceSettingsStore(_root);
                foreach (var id in new[] { FirstId, SecondId })
                {
                    store.Remove(id);
                    var directory = VersionDirectory(id);
                    if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
                }
                store.Save();
            }
            await AppServices.Instance.State.RefreshAsync().WaitAsync(Timeout);
        }
    }
}
