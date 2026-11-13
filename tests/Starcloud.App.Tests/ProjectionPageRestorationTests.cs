using Starcloud.App.ViewModels;
using Starcloud.Core.Services;
using Starcloud.Core.Services.Lab;
using Starcloud.Core.Services.Projection;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class ProjectionPageRestorationTests
{
    [Fact]
    public void Scan_respects_instance_overrides_and_retains_stranded_instance_files()
    {
        using var fixture = new WorkspaceFixture();
        fixture.Profile("isolated", "isolated");
        fixture.Profile("shared", "shared");
        fixture.File("schematics/global.litematic", "global");
        fixture.File("versions/isolated/schematics/local.nbt", "instance");
        fixture.File("versions/shared/schematics/stranded.schem", "retained");
        var scan = fixture.Workspace.Scan();
        Assert.Equal(3, scan.Entries.Count);
        Assert.Null(scan.Entries.Single(e => e.Name == "global.litematic").VersionId);
        Assert.True(scan.Targets.Single(t => t.VersionId == "isolated").Isolated);
        Assert.Equal(fixture.Workspace.GlobalDirectory, scan.Targets.Single(t => t.VersionId == "shared").Directory);
        Assert.Equal("shared", scan.Entries.Single(e => e.Name == "stranded.schem").VersionId);
        Assert.Single(ProjectionPageWorkspace.Filter(scan.Entries, "local", "instances", ".nbt"));
        Assert.Empty(ProjectionPageWorkspace.Filter(scan.Entries, null, "global", ".nbt"));
    }

    [Fact]
    public async Task Copy_preserves_collision_and_move_removes_only_selected_source()
    {
        using var fixture = new WorkspaceFixture();
        fixture.Profile("isolated", "isolated");
        fixture.File("schematics/build.nbt", "source");
        var existing = fixture.File("versions/isolated/schematics/build.nbt", "keep");
        var scan = fixture.Workspace.Scan();
        var source = scan.Entries.Single(e => e.VersionId is null);
        var target = scan.Targets.Single(t => t.VersionId == "isolated");
        var copy = await fixture.Workspace.TransferAsync(source, target, false);
        Assert.EndsWith("build-2.nbt", copy);
        Assert.Equal("keep", System.IO.File.ReadAllText(existing));
        Assert.Equal("source", System.IO.File.ReadAllText(copy));
        Assert.True(System.IO.File.Exists(source.FilePath));
        var copied = fixture.Workspace.Scan().Entries.Single(e => e.FilePath == copy);
        var moved = await fixture.Workspace.TransferAsync(copied, scan.Targets.Single(t => t.VersionId is null), true);
        Assert.False(System.IO.File.Exists(copy));
        Assert.Equal("source", System.IO.File.ReadAllText(moved));
        Assert.True(System.IO.File.Exists(source.FilePath));
    }

    [Fact]
    public async Task Changed_sources_and_changed_targets_are_rejected_before_mutation()
    {
        using var fixture = new WorkspaceFixture();
        fixture.Profile("isolated", "isolated");
        var path = fixture.File("schematics/build.nbt", "original");
        var scan = fixture.Workspace.Scan();
        var source = Assert.Single(scan.Entries);
        System.IO.File.WriteAllText(path, "changed file content");
        await Assert.ThrowsAsync<IOException>(() => fixture.Workspace.DeleteAsync(source));
        Assert.True(System.IO.File.Exists(path));
        var updated = Assert.Single(fixture.Workspace.Scan().Entries);
        fixture.Profile("isolated", "shared");
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Workspace.TransferAsync(updated, scan.Targets.Single(t => t.VersionId == "isolated"), true));
        Assert.Equal("changed file content", System.IO.File.ReadAllText(path));
    }

    [Fact]
    public async Task Delete_rejects_files_outside_current_library()
    {
        using var fixture = new WorkspaceFixture();
        var outside = Path.Combine(fixture.Parent, "outside.nbt");
        System.IO.File.WriteAllText(outside, "keep");
        var info = new FileInfo(outside);
        await Assert.ThrowsAsync<IOException>(() => fixture.Workspace.DeleteAsync(new(outside, info.Name, info.Length, info.LastWriteTimeUtc, null)));
        Assert.Equal("keep", System.IO.File.ReadAllText(outside));
    }

    [Fact]
    public void Failed_metadata_write_preserves_original_bytes_and_cleans_temporary_file()
    {
        using var fixture = new WorkspaceFixture();
        var path = fixture.File("schematics/invalid.litematic", "not NBT");
        var file = new FileInfo(path);
        var original = System.IO.File.ReadAllBytes(path);
        var info = new ProjectionInfo { FilePath = path, FileSizeBytes = file.Length, ModifiedAt = file.LastWriteTime };
        Assert.ThrowsAny<Exception>(() => ProjectionPageWorkspace.SaveMetadata(info, "new name", "author", "description"));
        Assert.Equal(original, System.IO.File.ReadAllBytes(path));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.tmp"));
    }

    [Fact]
    public void Real_structure_export_and_metadata_edit_round_trip_through_Core()
    {
        using var fixture = new WorkspaceFixture();
        var source = fixture.File("schematics/structure.nbt", "");
        NbtList Ints(string name, params int[] values) => new() { Name = name, ItemType = Nbt.TagInt, Items = values.Select(v => (NbtTag)new NbtInt { Value = v }).ToList() };
        var stone = new NbtCompound(); stone.Items.Add(new NbtString { Name = "Name", Value = "minecraft:stone" });
        var block = new NbtCompound(); block.Items.Add(Ints("pos", 0, 0, 0)); block.Items.Add(new NbtInt { Name = "state", Value = 0 });
        var root = new NbtCompound();
        root.Items.Add(new NbtInt { Name = "DataVersion", Value = 3953 });
        root.Items.Add(Ints("size", 1, 1, 1));
        root.Items.Add(new NbtList { Name = "palette", ItemType = Nbt.TagCompound, Items = [stone] });
        root.Items.Add(new NbtList { Name = "blocks", ItemType = Nbt.TagCompound, Items = [block] });
        Nbt.WriteFile(source, root);
        var parsed = ProjectionReader.Read(source);
        var converted = Path.ChangeExtension(source, ".litematic");
        ProjectionPageWorkspace.Export(parsed, converted, true, false);
        var litematic = ProjectionReader.Read(converted);
        Assert.Equal(ProjectionFormat.Litematic, litematic.Format);
        Assert.Equal(1, litematic.TotalBlocks);
        ProjectionPageWorkspace.SaveMetadata(litematic, "Edited", "Test author", "Description");
        var edited = ProjectionReader.Read(converted);
        Assert.Equal("Edited", edited.Name);
        Assert.Equal("Test author", edited.Author);
        Assert.Equal(1, edited.TotalBlocks);
        Assert.True(System.IO.File.Exists(source));
        Assert.Throws<IOException>(() => ProjectionPageWorkspace.Export(parsed, converted, true, false));
    }

    [Fact]
    public void Text_edits_retain_selection_styles_and_export_styles_after_color_codes()
    {
        var document = new LabPageTextDocument();
        document.SetText("abc"); document.Paint(0, 1, "#f55"); document.Toggle(0, 1, "bold");
        document.SetText("aXbc");
        var runs = document.Runs(false);
        Assert.Equal("aX", runs[0].Text);
        Assert.True(runs[0].Style.Bold);
        Assert.Equal("#FF5555", runs[0].Style.Hex);
        var output = document.Export(false);
        Assert.StartsWith("§r" + McText.HexPrefix("#FF5555") + "§laX", output);
        Assert.Equal(document.Text, McText.Strip(output));
        Assert.Equal(document.Text, McText.Strip(document.Export(true)));
        Assert.Throws<ArgumentException>(() => document.Paint(0, 0, "#fff"));
        Assert.Throws<ArgumentException>(() => document.Paint(0, 1, "invalid"));
    }

    [Fact]
    public void Gradient_never_inserts_format_codes_inside_a_surrogate_pair()
    {
        var document = new LabPageTextDocument(); document.SetText("😀A"); document.Paint(0, document.Text.Length, "#ff0000", "#0000ff");
        var runs = document.Runs(false);
        Assert.Equal("😀", runs[0].Text);
        Assert.Equal("A", runs[1].Text);
        Assert.Equal("😀A", McText.Strip(document.Export(false)));
    }

    private sealed class WorkspaceFixture : IDisposable
    {
        public string Parent { get; } = Path.Combine(Path.GetTempPath(), "stellaria-projection-pages-" + Guid.NewGuid().ToString("N"));
        public string Root => Path.Combine(Parent, "minecraft");
        public ProjectionPageWorkspace Workspace { get; }
        public WorkspaceFixture() { Directory.CreateDirectory(Root); Workspace = new(new LauncherSettings { DotMinecraft = Root, VersionIsolated = false }); }
        public string File(string relative, string content) { var path = Path.Combine(Root, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)!); System.IO.File.WriteAllText(path, content); return path; }
        public void Profile(string id, string isolation) { File($"versions/{id}/{id}.json", $"{{\"id\":\"{id}\"}}"); var store = new InstanceSettingsStore(Root); store.Set(id, new VersionProfile { Isolation = isolation }); store.Save(); }
        public void Dispose() { if (Directory.Exists(Parent)) Directory.Delete(Parent, true); }
    }
}
