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
    private static async Task<object?> DispatchFriendsAsync(TextWriter stdout, string method, JsonElement p)
    {
        switch (method)
        {
            case "friends.list":
                return new
                {
                    signedIn = _friends.IsSignedIn,
                    friends = await _friends.GetFriendsAsync(),
                };

            case "friends.requests":
                return new
                {
                    signedIn = _friends.IsSignedIn,
                    requests = await _friends.GetRequestsAsync(),
                };

            case "friends.search":
            {
                var results = await _friends.SearchAsync(p.GetProperty("query").GetString() ?? "");
                return new { results };
            }

            case "friends.sendRequest":
            {
                await _friends.SendRequestAsync(
                    p.GetProperty("target").GetString() ?? "",
                    p.TryGetProperty("message", out var reqMsg) ? reqMsg.GetString() : null);
                return new { ok = true };
            }

            case "friends.acceptRequest":
                await _friends.AcceptRequestAsync(p.GetProperty("requestId").GetString()!);
                return new { ok = true };

            case "friends.rejectRequest":
                await _friends.RejectRequestAsync(p.GetProperty("requestId").GetString()!);
                return new { ok = true };

            case "friends.cancelRequest":
                await _friends.CancelRequestAsync(p.GetProperty("requestId").GetString()!);
                return new { ok = true };

            case "friends.remove":
                await _friends.RemoveFriendAsync(p.GetProperty("userId").GetString()!);
                return new { ok = true };

            case "friends.invites":
                return new
                {
                    signedIn = _friends.IsSignedIn,
                    invites = await _friends.GetInvitesAsync(),
                };

            case "friends.createInvite":
            {
                var invite = await _friends.CreateInviteAsync(
                    p.GetProperty("userId").GetString() ?? "",
                    p.TryGetProperty("address", out var invAddr) ? invAddr.GetString() : null,
                    p.TryGetProperty("port", out var invPort) && invPort.ValueKind == JsonValueKind.Number
                        ? invPort.GetInt32()
                        : null,
                    p.TryGetProperty("roomCode", out var invRoom) ? invRoom.GetString() : null,
                    p.TryGetProperty("message", out var invMsg) ? invMsg.GetString() : null);
                return new { invite };
            }

            case "friends.acceptInvite":
                await _friends.AcceptInviteAsync(p.GetProperty("inviteId").GetString()!);
                return new { ok = true };

            case "friends.declineInvite":
                await _friends.DeclineInviteAsync(p.GetProperty("inviteId").GetString()!);
                return new { ok = true };

            case "friends.cancelInvite":
                await _friends.CancelInviteAsync(p.GetProperty("inviteId").GetString()!);
                return new { ok = true };

            case "friends.conversation":
            {
                long? beforeId = p.TryGetProperty("beforeId", out var convBefore) &&
                                convBefore.ValueKind == JsonValueKind.Number
                    ? convBefore.GetInt64()
                    : null;
                var page = await _friends.GetConversationAsync(
                    p.GetProperty("userId").GetString()!, beforeId);
                return new { page };
            }

            case "friends.send":
            {
                var message = await _friends.SendMessageAsync(
                    p.GetProperty("userId").GetString()!,
                    p.GetProperty("content").GetString() ?? "");
                return new { message };
            }

            case "friends.markRead":
            {
                var updated = await _friends.MarkReadAsync(p.GetProperty("userId").GetString()!);
                return new { updated };
            }
            default:
                throw new Exception($"未知方法：{method}");
        }
    }
}
