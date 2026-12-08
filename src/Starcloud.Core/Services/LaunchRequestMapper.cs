// 启动后端 · 请求 → LaunchOptions 的纯映射（可单测，不碰进程）。
//
// 协调器把"已解析好的账户/目录/内存/窗口/附加参数"交给后端；
// 后端用这份映射得到 GameLauncher 认识的选项，避免两处各拼一遍。

using Starcloud.Stellaria.Kernel.Contracts;

namespace Starcloud.Core.Services;

public static class LaunchRequestMapper
{
    public static LaunchOptions ToOptions(LaunchRequest request) => new(
        VersionId: request.VersionId,
        PlayerName: request.PlayerName,
        GameDir: request.GameDir,
        SharedDir: request.SharedDir,
        MinMemoryMb: request.MinMemoryMb,
        MaxMemoryMb: request.MaxMemoryMb,
        JavaExecutable: request.JavaExecutable,
        ExtraJvmArgs: [.. (request.ExtraJvmArgs ?? [])],
        UseBuiltinJvmArgs: request.UseBuiltinJvmArgs,
        Credentials: request.Credentials,
        QuickPlayMultiplayer: request.ServerAddress,
        Language: request.Language,
        LanguageOverride: request.LanguageOverride,
        WindowWidth: request.WindowWidth,
        WindowHeight: request.WindowHeight,
        Fullscreen: request.Fullscreen,
        EnvVars: request.EnvVars,
        PreLaunchCommand: request.PreLaunchCommand,
        PostLaunchCommand: request.PostLaunchCommand,
        AgentJarPath: request.AgentJarPath,
        AgentBase: request.AgentBase,
        PlayerSkinUrl: request.PlayerSkinUrl);
}
