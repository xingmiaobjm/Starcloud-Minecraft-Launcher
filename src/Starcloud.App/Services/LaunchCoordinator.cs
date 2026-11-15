using System.Text.Json;
using Starcloud.App.ViewModels;
using Starcloud.App.Services.Contracts;
using Starcloud.Core.Models;
using Starcloud.Core.Services;

namespace Starcloud.App.Services;

/// <summary>
/// 启动链适配器：账户 → 实例设置 → 文件预检 → 参数/Java → 进程 → 退出观测。
/// 页面只认 ILaunchCoordinator，不再直接摸 Launcher/Preflight/Installer。
/// </summary>
public sealed class LaunchCoordinator(AppServices services) : ILaunchCoordinator
{
    private readonly AppServices _services = services;

    public event Action<LocalVersionItem, int, string>? GameExited;

    public Task<LaunchStarted> LaunchAsync(LocalVersionItem item, string mode, string? uuid,
        IProgress<string> progress, CancellationToken ct) => _services.OnDiskAsync(async () =>
    {
        ct.ThrowIfCancellationRequested();
        if (item.MetadataError is not null) throw new InvalidOperationException(item.MetadataError);

        _services.LaunchAccount.Mode = mode;
        if (uuid is not null) _services.Accounts.SetDefault(uuid);

        progress.Report("正在验证游戏账户…");
        var player = await _services.LaunchAccount.ResolveAsync().ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        var store = AppServices.ReadProfiles(item.RootDirectory);
        var profile = store.Get(item.Id);
        var gameRoot = InstanceLayout.GameRoot(item.RootDirectory, item.Id,
            InstanceLayout.IsIsolated(profile, _services.Settings));
        var effective = InstanceLayout.Resolve(item.RootDirectory, item.Id, profile, _services.Settings,
            MemoryAdvisor.Probe(gameRoot));
        var agent = player.ExternalBase is null ? null : Path.Combine(AppContext.BaseDirectory,
            "Assets", "authlib-injector", "authlib-injector-1.2.8.jar");
        if (agent is not null && !File.Exists(agent))
            throw new FileNotFoundException("外置登录所需的 authlib-injector 组件缺失，请修复安装。", agent);

        var options = new LaunchOptions(item.Id, player.Name, effective.GameRoot, item.RootDirectory,
            effective.MinMem, effective.MaxMem, effective.Java, effective.ExtraJvmArgs,
            _services.Settings.UseBuiltinJvmArgs, player.Credentials, effective.ServerAddress,
            effective.Language, effective.LanguageOverride, effective.WindowW, effective.WindowH,
            effective.Fullscreen, effective.EnvVars, effective.PreCmd, effective.PostCmd,
            AgentJarPath: agent, AgentBase: player.ExternalBase, PlayerSkinUrl: player.SkinUrl);

        progress.Report("正在检查游戏文件…");
        var report = await _services.Preflight.CheckAsync(item.RootDirectory, item.Id, ct).ConfigureAwait(false);
        if (report.MissingParentVersion is { } parent)
            throw new InvalidOperationException($"缺少继承版本 {parent}，请先在下载页安装该版本。");
        if (report.NeedsRepair)
        {
            progress.Report("正在补全游戏文件…");
            var downloadProgress = new Progress<BatchProgress>(p =>
                progress.Report($"正在补全游戏文件… {p.Percentage}%"));
            await _services.Preflight.EnsureReadyAsync(item.RootDirectory, item.Id, report,
                _services.Settings, downloadProgress, ct).ConfigureAwait(false);
        }

        ct.ThrowIfCancellationRequested();
        progress.Report("正在准备 Java 与启动参数…");
        var before = await _services.Launcher.RunPreLaunchAsync(options).ConfigureAwait(false);
        if (before.ExitCode != 0)
            throw new InvalidOperationException(
                $"启动前命令失败，退出码 {before.ExitCode}。请查看启动前命令日志。");
        ct.ThrowIfCancellationRequested();

        GameSession session;
        if (effective.ExtraGameArgs.Count == 0)
        {
            session = await _services.Launcher.LaunchVersionAsync(item.RootDirectory, item.Id, options, ct)
                .ConfigureAwait(false);
        }
        else
        {
            var version = await _services.Installer.LoadVersionAsync(item.RootDirectory, item.Id, ct)
                .ConfigureAwait(false);
            if (version.Arguments is not null)
                version.Arguments.Game.AddRange(effective.ExtraGameArgs.Select(a => new ArgumentItem
                    { Value = JsonSerializer.SerializeToElement(a) }));
            else
                version.MinecraftArguments += " " + string.Join(' ',
                    effective.ExtraGameArgs.Select(a => a.Any(char.IsWhiteSpace) ? '"' + a + '"' : a));
            var command = await _services.Launcher.BuildCommandLineAsync(version, options, ct)
                .ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(effective.GameRoot);
            session = _services.Launcher.Launch(command, effective.GameRoot, item.Id, effective.EnvVars);
        }

        try
        {
            store.TouchPlayed(item.Id);
            _services.Settings.LastVersion = item.Id;
            _services.Settings.LastUsername = LaunchAccountService.PrefixFor(mode) + player.Name;
            _services.Settings.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            progress.Report($"游戏已启动，但启动记录无法保存：{ex.Message}");
        }

        GameSessionGuard.Publish(item.RootDirectory, session.Pid, item.Id, session.StartedAt, session.LogFile);
        var started = new LaunchStarted(session.Pid, session.HasExited);
        _ = ObserveExitAsync(session, item, options);
        return started;
    });

    private async Task ObserveExitAsync(GameSession session, LocalVersionItem item, LaunchOptions options)
    {
        try
        {
            await session.WaitForExitAsync().ConfigureAwait(false);
            var code = session.ExitCode;
            var log = session.LogFile;
            GameSessionGuard.Unpublish(item.RootDirectory, session.Pid);
            try
            {
                await _services.OnDiskAsync(() =>
                {
                    if (code == 0 && session.Uptime.TotalSeconds >= 30)
                        AppServices.ReadProfiles(item.RootDirectory)
                            .AddPlaySeconds(item.Id, (long)session.Uptime.TotalSeconds);
                    _services.Launcher.RunPostLaunch(options);
                }).ConfigureAwait(false);
            }
            finally { GameExited?.Invoke(item, code, log); }
        }
        catch (Exception ex)
        {
            LauncherLog.Write("game", $"游戏退出后的记录处理失败：{ex.Message}");
        }
        finally { session.Dispose(); }
    }
}
