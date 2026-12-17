using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Starcloud.Core;
using Starcloud.Core.Models;
using Starcloud.Core.Plugins;
using Starcloud.Stellaria.Kernel;
using Starcloud.Core.Services;
using Starcloud.Core.Services.Lab;
using Starcloud.Core.Services.Multiplayer;
using Starcloud.Core.Services.Projection;

namespace Starcloud.Bridge;

public static partial class Program
{
    private static ProjectionCommunityService? _projectionCommunity;

    /// <summary>投影社区服务：源按当前设置即时重建，所以这里只保留一个实例即可。</summary>
    private static ProjectionCommunityService ProjectionCommunity =>
        _projectionCommunity ??= new ProjectionCommunityService(() => _settings, _download);

    private static async Task<object?> DispatchLabAsync(TextWriter stdout, string method, JsonElement p)
    {
        switch (method)
        {
            case "lab.load":
            {
                var path = p.GetProperty("path").GetString()!;
                if (!File.Exists(path))
                    throw new Exception($"文件不存在：{path}");
                var voxels = VoxelExporter.Read(path, VoxelExporter.MaxBlocks);
                if (voxels.Unsupported is { } unsupported)
                    return new { ok = false, path, unsupported };
                var stats = voxels.Blocks
                    .GroupBy(b => LabStripState(b.State))
                    .Select(g => new { id = g.Key, count = g.Count() })
                    .OrderByDescending(x => x.count)
                    .ToList();
                const int previewLimit = 8000;
                var stride = Math.Max(1, voxels.Blocks.Count / previewLimit);
                var preview = new List<object>();
                for (var i = 0; i < voxels.Blocks.Count && preview.Count < previewLimit; i += stride)
                {
                    var block = voxels.Blocks[i];
                    preview.Add(new
                    {
                        block.X,
                        block.Y,
                        block.Z,
                        id = LabStripState(block.State),
                    });
                }
                return new
                {
                    ok = true,
                    path,
                    sizeX = voxels.SizeX,
                    sizeY = voxels.SizeY,
                    sizeZ = voxels.SizeZ,
                    truncated = voxels.Truncated,
                    totalBlocks = voxels.Blocks.Count,
                    distinctBlocks = stats.Count,
                    stats = stats.Take(60),
                    preview,
                    previewTruncated = preview.Count < voxels.Blocks.Count,
                };
            }

            case "lab.assets":
            {
                // 投影预览用 Win 端同一套渲染器（three.js + deepslate）。
                // 它需要的不只是方块坐标，还有 blockstates / models / textures，
                // 这些由 Core 的 ProjectionAssetCollector 从客户端 jar 里抽（Win 端也是这条路）。
                var assetsPath = LabSafePath(p.GetProperty("path").GetString()!);
                var budget = LabInt(p, "budget", VoxelExporter.MaxBlocks);
                var assets = new MinecraftAssets(() => _settings);
                var voxels = VoxelExporter.Read(assetsPath, budget, assets);
                var pack = ProjectionAssetCollector.Collect(voxels.BlockIds, assets.Read);
                return new
                {
                    sizeX = voxels.SizeX,
                    sizeY = voxels.SizeY,
                    sizeZ = voxels.SizeZ,
                    truncated = voxels.Truncated,
                    assetSource = assets.SourceLabel ?? "",
                    blocks = voxels.Blocks.Select(b => new object[] { b.X, b.Y, b.Z, b.State }),
                    states = pack.BlockStates,
                    models = pack.Models,
                    textures = pack.Textures.ToDictionary(
                        kv => kv.Key,
                        kv => "data:image/png;base64," + Convert.ToBase64String(kv.Value)),
                };
            }

            case "lab.worldEater":
            {
                var options = new WorldEaterOptions(
                    Length: LabInt(p, "length", 64),
                    Width: LabInt(p, "width", 16),
                    Layers: LabInt(p, "layers", 3),
                    Spacing: LabInt(p, "spacing", 2),
                    LayerGap: LabInt(p, "layerGap", 1),
                    Offset: LabInt(p, "offset", 2));
                var error = WorldEater.Validate(options);
                if (error is not null) throw new Exception(error);
                var dir = Path.Combine(LauncherPaths.DataDir, "lab");
                Directory.CreateDirectory(dir);
                var dest = Path.Combine(dir,
                    $"world-eater-{DateTime.Now:yyyyMMdd-HHmmss}.litematic");
                var path = WorldEater.GenerateLitematic(options, dest);
                return new { ok = true, path };
            }

            case "lab.palette":
                return new
                {
                    colors = McText.LegacyColors.Select(c => new { code = c.Code.ToString(), name = c.Name, hex = c.Hex }),
                };

            case "lab.colorText":
            {
                var text = p.TryGetProperty("text", out var tEl) ? tEl.GetString() ?? "" : "";
                var mode = p.TryGetProperty("mode", out var mEl) ? mEl.GetString() ?? "solid" : "solid";
                var hex = p.TryGetProperty("hexColor", out var hEl) ? hEl.GetString() ?? "#FFD322" : "#FFD322";
                var fromHex = p.TryGetProperty("fromHex", out var fEl) ? fEl.GetString() ?? "#FFD322" : "#FFD322";
                var toHex = p.TryGetProperty("toHex", out var toEl) ? toEl.GetString() ?? "#00AAFF" : "#00AAFF";
                var legacy = p.TryGetProperty("legacyPalette", out var lEl) && lEl.GetBoolean();
                var exact = !p.TryGetProperty("exact", out var eEl) || eEl.GetBoolean();
                var segment = p.TryGetProperty("segmentLength", out var sEl) && sEl.ValueKind == JsonValueKind.Number
                    ? Math.Max(1, sEl.GetInt32())
                    : 1;
                var bold = p.TryGetProperty("bold", out var bEl) && bEl.GetBoolean();
                var italic = p.TryGetProperty("italic", out var iEl) && iEl.GetBoolean();
                var underline = p.TryGetProperty("underline", out var uEl) && uEl.GetBoolean();
                var strike = p.TryGetProperty("strikethrough", out var stEl) && stEl.GetBoolean();
                var magic = p.TryGetProperty("obfuscated", out var obEl) && obEl.GetBoolean();
                var style = McText.StyleCodes(bold, italic, underline, strike, magic);
                var result = mode switch
                {
                    "gradient" => McText.Gradient(text, fromHex, toHex, exact, segment, style),
                    "rainbow" => McText.Rainbow(text, exact, segment, style),
                    _ => McText.Solid(text, hex, legacy, style),
                };
                return new { ok = true, text = result };
            }

            case "lab.projectionCommunitySearch":
            {
                var query = p.TryGetProperty("query", out var qEl) ? qEl.GetString() ?? "" : "";
                var force = p.TryGetProperty("forceRefresh", out var fEl) && fEl.ValueKind == JsonValueKind.True;
                var (items, failed) = await ProjectionCommunity.SearchAsync(query, force);
                return new
                {
                    ok = true,
                    sources = ProjectionCommunity.SourceNames,
                    githubBase = ProjectionCommunity.GitHub.CurrentBaseLabel,
                    failedSources = failed,
                    items = items.Select(i => new
                    {
                        i.Source, i.Name, i.Author, i.Description, i.Stars,
                        updatedAt = i.UpdatedAt == DateTime.MinValue ? (DateTime?)null : i.UpdatedAt,
                        i.FullName, i.HtmlUrl, i.ImageUrl,
                    }),
                };
            }

            case "lab.projectionCommunityFiles":
            {
                var source = p.TryGetProperty("source", out var sEl) ? sEl.GetString() ?? "" : "";
                var fullName = p.TryGetProperty("fullName", out var fnEl) ? fnEl.GetString() ?? "" : "";
                if (source.Length == 0 || fullName.Length == 0)
                    throw new Exception("缺少 source / fullName");
                var item = new CommunityProjection(source, "", "", "", 0, DateTime.MinValue, fullName, "", "");
                var files = await ProjectionCommunity.ListFilesAsync(item);
                return new { ok = true, files = files.Select(f => new { f.Name, f.SizeBytes, f.SizeText, f.DownloadUrl }) };
            }

            case "lab.projectionCommunityDownload":
            {
                var url = p.TryGetProperty("url", out var uEl) ? uEl.GetString() ?? "" : "";
                var name = p.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                    throw new Exception("下载地址无效");
                if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileName(uri.LocalPath);
                if (string.IsNullOrWhiteSpace(name)) throw new Exception("无法确定文件名");
                // 只写启动器的全局投影目录，避免 Bridge 被当成任意路径写入器
                var directory = Path.Combine(_settings.DotMinecraft, "schematics");
                var path = await ProjectionCommunity.DownloadAsync(new CommunityFile(name, 0, url), directory);
                return new { ok = true, path };
            }

            default:
                throw new Exception($"未知方法：{method}");
        }
    }
}
