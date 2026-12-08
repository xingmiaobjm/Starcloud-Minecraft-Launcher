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
    private static async Task<object?> DispatchAuthAsync(TextWriter stdout, string method, JsonElement p)
    {
        switch (method)
        {
            case "auth.microsoft.start":
            {
                var code = await _msAuth.StartDeviceCodeAsync();
                PendingDeviceCodes[code.DeviceCode] = code;
                return new
                {
                    userCode = code.UserCode,
                    deviceCode = code.DeviceCode,
                    verificationUri = code.VerificationUri,
                    interval = code.Interval,
                };
            }

            case "auth.microsoft.poll":
            {
                var deviceCode = p.GetProperty("deviceCode").GetString()!;
                if (!PendingDeviceCodes.TryGetValue(deviceCode, out var code))
                    throw new Exception("设备码已失效，请重新开始登录");
                var (state, message, result) = await _msAuth.PollAsync(code);
                if (state == "pending") return new { state, message };
                PendingDeviceCodes.TryRemove(deviceCode, out _);
                if (state == "error" || result is null)
                    throw new Exception(message);
                var account = _accounts.AddOrUpdateMicrosoft(result.Uuid, result.Username);
                _accounts.SetSession(result.Uuid,
                    new AccountSession(result.AccessToken, result.RefreshToken, result.Xuid));
                if (result.RefreshToken is { Length: > 0 } bridgeRefresh)
                {
                    if (_settings.MicrosoftTokenPersist)
                        MicrosoftTokenStore.SaveSession(result.Uuid, bridgeRefresh,
                            result.AccessToken, MicrosoftTokenStore.AccessExpiry(), result.Xuid);
                    else
                        MicrosoftTokenStore.SaveNew(result.Uuid, bridgeRefresh);
                }
                return new
                {
                    state = "success",
                    account = new
                    {
                        uuid = account.Uuid,
                        name = account.Username,
                        type = account.Type,
                    },
                };
            }

            case "auth.yggdrasil.login":
            {
                var serverUrl = p.GetProperty("url").GetString()!;
                var username = p.GetProperty("username").GetString()!;
                var password = p.GetProperty("password").GetString()!;
                var server = await _yggdrasil.ResolveServerAsync(serverUrl);
                // clientToken 是设备标识（非鉴权 token）：同服务器同用户复用，否则新生成。
                var existing = _accounts.Accounts.FirstOrDefault(a =>
                    a.Type == "external" && a.Username == username &&
                    (a.ServerBase == server.Base || a.ServerAlias == serverUrl));
                var clientToken = string.IsNullOrEmpty(existing?.ClientToken)
                    ? Guid.NewGuid().ToString()
                    : AsUuid(existing!.ClientToken!);
                var result = await _yggdrasil.AuthenticateAsync(
                    server.Base, username, password, clientToken);
                var account = _accounts.AddOrUpdateExternal(
                    result.ProfileId, result.ProfileName, server.Base, serverUrl, server.ServerName);
                _accounts.SetSession(result.ProfileId, new AccountSession(result.AccessToken));
                return new
                {
                    state = "success",
                    account = new
                    {
                        uuid = account.Uuid,
                        name = account.Username,
                        type = account.Type,
                        serverName = account.ServerName,
                    },
                };
            }

            default:
                throw new Exception($"未知方法：{method}");
        }
    }
}
