using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Starcloud.App.ViewModels;
using Starcloud.App.Views;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class SavesLibraryParityTests
{
    [AvaloniaFact]
    public void Production_page_loads_real_toolbar_and_world_list()
    {
        var page = new SavesPage();
        var model = Assert.IsType<SavesLibraryViewModel>(page.DataContext);
        Assert.NotNull(page.FindControl<ListBox>("SaveList"));
        Assert.Equal("启动游戏", page.FindControl<Button>("LaunchGameBtn")!.Content);
        Assert.False(page.FindControl<Button>("SyncBtn")!.IsEnabled);
        Assert.False(model.CanAct);
        Assert.Empty(model.FilteredSaves);
    }

    [Fact]
    public void Scan_reads_real_NBT_and_merges_shared_and_isolated_worlds_without_duplicates()
    {
        using var f = new Fixture();
        var shared = f.World(f.Root, "Shared", "共享世界", 1000);
        f.Version("Isolated", true); f.Version("SharedVersion", false);
        f.World(Path.Combine(f.Root, "versions", "Isolated"), "Private", "私有世界", 2000);
        var snapshot = f.Operations.Scan(f.Settings);
        Assert.Equal(2, snapshot.Saves.Count);
        Assert.Equal("私有世界", snapshot.Saves[0].LevelName);
        Assert.True(snapshot.Saves[0].Isolated);
        Assert.Equal("Isolated", snapshot.Saves[0].VersionId);
        Assert.Equal("共享世界", snapshot.Saves[1].LevelName);
        Assert.Equal("", snapshot.Saves[1].VersionId);
        Assert.True(snapshot.Saves[1].SizeBytes > 0);
        Assert.Equal(shared, SavesLibraryOperations.WorldDirectory(f.Settings, snapshot.Saves[1]));
    }

    [Fact]
    public void Search_and_version_filters_intersect_and_do_not_confuse_version_names_with_labels()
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

    [Fact]
    public void Real_backup_and_share_export_import_round_trip_preserve_existing_worlds()
    {
        using var f = new Fixture();
        var world = f.World(f.Root, "World", "World", 1000);
        File.WriteAllText(Path.Combine(world, "player.txt"), "actual progress");
        var save = Assert.Single(f.Operations.Scan(f.Settings).Saves);
        var backup = f.Operations.Backup(f.Settings, save);
        using (var zip = ZipFile.OpenRead(backup)) Assert.NotNull(zip.GetEntry("level.dat"));
        var exported = f.Operations.Export(f.Settings, save, Path.Combine(f.Root, "World.zip"));
        var imported = f.Operations.Import(f.Settings, exported);
        Assert.Equal("World-2", Path.GetFileName(imported));
        Assert.Equal("actual progress", File.ReadAllText(Path.Combine(imported, "player.txt")));
        Assert.Equal("actual progress", File.ReadAllText(Path.Combine(world, "player.txt")));
        Assert.Empty(Directory.GetDirectories(f.Root, ".starcloud-save-import-*"));
    }

    [Fact]
    public void Export_requires_explicit_overwrite_and_never_writes_inside_the_world()
    {
        using var f = new Fixture();
        var world = f.World(f.Root, "World", "World", 0);
        var save = Assert.Single(f.Operations.Scan(f.Settings).Saves);
        var existing = Path.Combine(f.Root, "existing.zip");
        File.WriteAllText(existing, "keep");
        Assert.Throws<IOException>(() => f.Operations.Export(f.Settings, save, existing));
        Assert.Equal("keep", File.ReadAllText(existing));
        Assert.Throws<InvalidOperationException>(() => f.Operations.Export(f.Settings, save, Path.Combine(world, "recursive.zip")));
        f.Operations.Export(f.Settings, save, existing, overwrite: true);
        using var zip = ZipFile.OpenRead(existing);
        Assert.NotNull(zip.GetEntry("level.dat"));
    }

    [Fact]
    public void Unsafe_and_invalid_archives_do_not_publish_partial_worlds()
    {
        using var f = new Fixture();
        var zipFile = Path.Combine(f.Root, "unsafe.zip");
        using (var zip = ZipFile.Open(zipFile, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("level.dat").Open())) writer.Write("data");
            using (var writer = new StreamWriter(zip.CreateEntry("../escape.txt").Open())) writer.Write("escape");
        }
        Assert.Throws<InvalidDataException>(() => f.Operations.Import(f.Settings, zipFile));
        Assert.False(Directory.Exists(Path.Combine(f.Root, "saves")));
        Assert.False(File.Exists(Path.Combine(f.Root, "escape.txt")));
        Assert.Empty(Directory.GetDirectories(f.Root, ".starcloud-save-import-*"));
    }

    [Fact]
    public void Stale_selection_and_path_traversal_cannot_delete_another_directory()
    {
        using var f = new Fixture();
        var world = f.World(f.Root, "World", "World", 0);
        var save = Assert.Single(f.Operations.Scan(f.Settings).Saves);
        Assert.Throws<InvalidOperationException>(() => f.Operations.DeleteConfirmed(f.Settings, save with { FolderName = "../World" }));
        var differentSettings = new LauncherSettings { DotMinecraft = Path.Combine(f.Root, "elsewhere") };
        Assert.Throws<InvalidOperationException>(() => f.Operations.DeleteConfirmed(differentSettings, save));
        Assert.True(Directory.Exists(world));
        f.Operations.DeleteConfirmed(f.Settings, save);
        Assert.False(Directory.Exists(world));
    }

    [Fact]
    public void Locked_world_cannot_be_deleted_or_backed_up()
    {
        using var f = new Fixture();
        var world = f.World(f.Root, "World", "World", 0);
        var save = Assert.Single(f.Operations.Scan(f.Settings).Saves);
        using var locked = new FileStream(Path.Combine(world, "session.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        Assert.Throws<IOException>(() => f.Operations.DeleteConfirmed(f.Settings, save));
        Assert.Throws<IOException>(() => f.Operations.Backup(f.Settings, save));
        Assert.True(File.Exists(Path.Combine(world, "level.dat")));
    }

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "stellaria-saves-parity-" + Guid.NewGuid().ToString("N"));
        public LauncherSettings Settings { get; }
        public SavesLibraryOperations Operations { get; }
        public Fixture()
        {
            Directory.CreateDirectory(Root);
            Settings = new LauncherSettings { DotMinecraft = Root };
            Operations = new SavesLibraryOperations(new ManifestService(new DownloadService(() => Settings)));
        }
        public void Version(string id, bool isolated)
        {
            var directory = Path.Combine(Root, "versions", id); Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, id + ".json"), "{}");
            var profiles = new InstanceSettingsStore(Root);
            profiles.Set(id, new VersionProfile { Isolation = isolated ? "isolated" : "shared" }); profiles.Save();
        }
        public string World(string gameRoot, string folder, string name, long time)
        {
            var directory = Path.Combine(gameRoot, "saves", folder); Directory.CreateDirectory(directory);
            using var gz = new GZipStream(File.Create(Path.Combine(directory, "level.dat")), CompressionMode.Compress);
            using var writer = new BinaryWriter(gz, Encoding.UTF8);
            writer.Write((byte)10); WriteString(writer, ""); writer.Write((byte)10); WriteString(writer, "Data");
            writer.Write((byte)8); WriteString(writer, "LevelName"); WriteString(writer, name);
            writer.Write((byte)4); WriteString(writer, "LastPlayed");
            Span<byte> number = stackalloc byte[8]; BinaryPrimitives.WriteInt64BigEndian(number, time); writer.Write(number);
            writer.Write((byte)0); writer.Write((byte)0);
            return directory;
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
            if (!resolved.StartsWith(temporary, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(resolved).StartsWith("stellaria-saves-parity-", StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected test cleanup path.");
            if (Directory.Exists(resolved)) Directory.Delete(resolved, true);
        }
    }
}
