// macOS + LWJGL 2 兼容垫片回归：版本判定、垫片释放、DYLD_INSERT_LIBRARIES 合并。

using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.Core.Tests;

public class MacLwjgl2CompatTests
{
    [Theory]
    [InlineData("1.12.2", true)]
    [InlineData("1.7.10", true)]
    [InlineData("1.12.2-forge-14.23.5.2860", true)]
    [InlineData("1.12.2-OptiFine_HD_U_G5", true)]
    [InlineData("1.13", false)]
    [InlineData("1.20.1", false)]
    [InlineData("26.4", false)]
    [InlineData("latest-release", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void 版本判定_LWJGL2仅限1_13之前(string? versionId, bool expected)
    {
        Assert.Equal(expected, MacLwjgl2Compat.IsLwjgl2Version(versionId));
    }

    [Fact]
    public void 合并环境变量_空环境()
    {
        var merged = MacLwjgl2Compat.MergeEnvironment(null, "/tmp/fix.dylib");

        Assert.Equal("/tmp/fix.dylib", merged["DYLD_INSERT_LIBRARIES"]);
    }

    [Fact]
    public void 合并环境变量_保留已有变量与已有DYLD值()
    {
        var env = new Dictionary<string, string>
        {
            ["JAVA_HOME"] = "/jdk",
            ["DYLD_INSERT_LIBRARIES"] = "/opt/other.dylib",
        };

        var merged = MacLwjgl2Compat.MergeEnvironment(env, "/tmp/fix.dylib");

        Assert.Equal("/jdk", merged["JAVA_HOME"]);
        Assert.Equal("/tmp/fix.dylib:/opt/other.dylib", merged["DYLD_INSERT_LIBRARIES"]);
        // 不改调用方原字典
        Assert.Equal("/opt/other.dylib", env["DYLD_INSERT_LIBRARIES"]);
    }

    [Fact]
    public void 合并环境变量_已包含垫片时不重复追加()
    {
        var env = new Dictionary<string, string>
        {
            ["DYLD_INSERT_LIBRARIES"] = "/tmp/fix.dylib:/opt/other.dylib",
        };

        var merged = MacLwjgl2Compat.MergeEnvironment(env, "/tmp/fix.dylib");

        Assert.Equal("/tmp/fix.dylib:/opt/other.dylib", merged["DYLD_INSERT_LIBRARIES"]);
    }

    [Fact]
    public void 内置垫片可释放且重复调用幂等()
    {
        var dir = Path.Combine(Path.GetTempPath(), "starcloud-compat-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = MacLwjgl2Compat.EnsureDylib(dir);
            Assert.True(File.Exists(path));
            var first = File.ReadAllBytes(path);
            Assert.True(first.Length > 1000);

            // Mach-O 64 位小端（0xfeedfacf）或 Universal（0xcafebabe）
            var magic = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(first);
            Assert.True(magic is 0xcafebabe or 0xcffaedfe, $"意外的 Mach-O magic：0x{magic:x8}");

            var secondPath = MacLwjgl2Compat.EnsureDylib(dir);
            Assert.Equal(path, secondPath);
            Assert.Equal(first, File.ReadAllBytes(secondPath));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void 内置垫片同时拦截全屏路径的CGL入口()
    {
        var dir = Path.Combine(Path.GetTempPath(), "starcloud-compat-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = MacLwjgl2Compat.EnsureDylib(dir);
            var text = System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(path));

            // 窗口模式走 CGLDisable，全屏切换走 CGLSetParameter + CGLEnable；
            // 只拦其中一个仍会在 Display.setFullscreen(true) 时 0x8219。
            Assert.Contains("CGLDisable", text);
            Assert.Contains("CGLSetParameter", text);
            Assert.Contains("CGLEnable", text);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void 非macOS平台不注入环境变量()
    {
        if (OperatingSystem.IsMacOS()) return;
        var env = new Dictionary<string, string> { ["A"] = "B" };

        var result = MacLwjgl2Compat.Apply("1.12.2", env);

        Assert.Same(env, result);
        Assert.False(env.ContainsKey("DYLD_INSERT_LIBRARIES"));
    }
}
