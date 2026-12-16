// 边车启动后端 · launch.sidecar：把「拼参数 + 拉起游戏 + 观测日志/退出」
// 交给插件分发的边车进程（HMCL 核心 / 测试桩），宿主通过 starcloud.launch.v1 协议驱动。
//
// 选择机制：LauncherSettings.LaunchSidecarId 指向插件 manifest 的 contributes.sidecar.id；
// 为空时插件不注册这个后端（见 BuiltinSidecarLaunchPlugin），完全不影响默认 launch.process。

using System.Globalization;
using System.Text;
using Starcloud.Core.Plugins;
using Starcloud.Stellaria.Kernel.Contracts;

namespace Starcloud.Core.Services.Launch;

public sealed class SidecarLaunchBackend : IGameLaunchBackend
{
    public const string BackendId = "launch.sidecar";

    /// <summary>边车 jar（HMCL 核心）自身运行需要的 Java 主版本：HMCL 要求 Java 17+</summary>
    private const int SidecarJarJavaMajor = 17;

    private readonly Func<LauncherSettings> _settings;
    private readonly SidecarRegistry _registry;
    private readonly Func<int, CancellationToken, Task<string>> _ensureJava;
    private readonly Func<LaunchRequest, CancellationToken, Task<int>> _requiredGameJava;
    private readonly string _launcherVersion;
    private readonly string? _logDirectory;

    public SidecarLaunchBackend(
        Func<LauncherSettings> settings,
        SidecarRegistry registry,
        Func<int, CancellationToken, Task<string>> ensureJava,
        Func<LaunchRequest, CancellationToken, Task<int>> requiredGameJava,
        string launcherVersion,
        string? logDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(ensureJava);
        ArgumentNullException.ThrowIfNull(requiredGameJava);
        _settings = settings;
        _registry = registry;
        _ensureJava = ensureJava;
        _requiredGameJava = requiredGameJava;
        _launcherVersion = launcherVersion;
        _logDirectory = logDirectory;
    }

    public string Id => BackendId;
    public string Name => "边车协议（插件启动核心）";
    public IReadOnlyList<string> Capabilities => ["sidecar", "jsonrpc", "plugin"];

    public Task<bool> CanLaunchAsync(LaunchRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.VersionId) || string.IsNullOrWhiteSpace(request.SharedDir))
            return Task.FromResult(false);
        var descriptor = _registry.Find(_settings().LaunchSidecarId);
        return Task.FromResult(descriptor is not null && (!descriptor.RequiresJava || _ensureJava is not null));
    }

    public async Task<IGameSession> LaunchAsync(LaunchRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var settings = _settings();
        var descriptor = _registry.Find(settings.LaunchSidecarId)
            ?? throw new SidecarException(
                $"未找到边车启动后端：{settings.LaunchSidecarId}（请确认包含 contributes.sidecar 的插件已安装并启用）");

        string executable;
        IReadOnlyList<string> args;
        if (descriptor.RequiresJava)
        {
            string javaForSidecar;
            try { javaForSidecar = await _ensureJava(SidecarJarJavaMajor, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new SidecarException(
                    $"边车 {descriptor.Name} 是 jar，但准备 Java {SidecarJarJavaMajor} 运行时失败：{ex.Message}", inner: ex);
            }
            if (string.IsNullOrWhiteSpace(javaForSidecar))
                throw new SidecarException($"边车 {descriptor.Name} 是 jar，但没有可用的 Java {SidecarJarJavaMajor} 运行时");
            (executable, args) = SidecarRegistry.ResolveCommand(descriptor, javaForSidecar);
        }
        else
        {
            (executable, args) = SidecarRegistry.ResolveCommand(descriptor, null);
        }

        // manifest 的 args 之后追加用户在设置页填的额外参数（每行一项）
        var extraSidecarArgs = settings.LaunchSidecarArgs ?? [];
        var launchArgs = args.Concat(extraSidecarArgs).ToArray();

        var client = SidecarClient.Start(executable, launchArgs, descriptor.PluginDirectory);
        try
        {
            try
            {
                await client.HandshakeAsync(_launcherVersion, ct).ConfigureAwait(false);
            }
            catch (SidecarException ex) when (ex.Code == SidecarProtocol.ErrorCodes.HandshakeFailed)
            {
                throw new SidecarException(
                    $"边车与当前启动器版本不兼容：{ex.Message}", ex.Code, ex.StderrTail, ex);
            }

            var requiredJava = await _requiredGameJava(request, ct).ConfigureAwait(false);
            var gameJava = request.JavaExecutable;
            if (string.IsNullOrWhiteSpace(gameJava))
            {
                // 先问边车自备的运行时；边车不提供（返回 null）再回退宿主 Java 运行时提供者
                var fromSidecar = await client.EnsureRuntimeAsync(
                    requiredJava, PlatformInfo.AdoptiumOs, PlatformInfo.AdoptiumArch, ct).ConfigureAwait(false);
                gameJava = !string.IsNullOrWhiteSpace(fromSidecar)
                    ? fromSidecar
                    : await _ensureJava(requiredJava, ct).ConfigureAwait(false);
            }

            var compatEnv = MacLwjgl2Compat.Apply(request.VersionId, request.EnvVars);
            compatEnv = LinuxWaylandCompat.Apply(compatEnv);
            compatEnv = LinuxVmwareCompat.Apply(request.VersionId, compatEnv);
            var parameters = BuildStartParameters(
                request with { EnvVars = compatEnv },
                gameJava);
            var sessionId = await client.StartAsync(parameters, ct).ConfigureAwait(false);
            return new SidecarSession(client, sessionId, descriptor.Name, _logDirectory ?? LauncherPaths.GameLogsDir);
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static Dictionary<string, object?> BuildStartParameters(LaunchRequest request, string? javaExecutable) => new()
    {
        ["versionId"] = request.VersionId,
        ["sharedDir"] = request.SharedDir,
        ["gameDir"] = request.GameDir,
        ["playerName"] = request.PlayerName,
        ["credentials"] = new Dictionary<string, object?>
        {
            ["uuid"] = request.Credentials.Uuid,
            ["accessToken"] = request.Credentials.AccessToken,
            ["userType"] = request.Credentials.UserType,
            ["xuid"] = request.Credentials.Xuid,
        },
        ["minMemoryMb"] = request.MinMemoryMb,
        ["maxMemoryMb"] = request.MaxMemoryMb,
        ["javaExecutable"] = javaExecutable,
        ["extraJvmArgs"] = request.ExtraJvmArgs ?? [],
        ["extraGameArgs"] = request.ExtraGameArgs ?? [],
        ["env"] = request.EnvVars ?? new Dictionary<string, string>(),
        ["useBuiltinJvmArgs"] = request.UseBuiltinJvmArgs,
        ["language"] = request.LanguageOverride ?? request.Language,
        ["windowWidth"] = request.WindowWidth,
        ["windowHeight"] = request.WindowHeight,
        ["fullscreen"] = request.Fullscreen,
        ["serverAddress"] = request.ServerAddress,
    };
}

/// <summary>一个由边车托管的游戏会话：日志来自边车 log 通知，退出来自 exit 通知或边车退出</summary>
public sealed class SidecarSession : IGameSession
{
    private readonly SidecarClient _client;
    private readonly string _sessionId;
    private readonly string _logPath;
    private readonly int _processId;
    private readonly object _logGate = new();
    private StreamWriter? _log;
    private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _exited;
    private int _exitCode;

    public SidecarSession(SidecarClient client, string sessionId, string sidecarName, string logDirectory)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
        _sessionId = sessionId;
        _processId = client.ProcessId;
        StartedAt = DateTime.Now;

        Directory.CreateDirectory(logDirectory);
        _logPath = Path.Combine(logDirectory,
            $"sidecar-{StartedAt:yyyyMMdd-HHmmss}-{SanitizeLogName(sessionId)}.log");
        try { _log = new StreamWriter(_logPath, append: false, new UTF8Encoding(false)) { AutoFlush = true }; }
        catch (Exception ex) { LauncherLog.Write("sidecar", $"无法创建边车会话日志 {_logPath}：{ex.Message}"); }

        WriteLog($"# {sidecarName} 会话 {sessionId}（边车 PID {client.ProcessId}）");
        _client.Log += OnLog;
        _client.Exit += OnExit;
    }

    public string Id => _sessionId;
    public int ProcessId => _processId;
    public string LogPath => _logPath;
    public DateTime StartedAt { get; }
    public GameSessionState State => HasExited ? GameSessionState.Exited : GameSessionState.Running;
    public int? ExitCode => HasExited ? _exitCode : null;
    public bool HasExited => Volatile.Read(ref _exited) != 0;

    public event Action<string>? OutputLine;
    public event Action<int>? Exited;

    public async Task<int> WaitForExitAsync(CancellationToken ct = default) =>
        await _exit.Task.WaitAsync(ct).ConfigureAwait(false);

    public void Kill(bool entireTree = true)
    {
        if (HasExited) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await _client.KillSessionAsync(_sessionId, CancellationToken.None).ConfigureAwait(false);
                try
                {
                    await _exit.Task.WaitAsync(SidecarTimeouts.Kill).ConfigureAwait(false);
                    return;
                }
                catch (TimeoutException) { /* launch.kill 后会话没退出：落到强制杀边车 */ }
            }
            catch (Exception ex)
            {
                LauncherLog.Write("sidecar", $"边车 launch.kill 失败，强制终止边车进程：{ex.Message}");
            }

            _client.KillProcessTree(entireTree);
            Complete(-1);
        });
    }

    private void OnLog(SidecarLogNotice notice)
    {
        if (notice.SessionId is { Length: > 0 } id &&
            !string.Equals(id, _sessionId, StringComparison.Ordinal)) return;
        WriteLog(notice.Line);
        try { OutputLine?.Invoke(notice.Line); }
        catch (Exception ex) { LauncherLog.Write("sidecar", $"会话日志订阅者异常：{ex.Message}"); }
    }

    private void OnExit(SidecarExitNotice notice)
    {
        if (notice.SessionId is { Length: > 0 } id &&
            !string.Equals(id, _sessionId, StringComparison.Ordinal)) return;
        Complete(notice.Code);
    }

    private void Complete(int code)
    {
        if (Interlocked.Exchange(ref _exited, 1) != 0) return;
        _exitCode = code;
        WriteLog($"# 会话结束，退出码 {code}");
        _client.Log -= OnLog;
        _client.Exit -= OnExit;
        lock (_logGate)
        {
            _log?.Dispose();
            _log = null;
        }
        try { Exited?.Invoke(code); }
        catch (Exception ex) { LauncherLog.Write("sidecar", $"会话退出订阅者异常：{ex.Message}"); }
        _exit.TrySetResult(code);

        // 单会话后端：会话结束就关闭边车进程，避免残留
        _ = CloseClientAsync();
    }

    private async Task CloseClientAsync()
    {
        try { await _client.DisposeAsync().ConfigureAwait(false); }
        catch (Exception ex) { LauncherLog.Write("sidecar", $"关闭边车失败：{ex.Message}"); }
    }

    private void WriteLog(string line)
    {
        lock (_logGate)
        {
            try { _log?.WriteLine(line); }
            catch (Exception ex) { LauncherLog.Write("sidecar", $"写入边车会话日志失败：{ex.Message}"); }
        }
    }

    private static string SanitizeLogName(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
            builder.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_');
        return builder.ToString();
    }
}
