// Linux + Wayland 兼容回归：Wayland 会话有 XWayland 时强制 SDL 走 x11，避免窗口无边框。
//
// 真实故障（2026-12-16 Ubuntu GNOME Wayland + VMware SVGA3D，Minecraft 26.4）：
// SDL3 选择 wayland 驱动，libdecor-gtk 插件初始化失败 → 回退无装饰窗口，窗口没有边框/标题栏。
// 同一会话里 XWayland 可用，改走 x11 驱动后由 Mutter 的 X11 窗框提供边框，OpenGL 后端不变。

using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.Core.Tests;

public class LinuxWaylandCompatTests
{
    [Fact]
    public void Wayland会话且有XWayland时注入x11驱动()
    {
        var env = new Dictionary<string, string> { ["JAVA_HOME"] = "/jdk" };

        var merged = LinuxWaylandCompat.Apply(env, isLinux: true,
            waylandDisplay: "wayland-0", display: ":0");

        Assert.NotNull(merged);
        Assert.Equal("x11", merged!["SDL_VIDEODRIVER"]);
        Assert.Equal("/jdk", merged["JAVA_HOME"]);
        // 不改调用方原字典
        Assert.False(env.ContainsKey("SDL_VIDEODRIVER"));
    }

    [Fact]
    public void 空环境下也注入x11驱动()
    {
        var merged = LinuxWaylandCompat.Apply(null, isLinux: true,
            waylandDisplay: "wayland-0", display: ":0");

        Assert.NotNull(merged);
        Assert.Equal("x11", merged!["SDL_VIDEODRIVER"]);
    }

    [Fact]
    public void 用户显式指定SDL驱动时不覆盖()
    {
        var env = new Dictionary<string, string> { ["SDL_VIDEODRIVER"] = "wayland" };

        var result = LinuxWaylandCompat.Apply(env, isLinux: true,
            waylandDisplay: "wayland-0", display: ":0");

        Assert.Same(env, result);
        Assert.Equal("wayland", result!["SDL_VIDEODRIVER"]);
    }

    [Theory]
    [InlineData(false, "wayland-0", ":0")]   // 非 Linux
    [InlineData(true, null, ":0")]           // 无 Wayland 会话
    [InlineData(true, "", ":0")]             // 无 Wayland 会话
    [InlineData(true, "wayland-0", null)]    // 纯 Wayland，无 XWayland
    [InlineData(true, "wayland-0", "")]      // 纯 Wayland，无 XWayland
    public void 不满足条件时原样返回(bool isLinux, string? waylandDisplay, string? display)
    {
        var env = new Dictionary<string, string> { ["A"] = "B" };

        var result = LinuxWaylandCompat.Apply(env, isLinux, waylandDisplay, display);

        Assert.Same(env, result);
        Assert.False(env.ContainsKey("SDL_VIDEODRIVER"));
    }
}
