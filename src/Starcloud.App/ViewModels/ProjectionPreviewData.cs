using System.Text.Json;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Core.Services;
using Starcloud.Core.Services.Lab;

namespace Starcloud.App.ViewModels;

/// <summary>一次投影预览所需的体素、模型、方块状态和纹理资源快照。</summary>
public sealed record ProjectionPreviewData(
    ProjectionVoxels Voxels,
    ProjectionAssets Assets,
    string? AssetSource)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.General);

    /// <summary>
    /// 在后台线程读取投影并收集本机 Minecraft 资源。资源句柄在快照完成后立即释放，
    /// 因此切换投影或更新版本时不会长期占用游戏 jar。
    /// </summary>
    public static ProjectionPreviewData Load(
        IProjectionEngine engine,
        LauncherSettings settings,
        string path,
        int maxBlocks,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();

        using var assets = new MinecraftAssets(() => settings);
        var voxels = engine.ExportVoxels(path, maxBlocks, assets);
        cancellationToken.ThrowIfCancellationRequested();
        if (voxels.Unsupported is not null)
            return new ProjectionPreviewData(voxels, EmptyAssets(), assets.SourceLabel);

        var projectionAssets = ProjectionAssetCollector.Collect(voxels.BlockIds, assets.Read);
        cancellationToken.ThrowIfCancellationRequested();
        return new ProjectionPreviewData(voxels, projectionAssets, assets.SourceLabel);
    }

    /// <summary>按 WinUI 预览页的协议生成消息。每条消息都带请求序号，便于宿主丢弃旧请求。</summary>
    public IEnumerable<string> Messages(string requestId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        cancellationToken.ThrowIfCancellationRequested();

        if (Voxels.Unsupported is { } reason)
        {
            yield return Serialize(new { type = "notice", requestId, text = reason });
            yield break;
        }

        yield return Serialize(new
        {
            type = "voxelBegin",
            requestId,
            sizeX = Voxels.SizeX,
            sizeY = Voxels.SizeY,
            sizeZ = Voxels.SizeZ,
            truncated = Voxels.Truncated,
            assetSource = AssetSource ?? string.Empty,
        });

        foreach (var items in Chunks(Assets.BlockStates, 200, cancellationToken))
            yield return Serialize(new { type = "voxelStates", requestId, items });

        foreach (var items in Chunks(Assets.Models, 200, cancellationToken))
            yield return Serialize(new { type = "voxelModels", requestId, items });

        var textures = Assets.Textures.ToDictionary(
            pair => pair.Key,
            pair => "data:image/png;base64," + Convert.ToBase64String(pair.Value),
            StringComparer.Ordinal);
        foreach (var items in Chunks(textures, 60, cancellationToken))
            yield return Serialize(new { type = "voxelTextures", requestId, items });

        const int blockChunk = 20_000;
        for (var start = 0; start < Voxels.Blocks.Count; start += blockChunk)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(blockChunk, Voxels.Blocks.Count - start);
            var items = new object[count];
            for (var offset = 0; offset < count; offset++)
            {
                var block = Voxels.Blocks[start + offset];
                items[offset] = new object[] { block.X, block.Y, block.Z, block.State };
            }
            yield return Serialize(new { type = "voxelBlocks", requestId, items });
        }

        cancellationToken.ThrowIfCancellationRequested();
        yield return Serialize(new { type = "voxelEnd", requestId });
    }

    private static IEnumerable<Dictionary<string, T>> Chunks<T>(
        IReadOnlyDictionary<string, T> source,
        int size,
        CancellationToken cancellationToken)
    {
        var chunk = new Dictionary<string, T>(size, StringComparer.Ordinal);
        foreach (var pair in source)
        {
            cancellationToken.ThrowIfCancellationRequested();
            chunk[pair.Key] = pair.Value;
            if (chunk.Count < size) continue;
            yield return chunk;
            chunk = new Dictionary<string, T>(size, StringComparer.Ordinal);
        }
        if (chunk.Count > 0) yield return chunk;
    }

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, JsonOptions);

    private static ProjectionAssets EmptyAssets() =>
        new(
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, byte[]>(StringComparer.Ordinal));
}
