// macOS 启动参数回归：LWJGL3（1.13+）必须带 -XstartOnFirstThread，且只带一次；
// LWJGL2（1.12 及更早）绝不能补——补了 GLFW2 也不会用，反而让 JVM 起不来。
//
// 这里走公开的 BuildArgumentsAsync（与桌面/安卓同一条真实装配路径），
// 用 BuildOverrides.OsName 模拟 macOS，因此在 Windows CI 上也能跑。

using Starcloud.Core.Models;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class MacLaunchArgsTests
{
    private const string Arg = "-XstartOnFirstThread";

    [Fact]
    public async Task 现代版本在macOS上补一次首线程参数()
    {
        var version = Version("1.20.1",
            "org.lwjgl:lwjgl:3.3.1",
            "org.lwjgl:lwjgl-glfw:3.3.1",
            "org.lwjgl:lwjgl-tinyfd:3.3.1");

        var jvmArgs = await BuildJvmArgsAsync(version, osName: "osx");

        Assert.Equal(1, jvmArgs.Count(a => a.Equals(Arg, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task 一点一二不补首线程参数()
    {
        var version = Version("1.12.2",
            "org.lwjgl.lwjgl:lwjgl:2.9.4-nightly-20150209",
            "org.lwjgl.lwjgl:lwjgl_util:2.9.4-nightly-20150209");

        var jvmArgs = await BuildJvmArgsAsync(version, osName: "osx");

        Assert.DoesNotContain(Arg, jvmArgs);
    }

    [Fact]
    public async Task 版本JSON已带首线程参数时不重复()
    {
        var version = Version("1.20.1", "org.lwjgl:lwjgl:3.3.1");
        version.Arguments = new VersionArguments
        {
            Jvm = [ArgItem(Arg)],
            Game = [ArgItem("--username")],
        };

        var jvmArgs = await BuildJvmArgsAsync(version, osName: "osx");

        Assert.Equal(1, jvmArgs.Count(a => a.Equals(Arg, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task 非mac平台不补首线程参数()
    {
        var version = Version("1.20.1", "org.lwjgl:lwjgl:3.3.1");

        var jvmArgs = await BuildJvmArgsAsync(version, osName: "windows");

        Assert.DoesNotContain(Arg, jvmArgs);
    }

    [Fact]
    public async Task 库列表缺失时按release版本判定()
    {
        // 1.13 起 LWJGL3：库列表被裁剪也要补
        Assert.Contains(Arg, await BuildJvmArgsAsync(Version("1.13"), osName: "osx"));
        Assert.Contains(Arg, await BuildJvmArgsAsync(Version("1.21.4"), osName: "osx"));
        // 1.12 及更早：不补
        Assert.DoesNotContain(Arg, await BuildJvmArgsAsync(Version("1.12.2"), osName: "osx"));
        Assert.DoesNotContain(Arg, await BuildJvmArgsAsync(Version("1.7.10"), osName: "osx"));
        // 26.x 这类新版本号
        Assert.Contains(Arg, await BuildJvmArgsAsync(Version("26.3"), osName: "osx"));
    }

    // ── 工具 ──

    private static MinecraftVersion Version(string id, params string[] libraries) => new()
    {
        Id = id,
        MainClass = "net.minecraft.client.main.Main",
        Libraries = [.. libraries.Select(name => new Library { Name = name })],
    };

    private static ArgumentItem ArgItem(string value) =>
        new() { Value = System.Text.Json.JsonSerializer.SerializeToElement(value) };

    private static async Task<IReadOnlyList<string>> BuildJvmArgsAsync(
        MinecraftVersion version, string osName)
    {
        var options = new LaunchOptions(version.Id, "Steve", "/game", "/shared", 512, 1024,
            "/opt/java/bin/java", [], false,
            Credentials: new LaunchCredentials("uuid-1", "token-1", "msa"));
        var overrides = new BuildOverrides(OsName: osName, NativesDir: "/natives", Classpath: "/cp/client.jar");

        var args = await new GameLauncher(new InstallerService(null!))
            .BuildArgumentsAsync(version, options, overrides);

        return args.JvmArgs;
    }
}
