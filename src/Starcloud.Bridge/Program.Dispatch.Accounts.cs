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
    private static async Task<object?> DispatchAccountsAsync(TextWriter stdout, string method, JsonElement p)
    {
        switch (method)
        {
            case "accounts.list":
                return new
                {
                    accounts = _accounts.Accounts.Select(AccountPayload),
                    current = _accounts.Default?.Uuid,
                };

            case "accounts.addOffline":
            {
                var name = p.GetProperty("name").GetString() ?? "";
                _accounts.AddOrUpdateOffline(name);
                return new { uuid = AccountStore.OfflineUuid(name), name };
            }

            case "accounts.setCurrent":
            {
                // 首选按类型各记一个（Core 语义）：换离线首选不会清掉正版首选。
                var uuid = p.GetProperty("uuid").GetString()!;
                _accounts.SetDefault(uuid);
                return new { ok = true };
            }

            case "accounts.remove":
            {
                var uuid = p.GetProperty("uuid").GetString()!;
                _accounts.Remove(uuid);
                return new { ok = true };
            }

            case "accounts.setSkin":
            {
                var uuid = p.GetProperty("uuid").GetString()!;
                string? skinId = p.TryGetProperty("skinId", out var sid) &&
                                 sid.ValueKind == JsonValueKind.String
                    ? sid.GetString()
                    : null;
                string? model = p.TryGetProperty("model", out var md) &&
                                md.ValueKind == JsonValueKind.String
                    ? md.GetString()
                    : null;
                var account = _accounts.SetSkin(uuid, skinId, model)
                    ?? throw new Exception($"账户不存在：{uuid}");
                return new { account = AccountPayload(account) };
            }

            default:
                throw new Exception($"未知方法：{method}");
        }
    }
}
