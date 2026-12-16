// 边车协议 starcloud.launch.v1（设计：Phase 4 / R2 共用）。
//
// 一条 JSON = 一行，UTF-8，stdin/stdout；stderr 只做诊断尾巴（最近 20 行）。
// 请求：{"jsonrpc":"2.0","id":1,"method":"handshake","params":{...}}
// 响应：{"jsonrpc":"2.0","id":1,"result":{...}} / {"jsonrpc":"2.0","id":1,"error":{"code":..,"message":".."}}
// 通知（边车 → 宿主）：{"jsonrpc":"2.0","method":"log","params":{"sessionId":"..","line":".."}}
//                     {"jsonrpc":"2.0","method":"exit","params":{"sessionId":"..","code":0}}
//
// 方法：
//   handshake      {protocol, launcher, version}            → {protocol, name, version, capabilities[]}
//   runtime.ensure {major, os, arch}                        → {executable}
//   launch.plan    {versionId, gameDir, ...}                → {command[], workingDir, env{}}
//   launch.start   {versionId, gameDir, ...}                → {sessionId}
//   launch.kill    {sessionId}                              → {ok}
//   shutdown       {}                                       → {ok}

using System.Text.Json;

namespace Starcloud.Core.Services.Launch;

public static class SidecarProtocol
{
    public const string Version = "starcloud.launch.v1";

    public static class Methods
    {
        public const string Handshake = "handshake";
        public const string RuntimeEnsure = "runtime.ensure";
        public const string LaunchPlan = "launch.plan";
        public const string LaunchStart = "launch.start";
        public const string LaunchKill = "launch.kill";
        public const string Shutdown = "shutdown";
    }

    public static class Notifications
    {
        public const string Log = "log";
        public const string Exit = "exit";
    }

    public static class ErrorCodes
    {
        /// <summary>握手失败 / 版本不兼容</summary>
        public const int HandshakeFailed = -32001;
        /// <summary>未知方法</summary>
        public const int MethodNotFound = -32002;
        /// <summary>参数非法</summary>
        public const int InvalidParams = -32003;
        /// <summary>启动失败</summary>
        public const int LaunchFailed = -32010;
        /// <summary>会话不存在</summary>
        public const int SessionNotFound = -32011;
    }

    /// <summary>stdout 上保留的 stderr 诊断尾巴行数：进程崩了也能看出原因</summary>
    public const int StderrTailLines = 20;
}

public static class SidecarTimeouts
{
    // 边车是独立进程（HMCL 核心是 JVM），冷启动 + 读首行可能超过 5s，尤其机器繁忙时
    public static readonly TimeSpan Handshake = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan RuntimeEnsure = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan Plan = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan Start = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan Kill = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan Shutdown = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan Default = TimeSpan.FromSeconds(30);
}

/// <summary>边车调用失败：带错误码与 stderr 尾巴，便于用户判断是协议不兼容还是插件自身崩了</summary>
public sealed class SidecarException(string message, int? code = null, string? stderrTail = null, Exception? inner = null)
    : Exception(message, inner)
{
    public int? Code { get; } = code;
    public string? StderrTail { get; } = string.IsNullOrWhiteSpace(stderrTail) ? null : stderrTail;

    public override string Message =>
        StderrTail is null ? base.Message : $"{base.Message}（边车 stderr：{StderrTail}）";
}

public sealed record SidecarHandshake(string Protocol, string Name, string? Version, IReadOnlyList<string> Capabilities);

public sealed record SidecarLogNotice(string? SessionId, string Line);

public sealed record SidecarExitNotice(string? SessionId, int Code);

/// <summary>JSON-RPC 响应/通知里 result/params 的只读访问助手（不抛键缺失异常）</summary>
public static class SidecarJson
{
    public static string? String(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public static int? Int(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var number)
            ? number
            : null;
}
