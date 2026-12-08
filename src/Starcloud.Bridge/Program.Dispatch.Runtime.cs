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
    private static async Task<object?> DispatchRuntimeAsync(TextWriter stdout, string method, JsonElement p)
    {
        switch (method)
        {
            case "runtime.state":
                return RuntimePayload();

            case "runtime.select":
            {
                GameRuntimeMonitor.Instance.Select(p.GetProperty("pid").GetInt32());
                return RuntimePayload();
            }

            case "runtime.interval":
            {
                var ms = p.GetProperty("ms").GetInt32();
                GameRuntimeMonitor.Instance.IntervalMs = Math.Clamp(ms, 500, 10000);
                return RuntimePayload();
            }

            case "runtime.gpu":
            {
                GameRuntimeMonitor.Instance.CollectGpu =
                    p.TryGetProperty("enabled", out var ge) && ge.GetBoolean();
                return RuntimePayload();
            }

            case "runtime.kill":
            {
                var pid = p.TryGetProperty("pid", out var kp) ? kp.GetInt32() : 0;
                GameRuntimeMonitor.Instance.Kill(pid);
                return new { ok = true };
            }

            case "runtime.logs":
            {
                var count = p.TryGetProperty("lines", out var ln) ? ln.GetInt32() : 200;
                return new { lines = GameRuntimeMonitor.Instance.TailLog(Math.Clamp(count, 1, 500)) };
            }

            case "runtime.diagnose":
            {
                var report = await _diagnostics.DiagnoseAsync(_settings.DotMinecraft);
                return new
                {
                    scannedCount = report.ScannedCount,
                    issues = report.Issues.Select(i => new
                    {
                        versionId = i.VersionId, kind = i.Kind, detail = i.Detail, autoFixable = i.AutoFixable,
                    }),
                };
            }
            default:
                throw new Exception($"未知方法：{method}");
        }
    }
}
