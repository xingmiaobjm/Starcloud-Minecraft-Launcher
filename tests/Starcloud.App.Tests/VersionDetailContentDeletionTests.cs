using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Starcloud.App.Services;
using Starcloud.App.ViewModels;
using Starcloud.App.Views;
using Starcloud.App.Views.Dialogs;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.App.Tests;

[Collection("Version detail")]
public sealed class VersionDetailContentDeletionTests
{
    [Theory]
    [InlineData(0, false, false)]
    [InlineData(0, true, false)]
    [InlineData(1, false, false)]
    [InlineData(1, true, false)]
    [InlineData(2, false, false)]
    [InlineData(2, true, false)]
    [InlineData(0, false, true)]
    [InlineData(0, true, true)]
    [InlineData(1, false, true)]
    [InlineData(1, true, true)]
    [InlineData(2, false, true)]
    [InlineData(2, true, true)]
    public void Confirmed_delete_removes_only_selected_enabled_or_disabled_file(int category, bool disabled, bool shared)
    {
        using var f = new Fixture(shared);
        var entry = f.Content(category, disabled);
        var counterpart = disabled ? entry.Path[..^9] : entry.Path + ".disabled";
        File.WriteAllText(counterpart, "keep counterpart");
        var otherRoot = shared ? f.Item.VersionDirectory : f.Root;
        var other = f.Content(category, disabled, otherRoot);
        var world = Path.Combine(f.GameRoot, "saves", "World");
        Directory.CreateDirectory(world);
        File.WriteAllText(Path.Combine(world, "level.dat"), "keep world");
        var profile = File.ReadAllText(f.Store.FilePath);

        f.Delete(entry, category);

        Assert.False(File.Exists(entry.Path));
        Assert.Equal("keep counterpart", File.ReadAllText(counterpart));
        Assert.True(File.Exists(other.Path));
        Assert.Equal("keep world", File.ReadAllText(Path.Combine(world, "level.dat")));
        Assert.Equal(profile, File.ReadAllText(f.Store.FilePath));
        Assert.Equal(counterpart, Assert.Single(VersionDetailContent.Read(f.GameRoot, category)).Path);
    }

    [Fact]
    public void Missing_confirmation_cannot_delete_a_real_file()
    {
        using var f = new Fixture();
        var entry = f.Content(1);
        Assert.Throws<InvalidOperationException>(() => VersionDetailContent.Delete(f.Item, f.Settings, f.GameRoot, 1, entry, confirmed: false));
        Assert.True(File.Exists(entry.Path));
    }

    [Fact]
    public void Deletion_rejects_other_roots_categories_nested_files_and_worlds()
    {
        using var f = new Fixture();
        var local = f.Content(0);
        var shared = f.Content(0, root: f.Root);
        var otherVersion = f.Content(0, root: Path.Combine(f.Root, "versions", "other"));
        var sibling = f.Content(0, root: f.GameRoot + "-sibling");
        var nestedPath = Path.Combine(VersionDetailContent.DirectoryFor(f.GameRoot, 0), "nested", "file.jar");
        Directory.CreateDirectory(Path.GetDirectoryName(nestedPath)!);
        File.WriteAllText(nestedPath, "keep nested");
        var nested = Entry(nestedPath);
        foreach (var entry in new[] { shared, otherVersion, sibling, nested })
        {
            Assert.Throws<InvalidOperationException>(() => f.Delete(entry, 0));
            Assert.True(File.Exists(entry.Path));
        }
        Assert.Throws<InvalidOperationException>(() => f.Delete(local, 1));
        Assert.Throws<InvalidOperationException>(() => f.Delete(local, -1));
        Assert.Throws<InvalidOperationException>(() => f.Delete(local, 4));
        Assert.Throws<InvalidOperationException>(() => f.Delete(local with { CanToggle = false }, 0));
        var world = Path.Combine(f.GameRoot, "saves", "World");
        Directory.CreateDirectory(world);
        var save = Assert.Single(VersionDetailContent.Read(f.GameRoot, 3));
        Assert.Throws<InvalidOperationException>(() => f.Delete(save, 3));
        Assert.True(Directory.Exists(world));
        Assert.True(File.Exists(local.Path));
    }

    [Fact]
    public void Datapacks_are_read_per_world_and_mutations_stay_inside_the_world()
    {
        using var f = new Fixture();
        var saves = Path.Combine(f.GameRoot, "saves");
        var datapacks = Path.Combine(saves, "World", "datapacks");
        Directory.CreateDirectory(datapacks);
        File.WriteAllText(Path.Combine(datapacks, "pack.zip"), "enabled pack");
        File.WriteAllText(Path.Combine(datapacks, "off.zip.disabled"), "disabled pack");
        File.WriteAllText(Path.Combine(datapacks, "readme.txt"), "ignored");
        File.WriteAllText(Path.Combine(saves, "loose.zip"), "not a world");
        var other = Path.Combine(saves, "Other", "datapacks");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "other.zip"), "other world");
        File.WriteAllText(Path.Combine(saves, "Other", "level.dat"), "keep world");

        var entries = VersionDetailContent.Read(f.GameRoot, VersionDetailContent.Datapacks);
        Assert.Equal(3, entries.Count);
        Assert.All(entries, entry => Assert.StartsWith("世界 ", entry.Detail));
        var pack = entries.Single(entry => entry.Name == "pack.zip");
        Assert.Contains("世界 World", pack.Detail);
        Assert.False(pack.Disabled);
        Assert.True(pack.CanToggle);
        var off = entries.Single(entry => entry.Name == "off.zip.disabled");
        Assert.True(off.Disabled);
        Assert.Contains("已停用", off.Detail);
        var opened = VersionDetailContent.OpenDirectoryFor(f.GameRoot, VersionDetailContent.Datapacks);
        Assert.Equal("datapacks", Path.GetFileName(opened));
        Assert.StartsWith(saves, opened);

        var disabledPath = VersionDetailContent.Toggle(f.Item, f.Settings, f.GameRoot, VersionDetailContent.Datapacks, pack);
        Assert.Equal(pack.Path + ".disabled", disabledPath);
        Assert.True(File.Exists(disabledPath));
        var enabledPath = VersionDetailContent.Toggle(f.Item, f.Settings, f.GameRoot, VersionDetailContent.Datapacks, off);
        Assert.Equal(off.Path[..^9], enabledPath);
        Assert.True(File.Exists(enabledPath));

        var refreshed = VersionDetailContent.Read(f.GameRoot, VersionDetailContent.Datapacks).Single(entry => entry.Name == "pack.zip.disabled");
        Assert.True(refreshed.Disabled);
        f.Delete(refreshed, VersionDetailContent.Datapacks);
        Assert.False(File.Exists(refreshed.Path));
        Assert.True(File.Exists(Path.Combine(other, "other.zip")));
        Assert.True(File.Exists(Path.Combine(saves, "Other", "level.dat")));

        // Only saves/<world>/datapacks is a valid target: loose zips, saves/datapacks and nested worlds are rejected.
        var loose = Entry(Path.Combine(saves, "loose.zip"));
        Assert.Throws<InvalidOperationException>(() => f.Delete(loose, VersionDetailContent.Datapacks));
        Assert.True(File.Exists(loose.Path));
        var savesDatapacks = Path.Combine(saves, "datapacks");
        Directory.CreateDirectory(savesDatapacks);
        File.WriteAllText(Path.Combine(savesDatapacks, "root.zip"), "root");
        Assert.Throws<InvalidOperationException>(() => f.Delete(Entry(Path.Combine(savesDatapacks, "root.zip")), VersionDetailContent.Datapacks));
        Assert.True(File.Exists(Path.Combine(savesDatapacks, "root.zip")));
        var nested = Path.Combine(saves, "Group", "World", "datapacks");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(nested, "nested.zip"), "nested");
        Assert.Throws<InvalidOperationException>(() => f.Delete(Entry(Path.Combine(nested, "nested.zip")), VersionDetailContent.Datapacks));
        Assert.True(File.Exists(Path.Combine(nested, "nested.zip")));
    }

    [Theory]
    [InlineData("size")]
    [InlineData("timestamp")]
    [InlineData("missing")]
    [InlineData("state")]
    [InlineData("extension")]
    public void Changed_or_invalid_file_is_not_reported_as_deleted(string change)
    {
        using var f = new Fixture();
        var entry = f.Content(1);
        switch (change)
        {
            case "size": File.AppendAllText(entry.Path, "changed"); break;
            case "timestamp": File.SetLastWriteTimeUtc(entry.Path, entry.Modified.AddMinutes(1)); break;
            case "missing": File.Delete(entry.Path); break;
            case "state": entry = entry with { Disabled = true }; break;
            case "extension":
                var invalid = Path.Combine(Path.GetDirectoryName(entry.Path)!, "keep.txt");
                File.WriteAllText(invalid, "keep");
                entry = Entry(invalid);
                break;
        }
        if (change is "state" or "extension") Assert.Throws<InvalidOperationException>(() => f.Delete(entry, 1));
        else Assert.Throws<IOException>(() => f.Delete(entry, 1));
        if (change != "missing") Assert.True(File.Exists(entry.Path));
    }

    [Fact]
    public void Isolation_and_global_default_changes_invalidate_the_displayed_root()
    {
        using var f = new Fixture();
        var entry = f.Content(2, true);
        f.Store.Set(f.Item.Id, new VersionProfile { Isolation = "shared" }); f.Store.Save();
        Assert.Throws<InvalidOperationException>(() => f.Delete(entry, 2));
        f.Store.Set(f.Item.Id, new VersionProfile()); f.Store.Save();
        f.Settings.VersionIsolated = false;
        Assert.Throws<InvalidOperationException>(() => f.Delete(entry, 2));
        Assert.True(File.Exists(entry.Path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Linked_file_or_category_directory_cannot_delete_the_target(bool directoryLink)
    {
        using var f = new Fixture();
        var target = f.Content(1, root: Path.Combine(f.Root, "external"));
        var directory = VersionDetailContent.DirectoryFor(f.GameRoot, 1);
        try
        {
            if (directoryLink) Directory.CreateSymbolicLink(directory, Path.GetDirectoryName(target.Path)!);
            else
            {
                Directory.CreateDirectory(directory);
                File.CreateSymbolicLink(Path.Combine(directory, Path.GetFileName(target.Path)), target.Path);
            }
        }
        catch (Exception error) when (error is UnauthorizedAccessException or PlatformNotSupportedException ||
            (OperatingSystem.IsWindows() && error is IOException))
        {
            Assert.Skip("The test host cannot create symbolic links: " + error.Message);
            return;
        }
        try
        {
            var linked = Assert.Single(VersionDetailContent.Read(f.GameRoot, 1));
            Assert.Throws<IOException>(() => f.Delete(linked, 1));
            Assert.True(File.Exists(target.Path));
        }
        finally
        {
            // Unlink only the test link before recursively cleaning the fixture directory.
            if (directoryLink) Directory.Delete(directory);
            else File.Delete(Path.Combine(directory, Path.GetFileName(target.Path)));
        }
    }

    [AvaloniaTheory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public async Task Real_row_confirmation_defaults_to_cancel_then_deletes_and_refreshes(int category, bool disabled)
    {
        using var f = new Fixture();
        var entry = f.Content(category, disabled);
        await WithPage(f, category, async (page, owner) =>
        {
            var original = DeleteButton(page);
            Click(original);
            var dialog = Assert.Single(owner.OwnedWindows.OfType<ThemedDialog>());
            dialog.UpdateLayout();
            Assert.Equal("删除内容文件", dialog.Title);
            Assert.Contains($"确定要删除 {Path.GetFileName(entry.Path)} 吗？此操作不可恢复。", dialog.GetVisualDescendants().OfType<ContentControl>().Select(c => c.Content).OfType<string>());
            Assert.True(DialogButtonControl(dialog, "ThemedDialogCloseButton").IsDefault);
            Assert.False(DialogButtonControl(dialog, "ThemedDialogPrimaryButton").IsDefault);
            Assert.False(page.FindControl<StackPanel>("Editor")!.IsEnabled);
            Assert.Null(page.FindControl<Button>("SaveButton"));
            Assert.True(File.Exists(entry.Path));
            // Programmatic repeated clicks are guarded even while the editor is disabled.
            Click(original);
            Assert.Single(owner.OwnedWindows.OfType<ThemedDialog>());
            Click(DialogButtonControl(dialog, "ThemedDialogCloseButton"));
            await Until(() => !Working(page) && !ReferenceEquals(original, TryDeleteButton(page)) && TryDeleteButton(page) is not null);
            Assert.True(File.Exists(entry.Path));

            Click(DeleteButton(page));
            dialog = Assert.Single(owner.OwnedWindows.OfType<ThemedDialog>());
            Click(DialogButtonControl(dialog, "ThemedDialogPrimaryButton"));
            await Until(() => !Working(page) && page.FindControl<TextBlock>("ContentHint")!.Text == "此分类暂无内容。");
            Assert.False(File.Exists(entry.Path));
            Assert.Empty(page.FindControl<StackPanel>("ContentRows")!.Children);
            Assert.Equal($"{Path.GetFileName(entry.Path)} 已删除。", page.FindControl<TextBlock>("StatusText")!.Text);
            Assert.True(page.FindControl<StackPanel>("Editor")!.IsEnabled);
        });
    }

    [AvaloniaTheory]
    [InlineData("dismiss")]
    [InlineData("detach")]
    [InlineData("category")]
    [InlineData("version")]
    [InlineData("busy")]
    [InlineData("changed")]
    [InlineData("isolation")]
    public async Task Confirmation_rechecks_context_and_preserves_files(string change)
    {
        using var f = new Fixture();
        var entry = f.Content(1);
        await WithPage(f, 1, async (page, owner) =>
        {
            var pending = InvokeDelete(page, entry, f.GameRoot, 1);
            var dialog = Assert.Single(owner.OwnedWindows.OfType<ThemedDialog>());
            try
            {
                switch (change)
                {
                    case "detach": owner.Content = null; break;
                    case "category": page.FindControl<ListBox>("ContentCategories")!.SelectedIndex = 2; break;
                    case "version":
                        var other = f.Item with { Id = "other" };
                        Directory.CreateDirectory(other.VersionDirectory);
                        await page.OpenAsync(other);
                        break;
                    case "busy": SetStateWorking(true); break;
                    case "changed": File.AppendAllText(entry.Path, "changed while confirming"); break;
                    case "isolation": f.Store.Set(f.Item.Id, new VersionProfile { Isolation = "shared" }); f.Store.Save(); break;
                }
                if (change == "dismiss") dialog.Close();
                else Click(DialogButtonControl(dialog, "ThemedDialogPrimaryButton"));
                await pending;
                Assert.True(File.Exists(entry.Path));
                Assert.False(Working(page));
                if (change is "busy" or "changed" or "isolation")
                    Assert.StartsWith("删除失败：", page.FindControl<TextBlock>("StatusText")!.Text);
                if (change == "changed") Assert.Single(page.FindControl<StackPanel>("ContentRows")!.Children);
            }
            finally { if (change == "busy") SetStateWorking(false); }
        });
    }

    [AvaloniaFact]
    public async Task Busy_saving_and_stale_row_handlers_cannot_start_deletion()
    {
        using var f = new Fixture();
        var entry = f.Content(1);
        await WithPage(f, 1, async (page, owner) =>
        {
            var oldButton = DeleteButton(page);
            await Refresh(page);
            Click(oldButton);
            Assert.Empty(owner.OwnedWindows);
            SetStateWorking(true);
            try { Click(DeleteButton(page)); Assert.Empty(owner.OwnedWindows); }
            finally { SetStateWorking(false); }
            foreach (var field in new[] { "_saving", "_working", "_loading" })
            {
                Field(field).SetValue(page, true);
                try { Click(DeleteButton(page)); Assert.Empty(owner.OwnedWindows); }
                finally { Field(field).SetValue(page, false); }
            }
            Assert.True(File.Exists(entry.Path));
        });
    }

    private static async Task WithPage(Fixture fixture, int category, Func<VersionDetailPage, Window, Task> action)
    {
        // The existing headless TestAppBuilder redirects all launcher data into a unique temp root.
        await AppServices.InitializeAsync();
        var page = new VersionDetailPage();
        var owner = new Window { Content = page };
        try
        {
            owner.Show();
            await page.OpenAsync(fixture.Item);
            page.FindControl<ListBox>("NavList")!.SelectedIndex = 1;
            page.FindControl<ListBox>("ContentCategories")!.SelectedIndex = category;
            await Refresh(page);
            owner.UpdateLayout();
            await action(page, owner);
        }
        finally
        {
            foreach (var dialog in owner.OwnedWindows.ToArray()) dialog.Close();
            owner.Close();
        }
    }

    private static FieldInfo Field(string name) => typeof(VersionDetailPage).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static bool Working(VersionDetailPage page) => (bool)Field("_working").GetValue(page)!;
    private static Task Refresh(VersionDetailPage page) => (Task)typeof(VersionDetailPage).GetMethod("RefreshContentAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(page, null)!;
    private static Task InvokeDelete(VersionDetailPage page, VersionDetailContentEntry entry, string root, int category) =>
        (Task)typeof(VersionDetailPage).GetMethod("DeleteContentAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(page, [entry, root, category, Field("_generation").GetValue(page), Field("_contentGeneration").GetValue(page)])!;
    private static void SetStateWorking(bool value) => typeof(LauncherViewModel).GetProperty(nameof(LauncherViewModel.IsWorking))!.SetValue(LauncherUi.State, value);
    private static Button? TryDeleteButton(VersionDetailPage page) => page.FindControl<StackPanel>("ContentRows")!.GetVisualDescendants().OfType<Button>().SingleOrDefault(b => Equals(b.Content, "删除"));
    private static Button DeleteButton(VersionDetailPage page) => Assert.IsType<Button>(TryDeleteButton(page));
    private static Button DialogButtonControl(ThemedDialog dialog, string name) => dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }
    private static VersionDetailContentEntry Entry(string path)
    {
        var file = new FileInfo(path);
        return new(path, file.Name, file.Name, path.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase), true, file.Length, file.LastWriteTimeUtc);
    }

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "stellaria-content-deletion", Guid.NewGuid().ToString("N"));
        public LauncherSettings Settings { get; } = new();
        public LocalVersionItem Item { get; }
        public InstanceSettingsStore Store { get; }
        public string GameRoot { get; }
        public Fixture(bool shared = false)
        {
            Item = new("deletion", Root, "vanilla", "release", "1.20.1", null, !shared, 0, null, false, false, null, null);
            Directory.CreateDirectory(Item.VersionDirectory);
            Store = new InstanceSettingsStore(Root);
            Store.Set(Item.Id, new VersionProfile { Isolation = shared ? "shared" : "isolated" }); Store.Save();
            GameRoot = shared ? Root : Item.VersionDirectory;
        }
        public VersionDetailContentEntry Content(int category, bool disabled = false, string? root = null)
        {
            var directory = VersionDetailContent.DirectoryFor(root ?? GameRoot, category);
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, (category == 0 ? "content.jar" : "content.zip") + (disabled ? ".disabled" : ""));
            File.WriteAllText(path, "temporary fixture content");
            return Assert.Single(VersionDetailContent.Read(root ?? GameRoot, category));
        }
        public void Delete(VersionDetailContentEntry entry, int category) => VersionDetailContent.Delete(Item, Settings, GameRoot, category, entry, confirmed: true);
        public void Dispose() { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
    }
}
