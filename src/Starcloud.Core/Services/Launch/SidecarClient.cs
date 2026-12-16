// 边车进程客户端：spawn + 行协议 JSON-RPC + 通知分发 + 超时/诊断尾巴。
//
// 与具体边车（HMCL 核心 / 测试桩）无关：所有方法名与参数约定见 SidecarProtocol。

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Starcloud.Core.Services;

namespace Starcloud.Core.Services.Launch;

public sealed class SidecarClient : IAsyncDisposable
{
    private readonly Process _process;
    private readonly StreamWriter _stdin;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly ConcurrentQueue<string> _stderr = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _stdoutClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _stderrClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _nextId;
    private int _exitCode;
    private int _disposed;

    private SidecarClient(Process process)
    {
        _process = process;
        _stdin = process.StandardInput;
        _stdin.AutoFlush = false;
        _ = Task.Run(ReadStdoutAsync);
        _ = Task.Run(ReadStderrAsync);
        _ = Task.Run(WatchExitAsync);
    }

    /// <summary>边车发来的日志通知（对应游戏 stdout/stderr 行）</summary>
    public event Action<SidecarLogNotice>? Log;

    /// <summary>边车发来的退出通知（或边车进程本身退出）</summary>
    public event Action<SidecarExitNotice>? Exit;

    public int ProcessId => _process.Id;
    public bool HasExited => _exit.Task.IsCompleted;
    public int ExitCode => _exitCode;

    /// <summary>最近 N 行 stderr：边车崩溃/协议不兼容时作为错误消息的诊断尾巴</summary>
    public string StderrTail
    {
        get
        {
            var lines = _stderr.ToArray();
            return string.Join(Environment.NewLine, lines.Skip(Math.Max(0, lines.Length - SidecarProtocol.StderrTailLines)));
        }
    }

    public static SidecarClient Start(string executable, IReadOnlyList<string> args, string workingDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        ArgumentNullException.ThrowIfNull(args);
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        foreach (var arg in args) startInfo.ArgumentList.Add(arg);

        Process? process;
        try { process = Process.Start(startInfo); }
        catch (Exception ex)
        {
            throw new SidecarException($"无法启动边车进程 {executable}：{ex.Message}", inner: ex);
        }
        if (process is null)
            throw new SidecarException($"无法启动边车进程 {executable}");
        return new SidecarClient(process);
    }

    /// <summary>发一条 JSON-RPC 请求并等待响应；超时/进程退出都会抛 <see cref="SidecarException"/></summary>
    public async Task<JsonElement> RequestAsync(
        string method, object? parameters = null, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        if (HasExited)
            throw new SidecarException($"边车进程已退出（退出码 {_exitCode}），无法执行 {method}", stderrTail: StderrTail);

        var id = Interlocked.Increment(ref _nextId);
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;

        var payload = new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
        };
        if (parameters is not null) payload["params"] = parameters;

        try
        {
            await SendLineAsync(JsonSerializer.Serialize(payload), ct).ConfigureAwait(false);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout ?? SidecarTimeouts.Default);
            try
            {
                return await completion.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new SidecarException(
                    $"边车请求 {method} 超时（{(timeout ?? SidecarTimeouts.Default).TotalSeconds:0.#}s）",
                    stderrTail: StderrTail);
            }
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    public async Task<SidecarHandshake> HandshakeAsync(string launcherVersion, CancellationToken ct = default)
    {
        var result = await RequestAsync(
            SidecarProtocol.Methods.Handshake,
            new { protocol = SidecarProtocol.Version, launcher = "Starcloud", version = launcherVersion },
            SidecarTimeouts.Handshake,
            ct).ConfigureAwait(false);

        var protocol = SidecarJson.String(result, "protocol");
        if (!string.Equals(protocol, SidecarProtocol.Version, StringComparison.Ordinal))
            throw new SidecarException(
                $"边车协议不兼容：期望 {SidecarProtocol.Version}，边车声明 {protocol ?? "(未声明)"}",
                SidecarProtocol.ErrorCodes.HandshakeFailed,
                StderrTail);

        var capabilities = result.ValueKind == JsonValueKind.Object &&
                           result.TryGetProperty("capabilities", out var caps) &&
                           caps.ValueKind == JsonValueKind.Array
            ? caps.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.String)
                .Select(e => e.GetString()!)
                .ToArray()
            : [];

        return new SidecarHandshake(
            protocol!,
            SidecarJson.String(result, "name") ?? "sidecar",
            SidecarJson.String(result, "version"),
            capabilities);
    }

    /// <summary>问边车要一个指定大版本的 Java 可执行文件；边车不需要/没提供时返回 null</summary>
    public async Task<string?> EnsureRuntimeAsync(int major, string os, string arch, CancellationToken ct = default)
    {
        var result = await RequestAsync(
            SidecarProtocol.Methods.RuntimeEnsure,
            new { major, os, arch },
            SidecarTimeouts.RuntimeEnsure,
            ct).ConfigureAwait(false);
        return SidecarJson.String(result, "executable");
    }

    public Task<JsonElement> PlanAsync(IReadOnlyDictionary<string, object?> parameters, CancellationToken ct = default) =>
        RequestAsync(SidecarProtocol.Methods.LaunchPlan, parameters, SidecarTimeouts.Plan, ct);

    public async Task<string> StartAsync(IReadOnlyDictionary<string, object?> parameters, CancellationToken ct = default)
    {
        var result = await RequestAsync(
            SidecarProtocol.Methods.LaunchStart, parameters, SidecarTimeouts.Start, ct).ConfigureAwait(false);
        var sessionId = SidecarJson.String(result, "sessionId");
        if (string.IsNullOrWhiteSpace(sessionId))
            throw new SidecarException("边车 launch.start 未返回 sessionId");
        return sessionId;
    }

    public Task KillSessionAsync(string sessionId, CancellationToken ct = default) =>
        RequestAsync(SidecarProtocol.Methods.LaunchKill, new { sessionId }, SidecarTimeouts.Kill, ct);

    public Task<int> WaitForExitAsync(CancellationToken ct = default) => _exit.Task.WaitAsync(ct);

    /// <summary>强制终止边车进程（整棵进程树，含它拉起的游戏进程）；失败只记日志</summary>
    public void KillProcessTree(bool entireTree = true)
    {
        if (HasExited) return;
        try { _process.Kill(entireProcessTree: entireTree); }
        catch (Exception ex) { LauncherLog.Write("sidecar", $"强制终止边车进程失败：{ex.Message}"); }
    }

    /// <summary>尽力优雅关闭：shutdown → 等 3s → 杀进程树；任何关闭失败只记日志，不抛</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try
        {
            if (!HasExited)
            {
                try
                {
                    await RequestAsync(SidecarProtocol.Methods.Shutdown, null, SidecarTimeouts.Shutdown, CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    LauncherLog.Write("sidecar", $"边车 shutdown 失败（继续强制结束）：{ex.Message}");
                }

                try
                {
                    await _exit.Task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    try { _process.Kill(entireProcessTree: true); }
                    catch (Exception ex) { LauncherLog.Write("sidecar", $"终止边车进程失败：{ex.Message}"); }
                }
            }
        }
        finally
        {
            foreach (var (_, pending) in _pending)
                pending.TrySetException(new SidecarException("边车客户端已关闭"));
            _pending.Clear();
            try { _stdin.Dispose(); } catch (Exception ex) { LauncherLog.Write("sidecar", $"释放边车 stdin 失败：{ex.Message}"); }
            _process.Dispose();
            _writeGate.Dispose();
        }
    }

    private async Task SendLineAsync(string line, CancellationToken ct)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (HasExited)
                throw new SidecarException($"边车进程已退出（退出码 {_exitCode}）", stderrTail: StderrTail);
            await _stdin.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
            await _stdin.FlushAsync(ct).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            throw new SidecarException($"写入边车失败：{ex.Message}", inner: ex, stderrTail: StderrTail);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task ReadStdoutAsync()
    {
        try
        {
            while (await _process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    using var document = JsonDocument.Parse(line);
                    Dispatch(document.RootElement);
                }
                catch (JsonException ex)
                {
                    LauncherLog.Write("sidecar", $"忽略无法解析的边车输出（{ex.Message}）：{line}");
                }
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Write("sidecar", $"读取边车 stdout 失败：{ex.Message}");
        }
        finally
        {
            _stdoutClosed.TrySetResult();
        }
    }

    private async Task ReadStderrAsync()
    {
        try
        {
            while (await _process.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                _stderr.Enqueue(line);
                while (_stderr.Count > SidecarProtocol.StderrTailLines * 5 && _stderr.TryDequeue(out _))
                {
                    // 只保留有限窗口，防止边车刷 stderr 吃内存
                }
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Write("sidecar", $"读取边车 stderr 失败：{ex.Message}");
        }
        finally
        {
            _stderrClosed.TrySetResult();
        }
    }

    private async Task WatchExitAsync()
    {
        int code;
        try { await _process.WaitForExitAsync().ConfigureAwait(false); code = _process.ExitCode; }
        catch (Exception ex)
        {
            LauncherLog.Write("sidecar", $"等待边车进程退出失败：{ex.Message}");
            code = -1;
        }

        // 等 stdout 把最后几行（含 exit 通知）读完，再判定进程退出；顺带给 stderr 一个收尾窗口，
        // 这样进程崩溃时报错里的诊断尾巴才完整。
        await Task.WhenAny(_stdoutClosed.Task, Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(false);
        await Task.WhenAny(_stderrClosed.Task, Task.Delay(TimeSpan.FromMilliseconds(250))).ConfigureAwait(false);
        _exitCode = code;
        _exit.TrySetResult(code);

        var failure = new SidecarException($"边车进程已退出（退出码 {code}）", stderrTail: StderrTail);
        foreach (var (_, pending) in _pending)
            pending.TrySetException(failure);

        try { Exit?.Invoke(new SidecarExitNotice(null, code)); }
        catch (Exception ex) { LauncherLog.Write("sidecar", $"边车退出事件处理失败：{ex.Message}"); }
    }

    private void Dispatch(JsonElement document)
    {
        if (document.ValueKind != JsonValueKind.Object) return;

        if (document.TryGetProperty("id", out var idElement) && idElement.TryGetInt64(out var id) &&
            (document.TryGetProperty("result", out _) || document.TryGetProperty("error", out _)))
        {
            if (!_pending.TryRemove(id, out var completion)) return;
            if (document.TryGetProperty("error", out var error))
            {
                var code = SidecarJson.Int(error, "code");
                var message = SidecarJson.String(error, "message") ?? "边车返回未知错误";
                completion.TrySetException(new SidecarException(message, code, StderrTail));
            }
            else
            {
                completion.TrySetResult(document.TryGetProperty("result", out var result) ? result.Clone() : default);
            }
            return;
        }

        var method = SidecarJson.String(document, "method");
        var parameters = document.TryGetProperty("params", out var p) ? p : default;
        switch (method)
        {
            case SidecarProtocol.Notifications.Log:
                Log?.Invoke(new SidecarLogNotice(
                    SidecarJson.String(parameters, "sessionId"),
                    SidecarJson.String(parameters, "line") ?? ""));
                break;
            case SidecarProtocol.Notifications.Exit:
                Exit?.Invoke(new SidecarExitNotice(
                    SidecarJson.String(parameters, "sessionId"),
                    SidecarJson.Int(parameters, "code") ?? 0));
                break;
            default:
                LauncherLog.Write("sidecar", $"忽略未知边车通知：{method ?? "(无 method)"}");
                break;
        }
    }
}
