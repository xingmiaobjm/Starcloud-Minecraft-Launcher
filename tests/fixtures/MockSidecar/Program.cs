// 边车协议 starcloud.launch.v1 的测试桩：一行一条 JSON，stdin 读请求、stdout 写响应/通知。
//
// 参数：
//   --protocol <v>         handshake 声明的协议（默认 starcloud.launch.v1；传 v2 模拟不兼容）
//   --runtime <path>       runtime.ensure 返回的可执行文件（不给则返回 null）
//   --fail-start           launch.start 返回 -32010 启动失败
//   --exit-code <n>        会话退出码（默认 0）
//   --log-lines <n>        退出前输出多少条日志通知（默认 2）
//   --start-delay-ms <ms>  启动后延迟多久输出日志/退出（默认 30；kill 测试传大值）
//   --die                  写 stderr 诊断后立即以退出码 3 结束（模拟边车崩溃）
//
// 日志通知里第一行是回显：mock.start versionId=.. playerName=.. java=.. server=.. language=.. maxMemoryMb=..

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MockSidecar;

internal static class Program
{
    private static readonly object OutGate = new();
    private static readonly TextReader Input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
    private static readonly TextWriter Output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
    private static readonly TextWriter Error = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true };

    private static string _protocol = "starcloud.launch.v1";
    private static string? _runtime;
    private static bool _failStart;
    private static int _exitCode;
    private static int _logLines = 2;
    private static int _startDelayMs = 30;
    private static bool _die;

    private const string SessionId = "mock-session-1";
    private static readonly CancellationTokenSource SessionCts = new();

    private static int Main(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--protocol": _protocol = args[++i]; break;
                case "--runtime": _runtime = args[++i]; break;
                case "--fail-start": _failStart = true; break;
                case "--exit-code": _exitCode = int.Parse(args[++i]); break;
                case "--log-lines": _logLines = int.Parse(args[++i]); break;
                case "--start-delay-ms": _startDelayMs = int.Parse(args[++i]); break;
                case "--die": _die = true; break;
            }
        }

        Error.WriteLine("mock-sidecar stderr banner");
        if (_die)
        {
            Error.WriteLine("mock-sidecar fatal: simulated crash");
            return 3;
        }

        while (Input.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) continue;
            var method = Str(root, "method");
            long? id = root.TryGetProperty("id", out var idElement) && idElement.TryGetInt64(out var parsed) ? parsed : null;
            var parameters = root.TryGetProperty("params", out var p) ? p : default;
            if (method is null || id is null) continue;

            var shutdown = false;
            switch (method)
            {
                case "handshake":
                    SendResult(id.Value, new JsonObject
                    {
                        ["protocol"] = _protocol,
                        ["name"] = "Mock Sidecar",
                        ["version"] = "1.0.0-mock",
                        ["capabilities"] = new JsonArray("mock", "test"),
                    });
                    break;

                case "runtime.ensure":
                    SendResult(id.Value, new JsonObject
                    {
                        ["executable"] = _runtime is null ? null : JsonValue.Create(_runtime),
                    });
                    break;

                case "launch.plan":
                    SendResult(id.Value, new JsonObject
                    {
                        ["command"] = new JsonArray("mock-java", "-version"),
                        ["workingDir"] = Str(parameters, "gameDir") ?? ".",
                        ["env"] = new JsonObject(),
                    });
                    break;

                case "launch.start":
                    if (_failStart)
                    {
                        SendError(id.Value, -32010, "模拟启动失败");
                        break;
                    }
                    SendResult(id.Value, new JsonObject { ["sessionId"] = SessionId });
                    StartSession(parameters);
                    break;

                case "launch.kill":
                    if (!string.Equals(Str(parameters, "sessionId"), SessionId, StringComparison.Ordinal))
                    {
                        SendError(id.Value, -32011, $"会话不存在：{Str(parameters, "sessionId")}");
                        break;
                    }
                    SendResult(id.Value, new JsonObject { ["ok"] = true });
                    SessionCts.Cancel();
                    break;

                case "shutdown":
                    SendResult(id.Value, new JsonObject { ["ok"] = true });
                    shutdown = true;
                    break;

                default:
                    SendError(id.Value, -32002, $"未知方法：{method}");
                    break;
            }
            if (shutdown) break;
        }
        return 0;
    }

    private static void StartSession(JsonElement parameters)
    {
        var echo = $"mock.start versionId={Str(parameters, "versionId")} playerName={Str(parameters, "playerName")} " +
                   $"java={Str(parameters, "javaExecutable") ?? "(null)"} server={Str(parameters, "serverAddress") ?? "(null)"} " +
                   $"language={Str(parameters, "language")} maxMemoryMb={Raw(parameters, "maxMemoryMb")}";
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(_startDelayMs, SessionCts.Token);
                SendNotification("log", new JsonObject { ["sessionId"] = SessionId, ["line"] = echo });
                for (var i = 1; i <= _logLines; i++)
                    SendNotification("log", new JsonObject { ["sessionId"] = SessionId, ["line"] = $"mock log {i}" });
                SendNotification("exit", new JsonObject { ["sessionId"] = SessionId, ["code"] = _exitCode });
            }
            catch (OperationCanceledException)
            {
                SendNotification("exit", new JsonObject { ["sessionId"] = SessionId, ["code"] = 143 });
            }
        });
    }

    private static void SendResult(long id, JsonObject result) =>
        Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result });

    private static void SendError(long id, int code, string message) =>
        Send(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
        });

    private static void SendNotification(string method, JsonObject parameters) =>
        Send(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters });

    private static void Send(JsonNode node)
    {
        lock (OutGate)
        {
            Output.WriteLine(node.ToJsonString());
            Output.Flush();
        }
    }

    private static string? Str(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string Raw(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value)
            ? value.ToString()
            : "";
}
