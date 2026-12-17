// Linux + VMware SVGA3D 兼容回归：26.x 在 SVGA3D 上 GUI 不渲染，需注入软件渲染环境变量。
//
// 真实故障（2026-12-16 Ubuntu GNOME + VMware SVGA3D + Minecraft 26.4）：
// 主菜单只有全景背景，标题/按钮全部不显示；改用 llvmpipe 后主菜单完整显示。

using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.Core.Tests;

public class LinuxVmwareCompatTests
{
    [Theory]
    [InlineData("26.4", true)]
    [InlineData("26.3", true)]
    [InlineData("27.1", true)]
    [InlineData("26w01a", true)]
    [InlineData("1.12.2", false)]
    [InlineData("1.20.1", false)]
    [InlineData("latest-release", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void 版本判定_26及以后走SDL3兼容(string? versionId, bool expected)
    {
        Assert.Equal(expected, LinuxVmwareCompat.IsSdl3Version(versionId));
    }

    [Fact]
    public void Linux加VMware加26版本时注入软件渲染()
    {
        var env = new Dictionary<string, string> { ["JAVA_HOME"] = "/jdk" };

        var merged = LinuxVmwareCompat.Apply("26.4", env, isLinux: true, isVmware: true);

        Assert.NotNull(merged);
        Assert.Equal("1", merged!["LIBGL_ALWAYS_SOFTWARE"]);
        Assert.Equal("/jdk", merged["JAVA_HOME"]);
        // 不改调用方原字典
        Assert.False(env.ContainsKey("LIBGL_ALWAYS_SOFTWARE"));
    }

    [Fact]
    public void 空环境下也注入软件渲染()
    {
        var merged = LinuxVmwareCompat.Apply("26.4", null, isLinux: true, isVmware: true);

        Assert.NotNull(merged);
        Assert.Equal("1", merged!["LIBGL_ALWAYS_SOFTWARE"]);
    }

    [Fact]
    public void 用户显式指定时尊重用户配置()
    {
        var env = new Dictionary<string, string> { ["LIBGL_ALWAYS_SOFTWARE"] = "0" };

        var result = LinuxVmwareCompat.Apply("26.4", env, isLinux: true, isVmware: true);

        Assert.Same(env, result);
        Assert.Equal("0", result!["LIBGL_ALWAYS_SOFTWARE"]);
    }

    [Theory]
    [InlineData("26.4", false, true)]    // 非 Linux
    [InlineData("26.4", true, false)]    // 非 VMware
    [InlineData("1.12.2", true, true)]   // 旧版本不受影响
    public void 不满足条件时原样返回(string versionId, bool isLinux, bool isVmware)
    {
        var env = new Dictionary<string, string> { ["A"] = "B" };

        var result = LinuxVmwareCompat.Apply(versionId, env, isLinux, isVmware);

        Assert.Same(env, result);
        Assert.False(env.ContainsKey("LIBGL_ALWAYS_SOFTWARE"));
    }
}
