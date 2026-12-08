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
    private static async Task<object?> DispatchSkinsAsync(TextWriter stdout, string method, JsonElement p)
    {
        switch (method)
        {
            case "skins.list":
                return new { skins = _skins.List().Select(SkinPayload) };

            case "skins.importPath":
            {
                var path = p.GetProperty("path").GetString()!;
                string? name = p.TryGetProperty("name", out var nm) &&
                               nm.ValueKind == JsonValueKind.String
                    ? nm.GetString()
                    : null;
                var (entry, error) = _skins.ImportPath(path, name);
                if (entry is null) throw new Exception(error ?? "导入失败");
                return new { skin = SkinPayload(entry) };
            }

            case "skins.importUrl":
            {
                var url = p.GetProperty("url").GetString()!;
                string? name = p.TryGetProperty("name", out var nm) &&
                               nm.ValueKind == JsonValueKind.String
                    ? nm.GetString()
                    : null;
                var (entry, error) = await _skins.ImportUrlAsync(url, name, _download);
                if (entry is null) throw new Exception(error ?? "导入失败");
                return new { skin = SkinPayload(entry) };
            }

            case "skins.rename":
            {
                var id = p.GetProperty("id").GetString()!;
                var name = p.GetProperty("name").GetString()!;
                var (ok, error) = _skins.Rename(id, name);
                if (!ok) throw new Exception(error ?? "重命名失败");
                return new { skin = SkinPayload(_skins.Find(id)!) };
            }

            case "skins.setModel":
            {
                var id = p.GetProperty("id").GetString()!;
                var model = SkinModels.Normalize(p.GetProperty("model").GetString());
                if (!_skins.SetModel(id, model))
                    throw new Exception("皮肤不存在或型号非法");
                return new { skin = SkinPayload(_skins.Find(id)!) };
            }

            case "skins.delete":
            {
                var id = p.GetProperty("id").GetString()!;
                if (!_skins.Delete(id)) throw new Exception("皮肤不存在");
                // 账户上指向这张皮肤的引用一并清掉（与 Windows 端一致）。
                _accounts.ClearSkinReference(id);
                return new { ok = true };
            }

            case "skins.station.list":
            {
                var uuid = p.GetProperty("uuid").GetString()!;
                var account = _accounts.Accounts.FirstOrDefault(a => a.Uuid == uuid)
                    ?? throw new Exception("账户不存在");
                if (string.IsNullOrEmpty(account.ServerBase))
                    throw new Exception("该账户没有认证服务器地址");
                var token = _accounts.GetSession(uuid)?.AccessToken
                    ?? throw new Exception("第三方账户登录已过期，请重新登录");
                var list = await _skinStation.ListAsync(account.ServerBase, token);
                return new
                {
                    skins = list.Select(s => new
                    {
                        s.Id,
                        s.Name,
                        s.Model,
                        s.Url,
                        s.Slim,
                    }),
                };
            }

            case "skins.station.apply":
            {
                var uuid = p.GetProperty("uuid").GetString()!;
                var skinId = p.GetProperty("skinId").GetString()!;
                var account = _accounts.Accounts.FirstOrDefault(a => a.Uuid == uuid)
                    ?? throw new Exception("账户不存在");
                if (string.IsNullOrEmpty(account.ServerBase))
                    throw new Exception("该账户没有认证服务器地址");
                var token = _accounts.GetSession(uuid)?.AccessToken
                    ?? throw new Exception("第三方账户登录已过期，请重新登录");
                var list = await _skinStation.ListAsync(account.ServerBase, token);
                var skin = list.FirstOrDefault(s => s.Id == skinId)
                    ?? throw new Exception("皮肤站衣柜里没有这张皮肤");
                var message = await _skinStation.ApplyAsync(
                    account.ServerBase, token, skin);
                return new { message };
            }

            default:
                throw new Exception($"未知方法：{method}");
        }
    }
}
