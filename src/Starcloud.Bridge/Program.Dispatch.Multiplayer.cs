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
    private static async Task<object?> DispatchMultiplayerAsync(TextWriter stdout, string method, JsonElement p)
    {
        switch (method)
        {
            case "multiplayer.state":
            {
                var snap = _multiplayer.Snapshot ?? await _multiplayer.RefreshAsync();
                return MultiplayerPayload(snap);
            }

            case "multiplayer.selectProvider":
            {
                _multiplayer.SelectProvider(p.GetProperty("id").GetString()!);
                return MultiplayerPayload(await _multiplayer.RefreshAsync());
            }

            case "multiplayer.setNickname":
            {
                _multiplayer.Nickname = p.GetProperty("name").GetString() ?? "";
                return MultiplayerPayload(await _multiplayer.RefreshAsync());
            }

            case "multiplayer.setNodeRegion":
            {
                _multiplayer.NodeRegion = p.GetProperty("region").GetString() ?? "auto";
                return MultiplayerPayload(await _multiplayer.RefreshAsync());
            }

            case "multiplayer.setHostPort":
            {
                var port = p.GetProperty("port").GetInt32();
                if (port is <= 0 or > 65535)
                    throw new InvalidOperationException("本地游戏端口无效（1-65535）。");
                _settings.MultiplayerHostPort = port;
                _settings.Save();
                return MultiplayerPayload(await _multiplayer.RefreshAsync());
            }

            case "multiplayer.host":
            {
                await _multiplayer.HostAsync(CancellationToken.None);
                return MultiplayerPayload(await _multiplayer.RefreshAsync());
            }

            case "multiplayer.join":
            {
                await _multiplayer.JoinAsync(
                    p.GetProperty("room").GetString()!, CancellationToken.None);
                return MultiplayerPayload(await _multiplayer.RefreshAsync());
            }

            case "multiplayer.idle":
            {
                await _multiplayer.IdleAsync(CancellationToken.None);
                return MultiplayerPayload(await _multiplayer.RefreshAsync());
            }

            case "multiplayer.stop":
            {
                await _multiplayer.StopAsync(CancellationToken.None);
                return MultiplayerPayload(await _multiplayer.RefreshAsync());
            }

            case "multiplayer.logs":
                return new { logs = await _multiplayer.FetchLogsAsync(CancellationToken.None) };

            case "multiplayer.nodes":
                return new { nodes = await _multiplayer.FetchNodesAsync(CancellationToken.None) };

            default:
                throw new Exception($"未知方法：{method}");
        }
    }
}
