// 内置启动后端 · launch.process：本机进程 + GameLauncher。
//
// 这是桌面的默认后端，也是"启动后端是插件"的第一个实现：
//   Provides = IGameLaunchBackend
//   Requires = host.process ^1.0（由 host.desktop 提供）
// 替换成 PCL/HMCL 语义后端或外部协议后端时，协调器一行都不用改。

using System.Text.Json;
using Starcloud.Launcher.Contracts;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Core.Models;
using Starcloud.Core.Services;

namespace Starcloud.Stellaria.Kernel.Plugins;

public sealed class BuiltinLaunchProcessPlugin : PluginBase
{
    public const string PluginId = "launch.process";

    public static PluginDescriptor Descriptor { get; } = new()
    {
        Id = PluginId,
        Name = "本机进程启动",
        Version = "1.0.0",
        Description = "用 GameLauncher 拼参数并启动 java 子进程（Windows / macOS / Linux）",
        Kind = PluginKind.Engine,
        Activation = PluginActivation.Eager,
        Builtin = true,
        Domains = [PluginDomains.LaunchBackend],
        // 随启动器分发的官方插件：星云创新签名（构建期注入公钥校验）。
        Trust = PluginTrust.Verified,
        Provides = [typeof(IGameLaunchBackend)],
        Depends = LauncherContractsPlugin.DependsOn(),
        Requires = new Dictionary<string, string> { ["host.process"] = "^1.0" },
        Platforms = ["windows", "linux", "macos"],
        Permissions = ["process.spawn", "fs.read:minecraft", "fs.write:minecraft"],
    };

    public override Task InitializeAsync(IPluginContext context, CancellationToken ct = default)
    {
        base.InitializeAsync(context, ct);
        var download = context.Kernel.Get<DownloadService>();
        var java = new JavaService(download, () => JavaService.ResolveProvider(context.Kernel));
        var installer = new InstallerService(download);
        var launcher = new GameLauncher(installer, java);
        context.Services.Add<IGameLaunchBackend>(new ProcessBackend(launcher, installer));
        return Task.CompletedTask;
    }

    private sealed class ProcessBackend(GameLauncher launcher, InstallerService installer) : IGameLaunchBackend
    {
        public string Id => PluginId;
        public string Name => "本机进程（GameLauncher）";
        public IReadOnlyList<string> Capabilities => ["process", "cli"];

        public Task<bool> CanLaunchAsync(LaunchRequest request, CancellationToken ct = default) =>
            Task.FromResult(!string.IsNullOrWhiteSpace(request.VersionId) &&
                            !string.IsNullOrWhiteSpace(request.SharedDir));

        public async Task<IGameSession> LaunchAsync(LaunchRequest request, CancellationToken ct = default)
        {
            var options = LaunchRequestMapper.ToOptions(request);
            GameSession session;
            if (request.ExtraGameArgs is { Count: > 0 } extra)
            {
                var version = await installer.LoadVersionAsync(request.SharedDir, request.VersionId, ct)
                    .ConfigureAwait(false);
                if (version.Arguments is not null)
                    version.Arguments.Game.AddRange(extra.Select(a => new ArgumentItem
                        { Value = JsonSerializer.SerializeToElement(a) }));
                else
                    version.MinecraftArguments += " " + string.Join(' ',
                        extra.Select(a => a.Any(char.IsWhiteSpace) ? '"' + a + '"' : a));
                var command = await launcher.BuildCommandLineAsync(version, options, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                Directory.CreateDirectory(request.GameDir);
                session = launcher.Launch(command, request.GameDir, request.VersionId, request.EnvVars);
            }
            else
            {
                session = await launcher.LaunchVersionAsync(request.SharedDir, request.VersionId, options, ct)
                    .ConfigureAwait(false);
            }

            return new ProcessSession(session);
        }
    }

    /// <summary>把 Core 的 GameSession 适配成后端契约里的 IGameSession。</summary>
    private sealed class ProcessSession : IGameSession
    {
        private readonly GameSession _inner;

        public ProcessSession(GameSession inner)
        {
            _inner = inner;
            _inner.OutputLine += line => OutputLine?.Invoke(line);
            _inner.Exited += code => Exited?.Invoke(code);
        }

        public string Id => _inner.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture);
        public int ProcessId => _inner.Pid;
        public string LogPath => _inner.LogFile;
        public DateTime StartedAt => _inner.StartedAt;
        public GameSessionState State => _inner.HasExited ? GameSessionState.Exited : GameSessionState.Running;
        public int? ExitCode => _inner.HasExited ? _inner.ExitCode : null;
        public bool HasExited => _inner.HasExited;

        public event Action<string>? OutputLine;
        public event Action<int>? Exited;

        public async Task<int> WaitForExitAsync(CancellationToken ct = default)
        {
            await _inner.WaitForExitAsync().ConfigureAwait(false);
            return _inner.ExitCode;
        }
        public void Kill(bool entireTree = true) => _inner.Kill(entireTree);
    }
}
