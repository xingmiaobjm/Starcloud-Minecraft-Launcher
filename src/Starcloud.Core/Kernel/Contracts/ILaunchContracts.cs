// 启动后端契约：谁负责"把游戏跑起来"，由内核插件提供。
//
// 桌面默认实现是 launch.process（本机进程 + GameLauncher）；
// 将来 PCL / HMCL / FCL / ZL2 的语义或外部协议后端实现同一个接口即可替换。
// 协调器（账号/预检/前后置命令/guard/退出观测）不属于后端，后端只做：
//   CanLaunch → LaunchAsync → 返回一个可观测的会话。

using Starcloud.Core.Services;

namespace Starcloud.Stellaria.Kernel.Contracts;

/// <summary>一次启动请求（已解析账户、内存、目录、窗口、附加参数）。</summary>
public sealed record LaunchRequest(
    string VersionId,
    string SharedDir,
    string GameDir,
    string PlayerName,
    LaunchCredentials Credentials,
    int MinMemoryMb,
    int MaxMemoryMb,
    string? JavaExecutable = null,
    IReadOnlyList<string>? ExtraJvmArgs = null,
    IReadOnlyList<string>? ExtraGameArgs = null,
    IReadOnlyDictionary<string, string>? EnvVars = null,
    bool UseBuiltinJvmArgs = true,
    string Language = "zh_CN",
    string? LanguageOverride = null,
    int? WindowWidth = null,
    int? WindowHeight = null,
    bool? Fullscreen = null,
    string? ServerAddress = null,
    string? AgentJarPath = null,
    string? AgentBase = null,
    string? PlayerSkinUrl = null,
    string? PreLaunchCommand = null,
    string? PostLaunchCommand = null);

public enum GameSessionState
{
    Starting,
    Running,
    Exited,
}

/// <summary>一次游戏会话的观测面：日志行、退出码、停止。</summary>
public interface IGameSession
{
    string Id { get; }
    int ProcessId { get; }
    string LogPath { get; }
    DateTime StartedAt { get; }
    GameSessionState State { get; }
    int? ExitCode { get; }
    bool HasExited { get; }

    event Action<string>? OutputLine;
    event Action<int>? Exited;

    Task<int> WaitForExitAsync(CancellationToken ct = default);
    void Kill(bool entireTree = true);
}

/// <summary>启动后端（一个插件提供一种实现）。</summary>
public interface IGameLaunchBackend
{
    string Id { get; }
    string Name { get; }
    IReadOnlyList<string> Capabilities { get; }

    Task<bool> CanLaunchAsync(LaunchRequest request, CancellationToken ct = default);

    Task<IGameSession> LaunchAsync(LaunchRequest request, CancellationToken ct = default);
}
