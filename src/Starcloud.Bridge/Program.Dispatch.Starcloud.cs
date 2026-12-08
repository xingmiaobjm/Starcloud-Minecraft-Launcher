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
    private static async Task<object?> DispatchStarcloudAsync(TextWriter stdout, string method, JsonElement p)
    {
        switch (method)
        {
            case "starcloud.state":
                return new
                {
                    loggedIn = _starcloudId.IsLoggedIn,
                    userId = _starcloudId.Current?.UserId,
                    displayName = _starcloudId.Current?.DisplayName,
                    channel = _starcloudId.Current?.Channel,
                    loginAt = _starcloudId.Current?.LoginAt,
                };

            case "starcloud.login":
            {
                var session = await _starcloudId.LoginAsync(
                    p.GetProperty("id").GetString() ?? "",
                    p.GetProperty("password").GetString() ?? "");
                return new
                {
                    loggedIn = true,
                    userId = session.UserId,
                    displayName = session.DisplayName,
                    channel = session.Channel,
                    loginAt = session.LoginAt,
                };
            }

            case "starcloud.sendCode":
            {
                var retryAfter = await _starcloudId.SendEmailCodeAsync(
                    p.GetProperty("email").GetString() ?? "");
                return new { retryAfter };
            }

            case "starcloud.register":
            {
                await _starcloudId.RegisterAsync(
                    p.GetProperty("id").GetString() ?? "",
                    p.GetProperty("password").GetString() ?? "",
                    p.GetProperty("email").GetString() ?? "",
                    p.GetProperty("code").GetString() ?? "");
                return new { ok = true };
            }

            case "starcloud.logout":
                _starcloudId.Logout();
                return new { ok = true };

            default:
                throw new Exception($"未知方法：{method}");
        }
    }
}
