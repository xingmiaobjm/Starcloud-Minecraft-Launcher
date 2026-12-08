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
    private static async Task<object?> DispatchJavaAsync(TextWriter stdout, string method, JsonElement p)
    {
        switch (method)
        {
            case "java.list":
            {
                var runtimes = await _java.ListRuntimesAsync(
                    CancellationToken.None,
                    Path.Combine(_settings.DotMinecraft, "runtime"));
                return new
                {
                    runtimes = runtimes.Select(r => new
                    {
                        r.Executable, r.MajorVersion, r.VersionString, r.Is64Bit, r.Source,
                    }),
                };
            }

            default:
                throw new Exception($"未知方法：{method}");
        }
    }
}
