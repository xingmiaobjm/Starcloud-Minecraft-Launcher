using System.Text.Json;
using Starcloud.App.ViewModels;
using Starcloud.App.Services.Contracts;
using Starcloud.Launcher.Contracts;
using Starcloud.Stellaria.Kernel.Contracts;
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

        // 渲染后端：内核插件提供（服务与后端 → game.renderer）。选中的后端在这里并入
        // JVM 参数与环境变量；未选择提供者时保持实例/全局设置原样。
        var extraJvmArgs = effective.ExtraJvmArgs is { } existingArgs
            ? new List<string>(existingArgs)
            : new List<string>();
        IReadOnlyDictionary<string, string> envVars =
            effective.EnvVars ?? new Dictionary<string, string>(StringComparer.Ordinal);
        if (_services.Kernel is { } renderKernel
            && await renderKernel.TryGetAsync<IRenderBackend>(ct: ct).ConfigureAwait(false) is { } renderer
            && renderer.Supports(item.Id))
        {
            var renderContext = new RenderContext(
                ComponentsRoot: Path.Combine(AppContext.BaseDirectory, "components"),
                Exists: File.Exists);
            if (renderer.BuildJvmArguments(renderContext) is { Count: > 0 } rendererArgs)
                extraJvmArgs.AddRange(rendererArgs);
            var rendererEnv = renderer.BuildEnvironment(renderContext);
            if (rendererEnv.Count > 0)
            {
                var mergedEnv = new Dictionary<string, string>(envVars, StringComparer.Ordinal);
                foreach (var (key, value) in rendererEnv) mergedEnv[key] = value;
                envVars = mergedEnv;
            }
        }

        var options = new LaunchOptions(item.Id, player.Name, effective.GameRoot, item.RootDirectory,
            effective.MinMem, effective.MaxMem, effective.Java, extraJvmArgs,
            _services.Settings.UseBuiltinJvmArgs, player.Credentials, effective.ServerAddress,
            effective.Language, effective.LanguageOverride, effective.WindowW, effective.WindowH,
            effective.Fullscreen, envVars, effective.PreCmd, effective.PostCmd,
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

        // 启动后端：内核插件提供（默认 launch.process；将来 PCL/HMCL 后端顶替它）。
        var request = new LaunchRequest(
            VersionId: item.Id,
            SharedDir: item.RootDirectory,
            GameDir: effective.GameRoot,
            PlayerName: player.Name,
            Credentials: player.Credentials,
            MinMemoryMb: effective.MinMem,
            MaxMemoryMb: effective.MaxMem,
            JavaExecutable: effective.Java,
            ExtraJvmArgs: extraJvmArgs,
            ExtraGameArgs: effective.ExtraGameArgs,
            EnvVars: envVars,
            UseBuiltinJvmArgs: _services.Settings.UseBuiltinJvmArgs,
            Language: effective.Language,
            LanguageOverride: effective.LanguageOverride,
            WindowWidth: effective.WindowW,
            WindowHeight: effective.WindowH,
            Fullscreen: effective.Fullscreen,
            ServerAddress: effective.ServerAddress,
            AgentJarPath: agent,
            AgentBase: player.ExternalBase,
            PlayerSkinUrl: player.SkinUrl,
            PreLaunchCommand: effective.PreCmd,
            PostLaunchCommand: effective.PostCmd);

        IGameSession session;
        // TryGetAsync 会在「服务与后端」选了提供者时懒激活它（重启后端无需改代码）。
        if (_services.Kernel is { } kernel
            && await kernel.TryGetAsync<IGameLaunchBackend>(ct: ct).ConfigureAwait(false) is { } backend
            && await backend.CanLaunchAsync(request, ct).ConfigureAwait(false))
        {
            progress.Report("正在调用启动后端…");
            session = await backend.LaunchAsync(request, ct).ConfigureAwait(false);
        }
        else
        {
            // 兜底：内核未接入启动后端时仍走本机进程（与改造前逐字节一致）。
            progress.Report("正在启动游戏进程…");
            session = await LaunchDirectAsync(item, effective, options, ct).ConfigureAwait(false);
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

        GameSessionGuard.Publish(item.RootDirectory, session.ProcessId, item.Id, session.StartedAt, session.LogPath);
        var started = new LaunchStarted(session.ProcessId, session.HasExited);
        _ = ObserveExitAsync(session, item, options);
        return started;
    });

    /// <summary>内核未提供启动后端时的兜底：本机进程（与改造前同一段逻辑）。</summary>
    private async Task<IGameSession> LaunchDirectAsync(LocalVersionItem item,
        EffectiveLaunch effective, LaunchOptions options, CancellationToken ct)
    {
        if (effective.ExtraGameArgs.Count == 0)
        {
            var session = await _services.Launcher.LaunchVersionAsync(item.RootDirectory, item.Id, options, ct)
                .ConfigureAwait(false);
            return new AppGameSession(session);
        }

        var version = await _services.Installer.LoadVersionAsync(item.RootDirectory, item.Id, ct).ConfigureAwait(false);
        if (version.Arguments is not null)
            version.Arguments.Game.AddRange(effective.ExtraGameArgs.Select(a => new ArgumentItem
                { Value = JsonSerializer.SerializeToElement(a) }));
        else
            version.MinecraftArguments += " " + string.Join(' ',
                effective.ExtraGameArgs.Select(a => a.Any(char.IsWhiteSpace) ? '"' + a + '"' : a));
        var command = await _services.Launcher.BuildCommandLineAsync(version, options, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(effective.GameRoot);
        return new AppGameSession(_services.Launcher.Launch(command, effective.GameRoot, item.Id, effective.EnvVars));
    }

    /// <summary>把 Core 的 GameSession 适配成后端契约的 IGameSession（兜底路径用）。</summary>
    private sealed class AppGameSession(GameSession inner) : IGameSession
    {
        public string Id => inner.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture);
        public int ProcessId => inner.Pid;
        public string LogPath => inner.LogFile;
        public DateTime StartedAt => inner.StartedAt;
        public GameSessionState State => inner.HasExited ? GameSessionState.Exited : GameSessionState.Running;
        public int? ExitCode => inner.HasExited ? inner.ExitCode : null;
        public bool HasExited => inner.HasExited;

        public event Action<string>? OutputLine { add => inner.OutputLine += value; remove => inner.OutputLine -= value; }
        public event Action<int>? Exited { add => inner.Exited += value; remove => inner.Exited -= value; }

        public async Task<int> WaitForExitAsync(CancellationToken ct = default)
        {
            await inner.WaitForExitAsync().ConfigureAwait(false);
            return inner.ExitCode;
        }

        public void Kill(bool entireTree = true) => inner.Kill(entireTree);
    }

    private async Task ObserveExitAsync(IGameSession session, LocalVersionItem item, LaunchOptions options)
    {
        try
        {
            await session.WaitForExitAsync().ConfigureAwait(false);
            var code = session.ExitCode ?? -1;
            var log = session.LogPath;
            GameSessionGuard.Unpublish(item.RootDirectory, session.ProcessId);
            try
            {
                await _services.OnDiskAsync(() =>
                {
                    var uptime = (DateTime.UtcNow - session.StartedAt).TotalSeconds;
                    if (code == 0 && uptime >= 30)
                        AppServices.ReadProfiles(item.RootDirectory)
                            .AddPlaySeconds(item.Id, (long)uptime);
                    _services.Launcher.RunPostLaunch(options);
                }).ConfigureAwait(false);
            }
            finally { GameExited?.Invoke(item, code, log); }
        }
        catch (Exception ex)
        {
            LauncherLog.Write("game", $"游戏退出后的记录处理失败：{ex.Message}");
        }
        finally { (session as IDisposable)?.Dispose(); }
    }
}
