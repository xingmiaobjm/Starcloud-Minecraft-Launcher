// Linux + Wayland 兼容：让 SDL 游戏走 XWayland。
//
// Minecraft 26.x 使用 SDL3，在 Wayland 会话下由 libdecor 提供窗口装饰；
// 实测 Ubuntu 的 libdecor-gtk 插件初始化失败（Failed to load plugin 'libdecor-gtk.so'），
// SDL 回退为无装饰窗口，表现为窗口没有边框/标题栏。
// 只要会话同时提供 XWayland（WAYLAND_DISPLAY 与 DISPLAY 都存在），就把 SDL 视频驱动固定为 x11：
// 窗口由 Mutter 的 X11 窗框托管，OpenGL 仍走同一份 Mesa 驱动；纯 Wayland 或用户显式指定驱动时不覆盖。

namespace Starcloud.Core.Services;

public static class LinuxWaylandCompat
{
    public const string VideoDriverVariable = "SDL_VIDEODRIVER";
    public const string X11Driver = "x11";

    /// <summary>是否应把 SDL 视频驱动固定为 x11：Linux + Wayland 会话 + XWayland 可用 + 用户未显式指定驱动。</summary>
    public static bool ShouldForceX11(
        IReadOnlyDictionary<string, string>? env,
        bool isLinux,
        string? waylandDisplay,
        string? display)
    {
        if (!isLinux) return false;
        if (string.IsNullOrWhiteSpace(waylandDisplay)) return false;
        if (string.IsNullOrWhiteSpace(display)) return false;
        return !HasExplicitDriver(env);
    }

    private static bool HasExplicitDriver(IReadOnlyDictionary<string, string>? env) =>
        env is not null
        && env.TryGetValue(VideoDriverVariable, out var value)
        && !string.IsNullOrWhiteSpace(value);

    /// <summary>按当前进程环境生效：返回合并后的环境变量；无需处理时原样返回。</summary>
    public static IReadOnlyDictionary<string, string>? Apply(IReadOnlyDictionary<string, string>? env)
    {
        var result = Apply(env, OperatingSystem.IsLinux(),
            Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"),
            Environment.GetEnvironmentVariable("DISPLAY"));
        if (!ReferenceEquals(result, env))
            LauncherLog.Debug("launch", "Linux Wayland 会话检测到 XWayland：设置 SDL_VIDEODRIVER=x11 以保留窗口边框");
        return result;
    }

    /// <summary>可测试重载：显式传入平台与会话环境。</summary>
    public static IReadOnlyDictionary<string, string>? Apply(
        IReadOnlyDictionary<string, string>? env,
        bool isLinux,
        string? waylandDisplay,
        string? display)
    {
        if (!ShouldForceX11(env, isLinux, waylandDisplay, display)) return env;
        var merged = env is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(env, StringComparer.Ordinal);
        merged[VideoDriverVariable] = X11Driver;
        return merged;
    }
}
