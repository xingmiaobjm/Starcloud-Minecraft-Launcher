using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Starcloud.App.Services;
using Starcloud.App.ViewModels;
using Starcloud.App.Views;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.App.Tests;

[Collection("Version detail")]
public sealed class VersionDetailAutoSaveTests
{
    [AvaloniaFact]
    public async Task Load_and_unchanged_flush_do_not_write_or_leave_an_idle_timer()
    {
        using var f = new Fixture();
        var before = File.ReadAllText(f.Store.FilePath);
        var page = await f.OpenPage();
        try
        {
            Assert.Null(Field("_autoSaveDelay").GetValue(page));
            Assert.True(await page.FlushAutoSaveAsync());
            Assert.Equal(before, File.ReadAllText(f.Store.FilePath));
            Assert.Null(Field("_autoSaveDelay").GetValue(page));
            Assert.False((bool)Field("_autoSaveNeedsRefresh").GetValue(page)!);
        }
        finally { page.CancelAutoSave(); }
    }

    [AvaloniaFact]
    public async Task Burst_is_debounced_500ms_then_persists_real_profile_without_shared_refresh()
    {
        using var f = new Fixture();
        var page = await f.OpenPage();
        try
        {
            var before = File.ReadAllText(f.Store.FilePath);
            Text(page, "CategoryInput").Text = "first";
            await Task.Delay(300);
            Assert.Equal(before, File.ReadAllText(f.Store.FilePath));
            Text(page, "CategoryInput").Text = "  final category  ";
            await Task.Delay(300); // >500ms since first edit, <500ms since the last edit.
            Assert.Equal(before, File.ReadAllText(f.Store.FilePath));
            await Until(() => f.Profile().Category == "final category" &&
                ((SemaphoreSlim)Field("_autoSaveGate").GetValue(page)!).CurrentCount == 1);
            Assert.True(f.Profile().Favorite);
            Assert.True(f.Profile().Pinned);
            Assert.Equal(321, f.Profile().PlaySeconds);
            Assert.Equal("retained.png", f.Profile().IconPath);
            Assert.Equal("final category", TextBlock(page, "CategoryBadgeText").Text);
            Assert.True((bool)Field("_autoSaveNeedsRefresh").GetValue(page)!);
            Assert.Null(Field("_autoSaveDelay").GetValue(page));
            // Only the version-local profile may have changed, never global settings.
            Assert.Equal(f.SettingsBefore, File.ReadAllText(LauncherPaths.SettingsFile));
        }
        finally { page.CancelAutoSave(); }
    }

    [AvaloniaFact]
    public async Task Changes_while_populating_controls_are_suppressed_until_successful_load_hook()
    {
        using var f = new Fixture();
        var page = await f.OpenPage();
        try
        {
            var before = File.ReadAllText(f.Store.FilePath);
            page.BeginAutoSaveLoad();
            Text(page, "NoteInput").Text = "programmatic load, not an edit";
            await Task.Delay(600);
            Assert.Equal(before, File.ReadAllText(f.Store.FilePath));
            Assert.Null(Field("_autoSaveDelay").GetValue(page));
            // In production DisplayAsync has just assigned the loaded values at this point.
            Text(page, "NoteInput").Text = f.Profile().Note;
            page.CompleteAutoSaveLoad();
            Assert.True(await page.FlushAutoSaveAsync());
            Assert.Equal(before, File.ReadAllText(f.Store.FilePath));
        }
        finally { page.CancelAutoSave(); }
    }

    [AvaloniaFact]
    public async Task Explicit_flush_saves_immediately_and_invalid_data_blocks_leaving_until_fixed()
    {
        using var f = new Fixture();
        var page = await f.OpenPage();
        try
        {
            Text(page, "NoteInput").Text = "flush before 500ms";
            Assert.True(await page.FlushAutoSaveAsync());
            Assert.Equal("flush before 500ms", f.Profile().Note);
            var before = File.ReadAllText(f.Store.FilePath);
            Text(page, "ServerInput").Text = "bad host";
            Text(page, "NoteInput").Text = "must not partially save";
            Assert.False(await page.FlushAutoSaveAsync());
            Assert.Equal(before, File.ReadAllText(f.Store.FilePath));
            Assert.StartsWith("保存失败：", TextBlock(page, "StatusText").Text);
            Assert.Null(Field("_autoSaveDelay").GetValue(page));
            Text(page, "ServerInput").Text = "server.example.org:25565";
            Assert.True(await page.FlushAutoSaveAsync());
            Assert.Equal("must not partially save", f.Profile().Note);
            Assert.Equal("server.example.org:25565", f.Profile().ServerAddress);
        }
        finally { page.CancelAutoSave(); }
    }

    [AvaloniaFact]
    public async Task Loaded_invalid_draft_is_rejected_even_without_a_dirty_notification()
    {
        using var f = new Fixture();
        var page = await f.OpenPage();
        try
        {
            page.BeginAutoSaveLoad();
            Text(page, "ServerInput").Text = "invalid loaded host";
            page.CompleteAutoSaveLoad();
            var before = File.ReadAllText(f.Store.FilePath);
            Assert.False(await page.FlushAutoSaveAsync());
            Assert.Equal(before, File.ReadAllText(f.Store.FilePath));
        }
        finally { page.CancelAutoSave(); }
    }

    [AvaloniaFact]
    public async Task Edits_during_a_write_are_drained_and_a_later_invalid_edit_blocks_flush()
    {
        using var f = new Fixture();
        var page = await f.OpenPage();
        var disk = DiskGate();
        Task<bool>? pending = null;
        var held = false;
        try
        {
            await disk.WaitAsync(); held = true;
            Text(page, "NoteInput").Text = "first snapshot";
            pending = page.FlushAutoSaveAsync();
            Assert.False(pending.IsCompleted);
            Text(page, "NoteInput").Text = "edit made during disk wait";
            disk.Release(); held = false;
            Assert.True(await pending);
            Assert.Equal("edit made during disk wait", f.Profile().Note);

            await disk.WaitAsync(); held = true;
            Text(page, "NoteInput").Text = "valid in-flight snapshot";
            pending = page.FlushAutoSaveAsync();
            Text(page, "ServerInput").Text = "bad host";
            disk.Release(); held = false;
            Assert.False(await pending);
            Assert.Equal("valid in-flight snapshot", f.Profile().Note);
            Assert.Null(f.Profile().ServerAddress);
            Text(page, "ServerInput").Text = "fixed.example.org";
            Assert.True(await page.FlushAutoSaveAsync());
            Assert.Equal("fixed.example.org", f.Profile().ServerAddress);
        }
        finally
        {
            page.CancelAutoSave();
            if (held) disk.Release();
            if (pending is not null) await pending;
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Invalidated_page_cannot_write_a_snapshot_queued_behind_disk_gate(bool switchVersion)
    {
        using var f = new Fixture();
        var page = await f.OpenPage();
        var disk = DiskGate();
        Task<bool>? pending = null;
        var held = false;
        try
        {
            var before = File.ReadAllText(f.Store.FilePath);
            await disk.WaitAsync(); held = true;
            Text(page, "NoteInput").Text = "stale queued write";
            pending = page.FlushAutoSaveAsync();
            Assert.False(pending.IsCompleted);
            page.BeginAutoSaveLoad();
            disk.Release(); held = false;
            Assert.False(await pending);
            Assert.Equal(before, File.ReadAllText(f.Store.FilePath));
            if (switchVersion)
            {
                var other = f.Item with { Id = "other" };
                Directory.CreateDirectory(other.VersionDirectory);
                await page.OpenAsync(other);
                page.CompleteAutoSaveLoad();
                Text(page, "NoteInput").Text = "new version only";
                Assert.True(await page.FlushAutoSaveAsync());
                Assert.Equal("new version only", new InstanceSettingsStore(f.Root).Get("other").Note);
                Assert.Equal("original note", f.Profile().Note);
            }
            else
            {
                Text(page, "NoteInput").Text = "after cancellation";
                await Task.Delay(600);
                Assert.Equal(before, File.ReadAllText(f.Store.FilePath));
                Assert.Null(Field("_autoSaveDelay").GetValue(page));
            }
        }
        finally
        {
            page.CancelAutoSave();
            if (held) disk.Release();
            if (pending is not null) await pending;
        }
    }

    [AvaloniaFact]
    public async Task Radio_mode_changes_schedule_and_busy_or_io_failure_can_be_retried_without_losing_draft()
    {
        using var f = new Fixture();
        var page = await f.OpenPage();
        try
        {
            var mode = page.FindControl<Control>("JavaModeInput")!;
            // The parent migration replaces ComboBox with RadioButtons; both expose SelectedIndex.
            if (mode is Avalonia.Controls.Primitives.SelectingItemsControl selectable) selectable.SelectedIndex = 1;
            else Assert.IsAssignableFrom<global::Stellaria.Controls.Controls.RadioButtons>(mode).SelectedIndex = 1;
            Assert.NotNull(Field("_autoSaveDelay").GetValue(page));
            Field("_working").SetValue(page, true);
            Assert.False(await page.FlushAutoSaveAsync());
            Field("_working").SetValue(page, false);
            Assert.True(await page.FlushAutoSaveAsync());
            Assert.Equal("auto", f.Profile().JavaMode);

            var before = File.ReadAllText(f.Store.FilePath);
            Text(page, "NoteInput").Text = "retry retained draft";
            File.WriteAllText(f.Store.FilePath, "{broken JSON");
            Assert.False(await page.FlushAutoSaveAsync());
            Assert.Equal("{broken JSON", File.ReadAllText(f.Store.FilePath));
            File.WriteAllText(f.Store.FilePath, before);
            Assert.True(await page.FlushAutoSaveAsync());
            Assert.Equal("retry retained draft", f.Profile().Note);
        }
        finally { Field("_working").SetValue(page, false); page.CancelAutoSave(); }
    }

    [AvaloniaFact]
    public async Task Old_flush_cancellation_does_not_cancel_the_new_sessions_debounce()
    {
        using var f = new Fixture();
        var page = await f.OpenPage();
        var disk = DiskGate();
        Task<bool>? oldFlush = null;
        var held = false;
        try
        {
            await disk.WaitAsync(); held = true;
            Text(page, "NoteInput").Text = "stale session snapshot";
            oldFlush = page.FlushAutoSaveAsync();
            page.BeginAutoSaveLoad();
            Text(page, "NoteInput").Text = "original note";
            page.CompleteAutoSaveLoad();
            Text(page, "NoteInput").Text = "new session draft";
            disk.Release(); held = false;
            Assert.False(await oldFlush);
            Assert.NotNull(Field("_autoSaveDelay").GetValue(page));
            await Until(() => f.Profile().Note == "new session draft" &&
                ((SemaphoreSlim)Field("_autoSaveGate").GetValue(page)!).CurrentCount == 1);
        }
        finally
        {
            page.CancelAutoSave();
            if (held) disk.Release();
            if (oldFlush is not null) await oldFlush;
        }
    }

    [AvaloniaFact]
    public async Task Memory_slider_and_java_backing_field_edits_save_but_candidate_population_does_not()
    {
        using var f = new Fixture();
        var page = await f.OpenPage();
        try
        {
            var java = page.FindControl<ComboBox>("JavaCandidates")!;
            Field("_updatingJava").SetValue(page, true);
            try
            {
                java.ItemsSource = new[] { "programmatically populated candidate" };
                java.SelectedIndex = 0;
            }
            finally { Field("_updatingJava").SetValue(page, false); }
            Assert.Null(Field("_autoSaveDelay").GetValue(page));

            page.FindControl<global::Stellaria.Controls.Controls.RadioButtons>("MemoryModeInput")!.SelectedIndex = 2;
            var slider = page.FindControl<Slider>("MaximumMemorySlider")!;
            var chosen = slider.Value == slider.Minimum ? Math.Min(slider.Maximum, slider.Value + 1) : slider.Minimum;
            slider.Value = chosen;
            Assert.True((bool)Field("_memoryEdited").GetValue(page)!);
            Assert.NotNull(Field("_autoSaveDelay").GetValue(page));
            Assert.True(await page.FlushAutoSaveAsync());
            Assert.Equal(512, f.Profile().MemoryMinMb);
            Assert.Equal((int)(chosen * 1024), f.Profile().MemoryMaxMb);

            page.FindControl<global::Stellaria.Controls.Controls.RadioButtons>("JavaModeInput")!.SelectedIndex = 2;
            Field("_javaOverride").SetValue(page, Path.Combine(f.Root, "selected-java"));
            page.QueueAutoSave(); // JavaBrowse's hook runs after updating this backing field.
            Assert.True(await page.FlushAutoSaveAsync());
            Assert.Equal(Path.Combine(f.Root, "selected-java"), f.Profile().JavaPath);
        }
        finally { page.CancelAutoSave(); }
    }

    private static TextBox Text(VersionDetailPage page, string name) => page.FindControl<TextBox>(name)!;
    private static TextBlock TextBlock(VersionDetailPage page, string name) => page.FindControl<TextBlock>(name)!;
    private static FieldInfo Field(string name) => typeof(VersionDetailPage).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static SemaphoreSlim DiskGate() => AppServices.Instance.Data.Gate;
    private static async Task Until(Func<bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!predicate()) await Task.Delay(10, timeout.Token);
    }

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(TestAppBuilder.TestRoot, "version-autosave", Guid.NewGuid().ToString("N"));
        public LocalVersionItem Item { get; }
        public InstanceSettingsStore Store { get; }
        public string SettingsBefore { get; private set; } = "";

        public Fixture()
        {
            // Refuse to initialize global services unless the headless bootstrap has redirected
            // LauncherPaths. Every profile and every service configuration stays under temp.
            var prefix = Path.GetFullPath(TestAppBuilder.TestRoot) + Path.DirectorySeparatorChar;
            Assert.StartsWith(prefix, Path.GetFullPath(LauncherPaths.DataDir));
            Item = new("autosave", Root, "vanilla", "release", "1.20.1", null, true, 0, null, true, true, null, null);
            Directory.CreateDirectory(Item.VersionDirectory);
            Store = new InstanceSettingsStore(Root);
            Store.Set(Item.Id, new VersionProfile
            {
                Isolation = "isolated", Note = "original note", Favorite = true, Pinned = true,
                PlaySeconds = 321, IconPath = "retained.png",
            });
            Store.Save();
        }

        public async Task<VersionDetailPage> OpenPage()
        {
            await AppServices.InitializeAsync();
            SettingsBefore = File.ReadAllText(LauncherPaths.SettingsFile);
            var page = new VersionDetailPage();
            page.InitializeAutoSave(); // Idempotent if the parent's constructor already calls it.
            page.BeginAutoSaveLoad();
            await page.OpenAsync(Item);
            page.CompleteAutoSaveLoad();
            return page;
        }

        public VersionProfile Profile() => new InstanceSettingsStore(Root).Get(Item.Id);
        public void Dispose() { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
    }
}
