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
    private static async Task<object?> DispatchProjectionsAsync(TextWriter stdout, string method, JsonElement p)
    {
        switch (method)
        {
            case "projections.scan":
            {
                var files = _projections.Scan();
                return new
                {
                    files = files.Select(f => new
                    {
                        filePath = f.FilePath,
                        fileName = f.FileName,
                        sizeBytes = f.SizeBytes,
                        modifiedAt = f.ModifiedAt.ToString("O"),
                        versionId = f.VersionId,
                    }),
                    versions = _projections.ListVersions(),
                };
            }

            case "projections.copy":
            {
                var src = LabSafePath(p.GetProperty("filePath").GetString()!);
                var versionId = LabNullableString(p, "versionId");
                var dest = _projections.CopyTo(src, versionId);
                return new { ok = true, path = dest };
            }

            case "projections.move":
            {
                var src = LabSafePath(p.GetProperty("filePath").GetString()!);
                var versionId = LabNullableString(p, "versionId");
                var dest = _projections.MoveTo(src, versionId);
                return new { ok = true, path = dest };
            }

            case "projections.delete":
            {
                var src = LabSafePath(p.GetProperty("filePath").GetString()!);
                _projections.Delete(src);
                return new { ok = true };
            }

            default:
                throw new Exception($"未知方法：{method}");
        }
    }
}
