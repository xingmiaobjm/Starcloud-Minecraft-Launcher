using System.Text.Json;
using Starcloud.App.ViewModels;
using Starcloud.Core.Services;
using Starcloud.Core.Services.Lab;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class ProjectionPreviewDataTests
{
    [Fact]
    public void Messages_preserve_textures_as_base64_and_emit_the_expected_order()
    {
        var data = new ProjectionPreviewData(
            new ProjectionVoxels(2, 3, 4, [new VoxelBlock(1, 2, 3, "minecraft:stone")], false, null),
            new ProjectionAssets(
                new Dictionary<string, string> { ["minecraft:stone"] = "state" },
                new Dictionary<string, string> { ["minecraft:block/stone"] = "model" },
                new Dictionary<string, byte[]> { ["minecraft:block/stone"] = [0, 1, 2, 255] }),
            "1.20.1");

        var messages = data.Messages("request-a").Select(json => JsonDocument.Parse(json)).ToArray();
        Assert.Equal(["voxelBegin", "voxelStates", "voxelModels", "voxelTextures", "voxelBlocks", "voxelEnd"],
            messages.Select(m => m.RootElement.GetProperty("type").GetString()!).ToArray());
        Assert.All(messages, message => Assert.Equal("request-a", message.RootElement.GetProperty("requestId").GetString()));
        Assert.Equal("data:image/png;base64,AAEC/w==",
            messages[3].RootElement.GetProperty("items").GetProperty("minecraft:block/stone").GetString());
        var block = messages[4].RootElement.GetProperty("items")[0];
        Assert.Equal("minecraft:stone", block[3].GetString());
    }

    [Fact]
    public void Messages_chunk_large_payloads_and_honor_cancellation()
    {
        var blocks = Enumerable.Range(0, 20_001)
            .Select(i => new VoxelBlock(i, 0, 0, "minecraft:stone"))
            .ToArray();
        var states = Enumerable.Range(0, 201)
            .ToDictionary(i => "minecraft:block" + i, i => "state" + i);
        var data = new ProjectionPreviewData(
            new ProjectionVoxels(20_001, 1, 1, blocks, false, null),
            new ProjectionAssets(states, new Dictionary<string, string>(), new Dictionary<string, byte[]>()),
            null);

        var messages = data.Messages("request-b").Select(json => JsonDocument.Parse(json)).ToArray();
        Assert.Equal(2, messages.Count(m => m.RootElement.GetProperty("type").GetString() == "voxelStates"));
        Assert.Equal(2, messages.Count(m => m.RootElement.GetProperty("type").GetString() == "voxelBlocks"));
        var firstBlockChunk = messages.First(m => m.RootElement.GetProperty("type").GetString() == "voxelBlocks");
        Assert.Equal(20_000, firstBlockChunk.RootElement.GetProperty("items").GetArrayLength());

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => data.Messages("request-c", cancellation.Token).ToArray());
    }

    [Fact]
    public void Unsupported_projection_emits_only_a_notice()
    {
        var data = new ProjectionPreviewData(
            new ProjectionVoxels(0, 0, 0, [], false, "unsupported"),
            new ProjectionAssets(new Dictionary<string, string>(), new Dictionary<string, string>(), new Dictionary<string, byte[]>()),
            null);

        var message = JsonDocument.Parse(Assert.Single(data.Messages("request-c")));
        Assert.Equal("notice", message.RootElement.GetProperty("type").GetString());
        Assert.Equal("unsupported", message.RootElement.GetProperty("text").GetString());
    }

    [Fact]
    public void Minecraft_assets_release_the_client_jar_when_the_preview_snapshot_is_disposed()
    {
        using var fixture = new ProjectionAssetFixture();
        var settings = new LauncherSettings
        {
            DotMinecraft = fixture.Root,
            LastVersion = "test",
            VersionIsolated = false,
        };

        using (var assets = new MinecraftAssets(() => settings))
            Assert.NotNull(assets.Read("minecraft/blockstates/stone.json"));

        using var replacement = new FileStream(fixture.JarPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(replacement.Length > 0);
    }

    [Fact]
    public void Load_collects_blockstates_models_and_png_textures_from_the_client_jar()
    {
        using var fixture = new ProjectionAssetFixture();
        var settings = new LauncherSettings { DotMinecraft = fixture.Root, LastVersion = "test", VersionIsolated = false };
        var voxels = new ProjectionVoxels(1, 1, 1, [new VoxelBlock(0, 0, 0, "minecraft:stone")], false, null);

        var data = ProjectionPreviewData.Load(new PreviewEngine(voxels), settings, Path.Combine(fixture.Root, "build.litematic"), 5000);

        Assert.Equal("{\"variants\":{\"\":{\"model\":\"minecraft:block/stone\"}}}", data.Assets.BlockStates["minecraft:stone"]);
        Assert.Equal("{\"textures\":{\"all\":\"minecraft:block/stone\"}}", data.Assets.Models["minecraft:block/stone"]);
        Assert.Equal([0, 1, 2, 255], data.Assets.Textures["minecraft:block/stone"]);
        Assert.Equal("test", data.AssetSource);
    }

    private sealed class ProjectionAssetFixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "stellaria-preview-assets-" + Guid.NewGuid().ToString("N"));
        public string JarPath { get; }

        public ProjectionAssetFixture()
        {
            var versionDirectory = Path.Combine(Root, "versions", "test");
            Directory.CreateDirectory(versionDirectory);
            JarPath = Path.Combine(versionDirectory, "test.jar");
            using var archive = System.IO.Compression.ZipFile.Open(JarPath, System.IO.Compression.ZipArchiveMode.Create);
            WriteAsset(archive, "assets/minecraft/blockstates/stone.json", "{\"variants\":{\"\":{\"model\":\"minecraft:block/stone\"}}}");
            WriteAsset(archive, "assets/minecraft/models/block/stone.json", "{\"textures\":{\"all\":\"minecraft:block/stone\"}}");
            WriteAsset(archive, "assets/minecraft/textures/block/stone.png", [0, 1, 2, 255]);
        }

        private static void WriteAsset(System.IO.Compression.ZipArchive archive, string name, string contents)
        {
            var entry = archive.CreateEntry(name);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(contents);
        }

        private static void WriteAsset(System.IO.Compression.ZipArchive archive, string name, byte[] contents)
        {
            using var stream = archive.CreateEntry(name).Open();
            stream.Write(contents);
        }

        public void Dispose()
        {
            if (Directory.Exists(Root)) Directory.Delete(Root, true);
        }
    }

    private sealed class PreviewEngine(ProjectionVoxels voxels) : Starcloud.Stellaria.Kernel.Contracts.IProjectionEngine
    {
        public string DisplayName => "test";
        public IReadOnlyList<string> Directories() => [];
        public IReadOnlyList<Starcloud.Core.Services.ProjectionFile> List() => [];
        public Starcloud.Core.Services.Projection.ProjectionInfo Read(string path) => throw new NotSupportedException();
        public ProjectionVoxels ExportVoxels(string path, int maxBlocks = VoxelExporter.MaxBlocks, MinecraftAssets? assets = null) => voxels;
        public void UpdateMetadata(string path, string name, string author, string description) => throw new NotSupportedException();
        public string ConvertToStructureNbt(string source, string dest) => throw new NotSupportedException();
        public string ConvertToLitematic(string source, string dest) => throw new NotSupportedException();
        public bool CanConvert(Starcloud.Core.Services.Projection.ProjectionFormat format) => false;
    }
}
