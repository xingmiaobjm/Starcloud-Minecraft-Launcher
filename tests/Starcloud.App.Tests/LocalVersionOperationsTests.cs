using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Starcloud.App.Services;
using Starcloud.App.ViewModels;
using Starcloud.App.Views.Controls;
using Starcloud.App.Views.Dialogs;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.App.Tests;

[Collection("Version detail")]
public sealed class LocalVersionOperationsTests
{
    [Fact]
    public void Rename_uses_Core_and_moves_only_the_confirmed_version_and_profile_key()
    {
        using var f = new Fixture();
        var other = f.OtherVersion("unrelated");
        var otherJson = File.ReadAllText(other);
        var profile = JsonSerializer.Serialize(f.Store.Get(f.Item.Id));
        var shared = f.Content(f.Root, "mods/shared.jar", "shared");

        f.Apply("renamed", copy: false);

        Assert.False(Directory.Exists(f.Item.VersionDirectory));
        Assert.Equal("renamed", JsonId(f.Json("renamed")));
        Assert.Equal("client", File.ReadAllText(Path.Combine(f.Version("renamed"), "renamed.jar")));
        Assert.Equal("1.20.1", InstanceVersion.BaseGameVersion(f.Root, "renamed"));
        Assert.Equal("world", File.ReadAllText(Path.Combine(f.Version("renamed"), "saves", "World", "level.dat")));
        Assert.Equal(otherJson, File.ReadAllText(other));
        Assert.Equal("shared", File.ReadAllText(shared));
        var store = new InstanceSettingsStore(f.Root);
        Assert.False(store.Has(f.Item.Id));
        Assert.Equal(profile, JsonSerializer.Serialize(store.Get("renamed")));
        Assert.Equal("other note", store.Get("unrelated").Note);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Copy_follows_original_content_scope_and_deep_copies_profile(bool shared, bool content)
    {
        using var f = new Fixture(shared);
        var sourceJson = File.ReadAllText(f.Json(f.Item.Id));
        var originalProfile = JsonSerializer.Serialize(f.Store.Get(f.Item.Id));
        var rootContent = f.Content(f.Root, "mods/shared.jar", "shared");
        f.Content(f.Item.VersionDirectory, "logs/latest.log", "not copied");

        f.Apply("duplicate", copy: true, content);

        Assert.Equal(sourceJson, File.ReadAllText(f.Json(f.Item.Id)));
        Assert.Equal("duplicate", JsonId(f.Json("duplicate")));
        Assert.Equal("client", File.ReadAllText(Path.Combine(f.Version("duplicate"), "duplicate.jar")));
        Assert.Equal("1.20.1", InstanceVersion.BaseGameVersion(f.Root, "duplicate"));
        Assert.Equal(content, Directory.Exists(Path.Combine(f.Version("duplicate"), "saves")));
        Assert.False(Directory.Exists(Path.Combine(f.Version("duplicate"), "logs")));
        Assert.Equal("shared", File.ReadAllText(rootContent));
        var store = new InstanceSettingsStore(f.Root);
        Assert.Equal(originalProfile, JsonSerializer.Serialize(store.Get(f.Item.Id)));
        var profile = store.Get("duplicate");
        Assert.Equal(shared ? "shared" : "isolated", profile.Isolation);
        Assert.Equal("category", profile.Category);
        Assert.Equal("note", profile.Note);
        Assert.True(profile.Pinned);
        Assert.True(profile.Favorite);
        Assert.Null(profile.LastPlayedAt);
        Assert.Null(profile.IconPath);
        // InstanceActions clears last-play/icon, but retains cumulative play_seconds.
        Assert.Equal(900, profile.PlaySeconds);
        profile.EnvVars["fixture"] = "copy only";
        profile.ExtraJvmArgs.Add("copy only");
        Assert.Equal("source", store.Get(f.Item.Id).EnvVars["fixture"]);
        Assert.Single(store.Get(f.Item.Id).ExtraJvmArgs);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Missing_confirmation_never_changes_any_fixture_file(bool copy)
    {
        using var f = new Fixture();
        var source = f.Capture();
        var before = f.Files();
        Assert.Throws<InvalidOperationException>(() => LocalVersionOperations.Apply(source, f.Settings, "new", copy, false, confirmed: false));
        Assert.Equal(before, f.Files());
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("../outside")]
    [InlineData("..\\outside")]
    [InlineData("C:\\outside")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("trailing.")]
    [InlineData("leading ")]
    [InlineData(" leading")]
    [InlineData("bad\nname")]
    [InlineData("NUL")]
    [InlineData("con.json")]
    [InlineData("COM1")]
    [InlineData("LPT¹.txt")]
    public void Invalid_names_are_rejected_before_Core_creates_or_moves_files(string name)
    {
        using var f = new Fixture();
        var before = f.Files();
        Assert.Throws<ArgumentException>(() => f.Apply(name, copy: true));
        Assert.Equal(before, f.Files());
        Assert.Throws<ArgumentException>(() => LocalVersionOperations.Capture(f.Item with { Id = name }, f.Settings));
    }

    [Theory]
    [InlineData("same")]
    [InlineData("case")]
    [InlineData("directory")]
    [InlineData("file")]
    [InlineData("profile")]
    [InlineData("internal-json")]
    [InlineData("internal-jar")]
    public void Name_and_profile_conflicts_never_overwrite_existing_data(string conflict)
    {
        using var f = new Fixture();
        var name = "destination";
        switch (conflict)
        {
            case "same": name = f.Item.Id; break;
            case "case": Directory.CreateDirectory(f.Version("DESTINATION")); break;
            case "directory": f.OtherVersion(name); break;
            case "file": File.WriteAllText(f.Version(name), "keep file"); break;
            case "profile": f.Store.Set(name, new VersionProfile { Note = "keep orphan" }); f.Store.Save(); break;
            case "internal-json": f.Content(f.Item.VersionDirectory, name + ".json", "keep internal"); break;
            case "internal-jar": f.Content(f.Item.VersionDirectory, name + ".jar", "keep internal"); break;
        }
        var before = f.Files();
        Assert.ThrowsAny<Exception>(() => f.Apply(name, copy: false));
        Assert.Equal(before, f.Files());
    }

    [Theory]
    [InlineData("json")]
    [InlineData("profile")]
    [InlineData("isolation")]
    [InlineData("root")]
    [InlineData("missing")]
    public void Changes_after_confirmation_invalidate_the_snapshot(string change)
    {
        using var f = new Fixture();
        var source = f.Capture();
        switch (change)
        {
            case "json": File.AppendAllText(f.Json(f.Item.Id), " "); break;
            case "profile": f.Store.Get(f.Item.Id).Note = "changed"; f.Store.Save(); break;
            case "isolation": f.Store.Get(f.Item.Id).Isolation = "shared"; f.Store.Save(); break;
            case "root": f.Settings.DotMinecraft = Path.Combine(f.Root, "other-root"); break;
            case "missing": File.Delete(f.Json(f.Item.Id)); break;
        }
        var before = f.Files();
        Assert.ThrowsAny<Exception>(() => LocalVersionOperations.Apply(source, f.Settings, "destination", true, false, true));
        Assert.Equal(before, f.Files());
        Assert.False(Directory.Exists(f.Version("destination")));
    }

    [Theory]
    [InlineData("inheritsFrom")]
    [InlineData("jar")]
    public void Rename_refuses_to_break_another_versions_reference(string key)
    {
        using var f = new Fixture();
        var dependent = f.OtherVersion("dependent", key);
        var before = f.Files();
        var error = Assert.Throws<InvalidOperationException>(() => f.Apply("renamed", copy: false));
        Assert.Contains("dependent", error.Message);
        Assert.Equal(before, f.Files());
        Assert.True(File.Exists(dependent));
        // Copy can retain the original target of the dependency.
        f.Apply("duplicate", copy: true);
        using var definition = JsonDocument.Parse(File.ReadAllText(dependent));
        Assert.Equal(f.Item.Id, definition.RootElement.GetProperty(key).GetString());
    }

    [Theory]
    [InlineData("broken-json")]
    [InlineData("id-mismatch")]
    [InlineData("duplicate-id")]
    [InlineData("broken-profiles")]
    [InlineData("future-profiles")]
    [InlineData("wrong-profile-type")]
    [InlineData("unknown-profile-data")]
    [InlineData("profile-temp")]
    [InlineData("broken-session")]
    public void Corrupt_or_unrecognised_data_is_preserved_without_partial_destination(string kind)
    {
        using var f = new Fixture();
        switch (kind)
        {
            case "broken-json": File.WriteAllText(f.Json(f.Item.Id), "{"); break;
            case "id-mismatch": File.WriteAllText(f.Json(f.Item.Id), "{\"id\":\"other\"}"); break;
            case "duplicate-id": File.WriteAllText(f.Json(f.Item.Id), "{\"id\":\"other\",\"id\":\"1.20.1\"}"); break;
            case "broken-profiles": File.WriteAllText(f.Store.FilePath, "{"); break;
            case "future-profiles": File.WriteAllText(f.Store.FilePath, "{\"version\":2,\"profiles\":{}}"); break;
            case "wrong-profile-type": File.WriteAllText(f.Store.FilePath, "{\"profiles\":{\"other\":{\"play_seconds\":\"broken\"}}}"); break;
            case "unknown-profile-data": File.WriteAllText(f.Store.FilePath, "{\"profiles\":{\"other\":{\"future\":true}}}"); break;
            case "profile-temp": File.WriteAllText(f.Store.FilePath + ".tmp", "keep temporary"); break;
            case "broken-session": File.WriteAllText(Path.Combine(f.Root, "starcloud", "game-session-123.json"), "{"); break;
        }
        var before = f.Files();
        Assert.ThrowsAny<Exception>(() => f.Apply("destination", copy: true));
        Assert.Equal(before, f.Files());
        Assert.False(Directory.Exists(f.Version("destination")));
    }

    [Fact]
    public void Shared_instance_cannot_copy_root_content_even_when_caller_requests_it()
    {
        using var f = new Fixture(shared: true);
        var before = f.Files();
        Assert.Throws<InvalidOperationException>(() => f.Apply("destination", copy: true, content: true));
        Assert.Equal(before, f.Files());
    }

    [Fact]
    public void A_destination_created_after_confirmation_is_preserved()
    {
        using var f = new Fixture();
        var source = f.Capture();
        f.Content(f.Version("destination"), "keep.txt", "created after confirmation");
        var before = f.Files();
        Assert.Throws<IOException>(() => LocalVersionOperations.Apply(source, f.Settings, "destination", true, false, true));
        Assert.Equal(before, f.Files());
    }

    [Fact]
    public void A_Core_copy_IO_failure_is_explicit_and_never_deletes_partial_or_source_files()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows file sharing fixture."); return; }
        using var f = new Fixture();
        var profile = File.ReadAllText(f.Store.FilePath);
        using var locked = new FileStream(Path.Combine(f.Item.VersionDirectory, "saves", "World", "level.dat"),
            FileMode.Open, FileAccess.Read, FileShare.None);
        var error = Assert.Throws<IOException>(() => f.Apply("destination", copy: true, content: true));
        Assert.Contains("部分文件可能已改变", error.Message);
        Assert.Contains(f.Item.VersionDirectory, error.Message);
        Assert.Contains(f.Version("destination"), error.Message);
        Assert.True(File.Exists(f.Json("destination")));
        Assert.True(File.Exists(f.Json(f.Item.Id)));
        Assert.Equal(profile, File.ReadAllText(f.Store.FilePath));
    }

    [Theory]
    [InlineData("versions")]
    [InlineData("starcloud")]
    public void Linked_ancestor_directories_are_rejected_before_Core_can_follow_them(string name)
    {
        using var f = new Fixture();
        var link = Path.Combine(f.Root, name);
        var target = Path.Combine(f.Root, "external-" + name);
        Directory.Move(link, target);
        try { Directory.CreateSymbolicLink(link, target); }
        catch (Exception error) when (error is UnauthorizedAccessException or PlatformNotSupportedException ||
            (OperatingSystem.IsWindows() && error is IOException))
        {
            Assert.Skip("The fixture host cannot create symbolic links: " + error.Message);
            return;
        }
        try
        {
            Assert.Throws<IOException>(() => f.Apply("destination", copy: true));
            Assert.False(Directory.Exists(f.Version("destination")));
            Assert.True(Directory.Exists(target));
        }
        finally { Directory.Delete(link); }
    }

    [Theory]
    [InlineData("source")]
    [InlineData("json")]
    [InlineData("nested")]
    [InlineData("profiles")]
    [InlineData("destination")]
    public void Links_are_rejected_without_reading_or_modifying_their_target(string kind)
    {
        using var f = new Fixture();
        var external = Path.Combine(f.Root, "external");
        Directory.CreateDirectory(external);
        var keep = f.Content(external, "keep.json", "{\"id\":\"1.20.1\"}");
        var link = kind switch
        {
            "source" => f.Item.VersionDirectory,
            "json" => f.Json(f.Item.Id),
            "nested" => Path.Combine(f.Item.VersionDirectory, "mods", "link"),
            "profiles" => f.Store.FilePath,
            _ => f.Version("destination"),
        };
        var directory = kind is "source" or "nested" or "destination";
        if (kind == "source") Directory.Delete(link, recursive: true);
        if (kind is "json" or "profiles") File.Delete(link);
        try
        {
            if (directory) Directory.CreateSymbolicLink(link, kind == "destination" ? Path.Combine(external, "missing") : external);
            else File.CreateSymbolicLink(link, keep);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or PlatformNotSupportedException ||
            (OperatingSystem.IsWindows() && error is IOException))
        {
            Assert.Skip("The fixture host cannot create symbolic links: " + error.Message);
            return;
        }
        try
        {
            Assert.ThrowsAny<Exception>(() => f.Apply("destination", copy: true));
            Assert.Equal("{\"id\":\"1.20.1\"}", File.ReadAllText(keep));
            Assert.False(Directory.Exists(Path.Combine(external, "mods")));
        }
        finally
        {
            // Unlink before recursively removing the fixture. Never follow the target.
            if (directory) Directory.Delete(link);
            else File.Delete(link);
        }
    }

    [Fact]
    public void Renaming_a_hard_linked_definition_does_not_patch_its_other_name()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows hard-link fixture."); return; }
        using var f = new Fixture();
        var external = Path.Combine(f.Root, "external-definition.json");
        Assert.True(CreateHardLink(external, f.Json(f.Item.Id), IntPtr.Zero));
        f.Apply("renamed", copy: false);
        Assert.Equal(f.Item.Id, JsonId(external));
        Assert.Equal("renamed", JsonId(f.Json("renamed")));
    }

    [Fact]
    public void A_live_fixture_process_registered_after_confirmation_blocks_both_operations()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows process-name fixture."); return; }
        using var f = new Fixture();
        var source = f.Capture();
        // Core probes java* process names. A private cmd copy waits on redirected stdin;
        // this exercises the real registry/probe without starting or touching any user game.
        var executable = Path.Combine(f.Root, "java-fixture.exe");
        File.Copy(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"), executable);
        using var process = Process.Start(new ProcessStartInfo(executable)
        {
            Arguments = "/d /q /c \"set /p fixture_wait=\"", UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true,
        })!;
        try
        {
            Assert.False(process.WaitForExit(100));
            GameSessionGuard.Publish(f.Root, process.Id, f.Item.Id, DateTime.Now, null);
            Assert.True(GameSessionGuard.IsAnyGameAlive(f.Root));
            foreach (var copy in new[] { false, true })
                Assert.Throws<InvalidOperationException>(() => LocalVersionOperations.Apply(source, f.Settings, "destination", copy, false, true));
            Assert.False(Directory.Exists(f.Version("destination")));
            Assert.Equal(f.Item.Id, JsonId(f.Json(f.Item.Id)));
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            Assert.True(process.WaitForExit(5000));
        }
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Shared_UI_returns_new_id_only_after_explicit_confirmation(bool copy, bool confirm)
    {
        using var f = new Fixture();
        await WithRow(f, async (row, owner) =>
        {
            var operation = Invoke(row, f.Item, copy);
            await Until(() => owner.OwnedWindows.OfType<ThemedDialog>().Any());
            var dialog = Assert.Single(owner.OwnedWindows.OfType<ThemedDialog>());
            Assert.Equal(DialogButton.Close, dialog.DefaultButton);
            var name = dialog.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "VersionOperationName");
            var checkbox = dialog.GetVisualDescendants().OfType<CheckBox>().Single();
            Assert.False(checkbox.IsChecked ?? false);
            name.Text = "destination";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(dialog.IsPrimaryButtonEnabled);
            var button = dialog.GetVisualDescendants().OfType<Button>().Single(b =>
                b.Name == (confirm ? "ThemedDialogPrimaryButton" : "ThemedDialogCloseButton"));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var result = await operation.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(confirm ? "destination" : null, result);
            Assert.Equal(confirm, Directory.Exists(f.Version("destination")));
            Assert.Equal(copy || !confirm, Directory.Exists(f.Item.VersionDirectory));
            if (!confirm) Assert.Equal(f.Item.Id, JsonId(f.Json(f.Item.Id)));
        });
    }

    [AvaloniaFact]
    public async Task A_recycled_row_or_stale_detail_owner_cannot_confirm_for_the_previous_version()
    {
        using var f = new Fixture();
        await WithRow(f, async (row, owner) =>
        {
            var current = true;
            var operation = Invoke(row, f.Item, copy: false, () => current);
            await Until(() => owner.OwnedWindows.OfType<ThemedDialog>().Any());
            var dialog = Assert.Single(owner.OwnedWindows.OfType<ThemedDialog>());
            dialog.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "VersionOperationName").Text = "destination";
            current = false;
            row.DataContext = f.Item with { Id = "unrelated" };
            dialog.CloseWithResult(DialogResult.Primary);
            Assert.Null(await operation.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.False(Directory.Exists(f.Version("destination")));
            Assert.Equal(f.Item.Id, JsonId(f.Json(f.Item.Id)));
        });
    }

    [AvaloniaFact]
    public async Task Real_row_menu_has_original_icons_and_opens_the_shared_copy_confirmation()
    {
        using var f = new Fixture();
        await WithRow(f, async (row, owner) =>
        {
            var rename = row.ContextMenu!.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "重命名"));
            var copy = row.ContextMenu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "复制版本"));
            Assert.Equal("\uEA97", Assert.IsType<TextBlock>(rename.Icon).Text);
            Assert.Equal("\uEA9F", Assert.IsType<TextBlock>(copy.Icon).Text);
            var before = f.Files();
            copy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Until(() => owner.OwnedWindows.OfType<ThemedDialog>().Any());
            Assert.Single(owner.OwnedWindows.OfType<ThemedDialog>()).CloseWithResult(DialogResult.None);
            await Until(() => !(bool)typeof(LocalVersionRow).GetField("_versionOperationPending", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!);
            Assert.Equal(before, f.Files());
        });
    }

    private static Task<string?> Invoke(Control owner, LocalVersionItem item, bool copy, Func<bool>? isCurrent = null) =>
        (Task<string?>)typeof(LocalVersionRow).GetMethod(copy ? "CopyVersionAsync" : "RenameVersionAsync", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [owner, item, isCurrent])!;

    private static async Task WithRow(Fixture f, Func<LocalVersionRow, Window, Task> action)
    {
        // Refuse to initialise the global graph unless the headless builder redirected ALL data.
        var allowed = Path.GetFullPath(TestAppBuilder.TestRoot) + Path.DirectorySeparatorChar;
        Assert.StartsWith(allowed, Path.GetFullPath(LauncherPaths.SettingsFile), StringComparison.OrdinalIgnoreCase);
        await AppServices.InitializeAsync();
        var services = AppServices.Instance;
        var originalSettings = services.Settings;
        var originalFile = File.ReadAllBytes(LauncherPaths.SettingsFile);
        var row = new LocalVersionRow { DataContext = f.Item };
        var owner = new Window { Content = row };
        try
        {
            typeof(AppServices).GetProperty(nameof(AppServices.Settings))!.SetValue(services, f.Settings);
            await LauncherUi.State.RefreshAsync();
            owner.Show();
            owner.UpdateLayout();
            await action(row, owner);
        }
        finally
        {
            foreach (var dialog in owner.OwnedWindows.ToArray()) dialog.Close();
            owner.Close();
            typeof(AppServices).GetProperty(nameof(AppServices.Settings))!.SetValue(services, originalSettings);
            File.WriteAllBytes(LauncherPaths.SettingsFile, originalFile);
            await LauncherUi.State.RefreshAsync();
        }
    }

    private static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }

    private static string? JsonId(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.GetProperty("id").GetString();
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string link, string existing, IntPtr securityAttributes);

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "stellaria-version-operations", Guid.NewGuid().ToString("N"));
        public LocalVersionItem Item { get; }
        public LauncherSettings Settings { get; }
        public InstanceSettingsStore Store { get; }
        public Fixture(bool shared = false)
        {
            Settings = new LauncherSettings { DotMinecraft = Root, VersionIsolated = true, LastVersion = "1.20.1" };
            Item = new("1.20.1", Root, "vanilla", "release", "1.20.1", "category", !shared, 6, null, true, true, null, null);
            Directory.CreateDirectory(Item.VersionDirectory);
            File.WriteAllText(Json(Item.Id), "{\"id\":\"1.20.1\",\"type\":\"release\",\"mainClass\":\"net.minecraft.client.main.Main\"}");
            Content(Item.VersionDirectory, Item.Id + ".jar", "client");
            Content(Item.VersionDirectory, "saves/World/level.dat", "world");
            Content(Item.VersionDirectory, "mods/example.jar", "mod");
            Store = new InstanceSettingsStore(Root);
            Store.Set(Item.Id, new VersionProfile
            {
                Isolation = shared ? "shared" : "isolated", Category = "category", Note = "note",
                LastPlayedAt = new DateTime(2026, 11, 10), IconPath = "fixture.png", PlaySeconds = 900,
                Pinned = true, Favorite = true, ExtraJvmArgs = ["-Dfixture=source"], EnvVars = new() { ["fixture"] = "source" },
            });
            Store.Save();
        }
        public string Version(string id) => Path.Combine(Root, "versions", id);
        public string Json(string id) => Path.Combine(Version(id), id + ".json");
        public LocalVersionOperationSource Capture() => LocalVersionOperations.Capture(Item, Settings);
        public void Apply(string id, bool copy, bool content = false) => LocalVersionOperations.Apply(Capture(), Settings, id, copy, content, confirmed: true);
        public string OtherVersion(string id, string? reference = null)
        {
            Directory.CreateDirectory(Version(id));
            var data = new Dictionary<string, string> { ["id"] = id };
            if (reference is not null) data[reference] = Item.Id;
            File.WriteAllText(Json(id), JsonSerializer.Serialize(data));
            Store.Set(id, new VersionProfile { Note = "other note" }); Store.Save();
            return Json(id);
        }
        public string Content(string root, string relative, string text)
        {
            var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }
        public string[] Files() => Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal).Select(p => Path.GetRelativePath(Root, p) + ":" + Convert.ToBase64String(File.ReadAllBytes(p))).ToArray();
        public void Dispose()
        {
            var allowed = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "stellaria-version-operations")) + Path.DirectorySeparatorChar;
            if (!Path.GetFullPath(Root).StartsWith(allowed, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Fixture cleanup escaped its temporary root.");
            if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
        }
    }
}
