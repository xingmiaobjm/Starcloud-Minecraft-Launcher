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
    private static async Task<object?> DispatchCatalogAsync(TextWriter stdout, string method, JsonElement p)
    {
        switch (method)
        {
            case "catalog.versions":
            {
                var force = p.TryGetProperty("force", out var f) && f.GetBoolean();
                var manifest = await _manifest.GetManifestAsync(force);
                var installed = _manifest.ListInstalled(_settings.DotMinecraft);
                var installedIds = installed.Select(i => i.Id).ToHashSet();
                return new
                {
                    remote = manifest.Versions.Select(v => new
                    {
                        v.Id,
                        v.Type,
                        v.Url,
                        v.ReleaseTime,
                        installed = installedIds.Contains(v.Id),
                    }),
                    installed = installed.Select(i => new { i.Id, i.SizeBytes }),
                };
            }

            case "catalog.installed":
            {
                var instances = new InstanceSettingsStore(_settings.DotMinecraft);
                return new
                {
                    installed = _manifest
                        .ListInstalled(_settings.DotMinecraft)
                        .Select(i => DescribeInstalled(i, instances)),
                };
            }

            default:
                throw new Exception($"未知方法：{method}");
        }
    }
}
