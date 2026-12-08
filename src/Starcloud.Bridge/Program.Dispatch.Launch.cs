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
    private static async Task<object?> DispatchLaunchAsync(TextWriter stdout, string method, JsonElement p)
    {
        switch (method)
        {
            case "launch.start":
            {
                var versionId = p.GetProperty("versionId").GetString()!;
                var playerName = p.TryGetProperty("playerName", out var pn) &&
                                 pn.ValueKind == JsonValueKind.String
                    ? pn.GetString() ?? ""
                    : "";
                var accountUuid = p.TryGetProperty("accountUuid", out var au) &&
                                  au.ValueKind == JsonValueKind.String
                    ? au.GetString()
                    : null;

                // 账户解析：显式 uuid → 默认账户 → 按玩家名补一个离线身份。
                StoredAccount? account = null;
                if (!string.IsNullOrEmpty(accountUuid))
                    account = _accounts.Accounts.FirstOrDefault(a => a.Uuid == accountUuid);
                account ??= _accounts.Default;
                if (account is null && !string.IsNullOrWhiteSpace(playerName))
                    account = _accounts.AddOrUpdateOffline(playerName);
                if (account is null)
                    throw new Exception("没有可用的游戏账户，请先在账户页添加");

                // 与 Windows 端同一套实例层叠：隔离三态、内存/Java/窗口覆盖。
                var dotMc = _settings.DotMinecraft;
                var profile = new InstanceSettingsStore(dotMc).Get(versionId);
                var isolated = InstanceLayout.IsIsolated(profile, _settings);
                var gameRoot = InstanceLayout.GameRoot(dotMc, versionId, isolated);
                var eff = InstanceLayout.Resolve(
                    dotMc, versionId, profile, _settings, MemoryAdvisor.Probe(gameRoot));

                LaunchCredentials credentials;
                string? agentJar = null;
                string? agentBase = null;
                switch (account.Type)
                {
                    case "microsoft":
                    {
                        var msSession = _accounts.GetSession(account.Uuid)
                            ?? throw new Exception("微软账户的登录已过期，请在账户页重新登录");
                        credentials = new LaunchCredentials(
                            account.Uuid, msSession.AccessToken, "msa", msSession.Xuid);
                        break;
                    }
                    case "external":
                    {
                        var extSession = _accounts.GetSession(account.Uuid)
                            ?? throw new Exception("第三方账户的登录已过期，请在账户页重新登录");
                        agentJar = AgentJarPath()
                            ?? throw new Exception("缺少 authlib-injector，无法启动第三方账户");
                        agentBase = account.ServerBase
                            ?? throw new Exception("第三方账户缺少认证服务器地址");
                        credentials = new LaunchCredentials(
                            account.Uuid, extSession.AccessToken, "legacy");
                        break;
                    }
                    default:
                        credentials = new LaunchCredentials(account.Uuid, "0", "legacy");
                        break;
                }

                var options = new LaunchOptions(
                    VersionId: versionId,
                    PlayerName: account.Username,
                    GameDir: eff.GameRoot,
                    SharedDir: dotMc,
                    MinMemoryMb: eff.MinMem,
                    MaxMemoryMb: eff.MaxMem,
                    JavaExecutable: eff.Java,
                    ExtraJvmArgs: eff.ExtraJvmArgs,
                    UseBuiltinJvmArgs: _settings.UseBuiltinJvmArgs,
                    Credentials: credentials,
                    Language: eff.Language,
                    LanguageOverride: eff.LanguageOverride,
                    WindowWidth: eff.WindowW,
                    WindowHeight: eff.WindowH,
                    Fullscreen: eff.Fullscreen,
                    EnvVars: eff.EnvVars,
                    PreLaunchCommand: eff.PreCmd,
                    PostLaunchCommand: eff.PostCmd,
                    AgentJarPath: agentJar,
                    AgentBase: agentBase,
                    // 本地皮肤：启动器起 127.0.0.1 回环服务托管 PNG，经 userProperties 注入。
                    PlayerSkinUrl: OfflineSkins.UrlFor(account.Uuid));

                var session = await _launcher.LaunchVersionAsync(
                    _settings.DotMinecraft, versionId, options);
                try
                {
                    GameRuntimeMonitor.Instance.Attach(session,
                        GameLaunchContextStore.Capture(versionId, eff,
                            GameLaunchContextStore.CountFiles(Path.Combine(eff.GameRoot, "mods")),
                            GameLaunchContextStore.CountFiles(Path.Combine(eff.GameRoot, "shaderpacks")),
                            GameLaunchContextStore.CountFiles(Path.Combine(eff.GameRoot, "resourcepacks"))),
                        session.CommandLine);
                }
                catch { /* 监控接管失败不阻塞启动 */ }
                var sessionId = ++_nextSessionId;
                Sessions[sessionId] = session;
                session.OutputLine += line =>
                    Emit(stdout, "game.output", new { sessionId, line });
                // 退出事件只触发一次；进程可能在订阅前就已退出（参数错误/缺 jar），
                // 用 Interlocked 兜底补发，避免 Dart 侧 exitCode 永远不完成。
                var exitRaised = 0;
                void RaiseExited(int code)
                {
                    if (Interlocked.Exchange(ref exitRaised, 1) != 0) return;
                    Emit(stdout, "game.exited", new { sessionId, code });
                    Sessions.TryRemove(sessionId, out _);
                }
                session.Exited += RaiseExited;
                if (session.HasExited) RaiseExited(session.ExitCode);

                // 记住"最近启动的版本"（版本页/首页的默认项），并刷新实例游玩时间。
                _settings.LastVersion = versionId;
                _settings.Save();
                try
                {
                    new InstanceSettingsStore(_settings.DotMinecraft).TouchPlayed(versionId);
                }
                catch { /* 档案写失败不影响启动 */ }

                return new { sessionId, pid = session.Pid, logFile = session.LogFile };
            }

            default:
                throw new Exception($"未知方法：{method}");
        }
    }
}
