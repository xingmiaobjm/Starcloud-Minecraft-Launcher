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
    private static async Task<object?> DispatchNovaAsync(TextWriter stdout, string method, JsonElement p)
    {
        switch (method)
        {
            case "nova.config.get":
            {
                var profile = _settings.ActiveLlmProfile();
                return new
                {
                    baseUrl = profile?.BaseUrl ?? "",
                    apiKey = profile?.ApiKey ?? "",
                    model = profile?.Model ?? "",
                    gatewayEnabled = _settings.NovaGatewayEnabled,
                };
            }

            case "nova.config.set":
            {
                var baseUrl = p.TryGetProperty("baseUrl", out var bu) &&
                              bu.ValueKind == JsonValueKind.String
                    ? bu.GetString() ?? ""
                    : "";
                var apiKey = p.TryGetProperty("apiKey", out var ak) &&
                             ak.ValueKind == JsonValueKind.String
                    ? ak.GetString() ?? ""
                    : "";
                var model = p.TryGetProperty("model", out var md) &&
                            md.ValueKind == JsonValueKind.String
                    ? md.GetString() ?? ""
                    : "";
                if (baseUrl.Length == 0 && apiKey.Length == 0 && model.Length == 0)
                {
                    _settings.NovaLlmProfiles.Clear();
                    _settings.NovaLlmActiveId = null;
                }
                else
                {
                    var profile = _settings.ActiveLlmProfile()
                        ?? new NovaLlmProfile { Id = "custom", Name = "自定义模型" };
                    profile.BaseUrl = baseUrl;
                    profile.ApiKey = apiKey;
                    profile.Model = model;
                    if (string.IsNullOrWhiteSpace(profile.Name))
                        profile.Name = "自定义模型";
                    _settings.NovaLlmProfiles.Clear();
                    _settings.NovaLlmProfiles.Add(profile);
                    _settings.NovaLlmActiveId = profile.Id;
                }
                if (p.TryGetProperty("gatewayEnabled", out var gw) &&
                    gw.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    _settings.NovaGatewayEnabled = gw.GetBoolean();
                _settings.Save();
                return new { baseUrl, apiKey, model, gatewayEnabled = _settings.NovaGatewayEnabled };
            }

            case "nova.plan.execute":
            {
                var planId = p.GetProperty("id").GetString()!;
                if (!PendingNovaPlans.TryRemove(planId, out var pending))
                    throw new Exception("确认清单已失效，请重新生成");
                if (DateTime.UtcNow - pending.CreatedAt > PendingPlanTtl)
                {
                    _novaLog.LogCancelled(pending.Plan);
                    throw new Exception("确认清单已过期，请重新生成");
                }
                // 与 App 共用 NovaActionLog：执行/取消/失败都落审计，不再裸调 ExecuteAsync。
                var message = await _novaLog.ExecuteConfirmedAsync(pending.Plan);
                return new { ok = true, message };
            }

            case "nova.plan.discard":
            {
                var planId = p.GetProperty("id").GetString()!;
                if (PendingNovaPlans.TryRemove(planId, out var discarded))
                    _novaLog.LogCancelled(discarded.Plan);
                return new { ok = true };
            }

            default:
                throw new Exception($"未知方法：{method}");
        }
    }
}
