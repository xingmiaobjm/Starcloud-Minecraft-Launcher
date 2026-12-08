// 红石联机（Redstone Online2）提供方：官方静态内核 hongshic + 公共中继。
//
// 与陶瓦（端口文件 + 本地 HTTP 控制面）不同，红石联机是 **CLI/stdout** 形态：
//   hongshic -t <relay> -p <localGamePort>
// 内核连上官方中继后向 stdout 打印 `endpoint=<host:port>`，把它交给好友，
// 好友在游戏内「多人游戏 → 直接连接」即可进入（无需安装任何东西）。
//
// 官方 API 明确要求「直接运行内核、解析输出，不要自行实现中继协议」。
// 内核在首次使用时从官方源下载，不随本启动器分发（许可尚未最终确定）。

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Starcloud.Core.Services.Multiplayer;

/// <summary>红石联机公共中继（地区名 + 中继地址）。地区名由维护者随手写，不可硬编码。</summary>
public sealed record RedstoneRelay(string Region, string Host)
{
    public override string ToString() => $"{Region} · {Host}";
}

/// <summary>提供方能力自述：让界面隐藏该提供方不支持的操作（如红石联机没有“加入房间”）。</summary>
public interface IMultiplayerProviderFeatures
{
    bool SupportsJoin { get; }
    bool SupportsNodes { get; }
    bool SupportsLogs { get; }
}

/// <summary>红石联机输出/中继解析（纯函数，单测直接覆盖；不依赖进程/网络）。</summary>
public static partial class RedstoneProtocol
{
    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]")]
    private static partial Regex Ansi();

    public static string StripAnsi(string line) => Ansi().Replace(line, "");

    /// <summary>从一行内核输出里取邀请地址（`endpoint=host:port`），没有则 null。</summary>
    public static string? EndpointOf(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var line = StripAnsi(raw);
        var at = line.IndexOf("endpoint=", StringComparison.Ordinal);
        if (at < 0) return null;
        var rest = line[(at + "endpoint=".Length)..].Trim();
        var space = rest.IndexOf(' ');
        var endpoint = space >= 0 ? rest[..space] : rest;
        return endpoint.Length > 0 ? endpoint : null;
    }

    /// <summary>解析官方中继列表；过滤同一张表里的“迁移公告”伪条目。</summary>
    public static IReadOnlyList<RedstoneRelay> ParseRelays(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<RedstoneRelay>();
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return list;
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.String) continue;
            var host = prop.Value.GetString();
            if (string.IsNullOrWhiteSpace(host)) continue;
            var region = prop.Name;
            if (region.Contains("迁移") || region.Contains("更多服务器")) continue;
            list.Add(new RedstoneRelay(region, host!));
        }
        return list;
    }
}

public sealed partial class RedstoneMultiplayerProvider : IMultiplayerProvider, IMultiplayerProviderFeatures
{
    private const string ApiBase = "https://hongshi.site";
    private const long MinCoreBytes = 100 * 1024;

    private readonly DownloadService _download;
    private readonly Func<LauncherSettings> _settings;
    private readonly object _gate = new();
    private readonly List<string> _logs = new();

    private Process? _process;
    private MultiplayerState _state = MultiplayerState.Idle;
    private bool _disposed;

    public RedstoneMultiplayerProvider(DownloadService download, Func<LauncherSettings> settings)
    {
        _download = download;
        _settings = settings;
    }

    public string Id => "redstone";
    public string DisplayName => "红石联机";
    public string Vendor => "Redstone Online2";
    public string? VendorUrl => "https://hongshi.site";
    public string? Description =>
        "官方单文件中继内核：房主把本地局域网世界映射成直连地址，好友在游戏里直接连接即可，无需安装启动器。";

    public bool SupportsJoin => false;
    public bool SupportsNodes => true;
    public bool SupportsLogs => true;

    // ── 路径与平台 ──────────────────────────────────────────────────────

    private static string CoreDir => LauncherPaths.MultiplayerCoreDir("redstone");
    private static string RunDir => LauncherPaths.MultiplayerRunDir("redstone");

    private static string BinaryName =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "hongshic.exe" : "hongshic";

    public static string CoreBinaryPath => Path.Combine(CoreDir, BinaryName);

    private static string PlatformTag()
    {
        var os = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "windows"
            : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "macos"
            : "linux";
        var arch = RuntimeInformation.OSArchitecture switch
        {
            Architecture.X64 => "amd64",
            Architecture.Arm64 => "arm64",
            _ => "amd64",
        };
        return $"{os}-{arch}";
    }

    private static string DownloadUrl()
    {
        var os = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "windows"
            : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "macos"
            : "linux";
        var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "amd64";
        return $"{ApiBase}/api/download/client?platform={os}&arch={arch}";
    }

    // ── 安装 ────────────────────────────────────────────────────────────

    public bool Installed
    {
        get
        {
            try
            {
                return File.Exists(CoreBinaryPath) && new FileInfo(CoreBinaryPath).Length >= MinCoreBytes;
            }
            catch
            {
                return false;
            }
        }
    }

    public string? InstalledVersion
    {
        get
        {
            try
            {
                var file = Path.Combine(CoreDir, "version.txt");
                return File.Exists(file) ? File.ReadAllText(file).Trim() : null;
            }
            catch
            {
                return null;
            }
        }
    }

    public async Task InstallCoreAsync(IProgress<MultiplayerProgress>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(CoreDir);
        var temp = Path.Combine(LauncherPaths.MultiplayerDownloadDir, $"hongshic-{PlatformTag()}.bin");
        Directory.CreateDirectory(LauncherPaths.MultiplayerDownloadDir);

        progress?.Report(new MultiplayerProgress("下载联机内核", 0, null));
        await _download.DownloadFileAsync(DownloadUrl(), temp, ct: ct);
        var info = new FileInfo(temp);
        if (!info.Exists || info.Length < MinCoreBytes)
        {
            throw new InvalidOperationException("联机内核下载不完整，请稍后重试。");
        }

        // 官方错误响应是 JSON/HTML；不能把错误页当二进制安装。
        var head = new byte[4];
        using (var stream = File.OpenRead(temp))
        {
            _ = stream.Read(head, 0, head.Length);
        }
        var looksElf = head[0] == 0x7F && head[1] == 0x45 && head[2] == 0x4C && head[3] == 0x46;
        var looksExe = head[0] == (byte)'M' && head[1] == (byte)'Z';
        if (!looksElf && !looksExe)
        {
            throw new InvalidOperationException("内核下载返回的不是可执行文件，可能被限流或源站异常。");
        }

        progress?.Report(new MultiplayerProgress("安装联机内核", 0, null));
        StopProcess();
        if (File.Exists(CoreBinaryPath))
        {
            File.Delete(CoreBinaryPath);
        }
        File.Move(temp, CoreBinaryPath, overwrite: true);
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            try
            {
                File.SetUnixFileMode(CoreBinaryPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
            catch
            {
                // 某些文件系统不支持 chmod；核心仍可通过启动器运行
            }
        }

        var version = await TryReadVersionAsync(ct);
        if (!string.IsNullOrWhiteSpace(version))
        {
            await File.WriteAllTextAsync(Path.Combine(CoreDir, "version.txt"), version, ct);
        }
        LauncherLog.Write("multiplayer", $"红石联机内核安装完成（{info.Length} 字节，{version ?? "版本未知"}）");
        progress?.Report(new MultiplayerProgress("安装完成", 0, null));
    }

    private async Task<string?> TryReadVersionAsync(CancellationToken ct)
    {
        try
        {
            using var probe = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = CoreBinaryPath,
                    ArgumentList = { "-v" },
                    WorkingDirectory = CoreDir,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                }
            };
            probe.Start();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var text = (await probe.StandardOutput.ReadToEndAsync(timeout.Token)).Trim();
            await probe.WaitForExitAsync(timeout.Token);
            var match = Regex.Match(text, @"version\s+(\S+)", RegexOptions.IgnoreCase);
            return match.Success ? match.Groups[1].Value : (text.Length > 0 ? text : null);
        }
        catch
        {
            return null;
        }
    }

    // ── 中继列表 ────────────────────────────────────────────────────────

    private static readonly HttpClient RelayHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(12),
    };

    /// <summary>拉公共中继；官方会在同一张表里塞公告（如“更多服务器已迁移至…”），过滤掉。</summary>
    public async Task<IReadOnlyList<RedstoneRelay>> FetchRelaysAsync(CancellationToken ct)
    {
        var text = await RelayHttp.GetStringAsync($"{ApiBase}/api/server/list", ct);
        return RedstoneProtocol.ParseRelays(text);
    }

    public async Task<IReadOnlyList<string>> FetchNodesAsync(string region, CancellationToken ct)
    {
        var relays = await FetchRelaysAsync(ct);
        return relays.Select(r => r.Host).ToArray();
    }

    // ── 会话 ────────────────────────────────────────────────────────────

    public bool SessionRunning
    {
        get
        {
            lock (_gate)
            {
                return _process is { HasExited: false };
            }
        }
    }

    public Task<bool> EnsureSessionAsync(CancellationToken ct) => Task.FromResult(Installed);

    public Task<bool> ProbeSessionAsync(CancellationToken ct) => Task.FromResult(SessionRunning);

    public Task<MultiplayerState> FetchStateAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (_process is not { HasExited: false })
            {
                throw new MultiplayerCoreNotReadyException("联机内核尚未启动。");
            }
            return Task.FromResult(_state);
        }
    }

    public async Task HostAsync(string? player, IReadOnlyList<string> nodes, CancellationToken ct)
    {
        if (!Installed)
        {
            throw new MultiplayerCoreNotReadyException("请先下载红石联机内核。");
        }

        var relay = nodes.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(relay))
        {
            var relays = await FetchRelaysAsync(ct);
            relay = relays.FirstOrDefault()?.Host;
        }
        if (string.IsNullOrWhiteSpace(relay))
        {
            throw new InvalidOperationException("官方当前没有可用中继，请稍后再试。");
        }

        var port = _settings().MultiplayerHostPort;
        if (port is <= 0 or > 65535)
        {
            throw new InvalidOperationException("本地游戏端口无效（1-65535）。");
        }

        StopProcess();
        Directory.CreateDirectory(RunDir);

        var psi = new ProcessStartInfo
        {
            FileName = CoreBinaryPath,
            WorkingDirectory = RunDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-t");
        psi.ArgumentList.Add(relay);
        psi.ArgumentList.Add("-p");
        psi.ArgumentList.Add(port.ToString(CultureInfo.InvariantCulture));

        lock (_gate)
        {
            _logs.Clear();
            _state = new MultiplayerState(MultiplayerPhase.HostStarting);
        }
        LauncherLog.Write("multiplayer", $"红石联机启动隧道：-t {relay} -p {port}");

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => OnCoreLine(e.Data, isError: false);
        process.ErrorDataReceived += (_, e) => OnCoreLine(e.Data, isError: true);
        process.Exited += (_, _) =>
        {
            lock (_gate)
            {
                if (_state.Phase is MultiplayerPhase.HostReady or MultiplayerPhase.HostStarting &&
                    !_disposed)
                {
                    _state = new MultiplayerState(MultiplayerPhase.Failed, ErrorKind: "core-exited",
                        Error: $"联机内核已退出（code {SafeExitCode(process)}）。");
                }
            }
        };

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        lock (_gate)
        {
            _process = process;
        }

        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_state.Phase == MultiplayerPhase.HostReady)
                {
                    return;
                }
            }
            if (process.HasExited)
            {
                throw new InvalidOperationException(
                    $"联机内核启动失败（退出码 {process.ExitCode}）。{TailLogs()}");
            }
            await Task.Delay(150, ct);
        }
        throw new TimeoutException($"等待联机地址超时。{TailLogs()}");
    }

    public Task JoinAsync(string room, string? player, IReadOnlyList<string> nodes, CancellationToken ct) =>
        throw new NotSupportedException("红石联机是房主直连模式：把邀请地址发给好友，好友在游戏内「多人游戏 → 直接连接」进入。");

    public Task IdleAsync(CancellationToken ct)
    {
        // 红石内核没有“回空闲但保留隧道”的控制面；回空闲等价于结束本启动器拉起的隧道。
        return StopSessionAsync(ct);
    }

    public Task StopSessionAsync(CancellationToken ct)
    {
        StopProcess();
        lock (_gate)
        {
            _state = MultiplayerState.Idle;
        }
        return Task.CompletedTask;
    }

    public Task EmergencyStopAsync(CancellationToken ct) => StopSessionAsync(ct);

    public Task<string> FetchLogsAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            return Task.FromResult(string.Join(Environment.NewLine, _logs.TakeLast(200)));
        }
    }

    // ── 内部 ────────────────────────────────────────────────────────────

    private void OnCoreLine(string? raw, bool isError)
    {
        if (string.IsNullOrWhiteSpace(raw)) return;
        var line = RedstoneProtocol.StripAnsi(raw);
        var endpoint = RedstoneProtocol.EndpointOf(line);
        lock (_gate)
        {
            _logs.Add((isError ? "[err] " : "") + line);
            if (_logs.Count > 400) _logs.RemoveRange(0, _logs.Count - 400);
            if (endpoint is not null && _state.Phase != MultiplayerPhase.HostReady)
            {
                _state = new MultiplayerState(MultiplayerPhase.HostReady, Address: endpoint);
                LauncherLog.Write("multiplayer", $"红石联机隧道已建立：{endpoint}");
            }
        }
    }

    private static int SafeExitCode(Process p)
    {
        try { return p.ExitCode; } catch { return -1; }
    }

    private string TailLogs()
    {
        lock (_gate)
        {
            return _logs.Count == 0 ? "" : "最近输出：" + string.Join(" / ", _logs.TakeLast(3));
        }
    }

    private void StopProcess()
    {
        Process? process;
        lock (_gate)
        {
            process = _process;
            _process = null;
        }
        if (process is null) return;
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }
        }
        catch
        {
            // 已退出/无权限：忽略，状态机仍回到空闲
        }
        finally
        {
            process.Dispose();
        }
    }

    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]")]
    private static partial Regex AnsiRegex();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopProcess();
    }
}
