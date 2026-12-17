// 启动参数生成回归：库去重、GC 分档、模块化参数、BootstrapLauncher ignoreList。
//
// 这些都是对照 PCL / HMCL / PrismLauncher 的公开实现补上的：
//   · 库按 artifactId 去重（HMCL uniqueLibraries / PrismLauncher applyLibrary）
//   · GC 按 Java 版本分档（PCL McLaunchArgumentsJVM 的 SetupType）
//   · 模块化 --add-opens / --add-exports（PrismLauncher / PCL）
//   · BootstrapLauncher ignoreList 修复（HMCL rewriteUnsafeBootstrapLauncherIgnoreList）

using Starcloud.Core.Models;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.Core.Tests;

public class GameLaunchArgsRegressionTests
{
    private static Library Lib(string name, params OsRule[] rules) => new()
    {
        Name = name,
        Rules = rules.Length > 0 ? rules.ToList() : null,
    };

    // ── 库去重 ──

    [Fact]
    public void 同一artifact的不同版本只保留最高版本()
    {
        var libs = new List<Library>
        {
            Lib("org.ow2.asm:asm:9.0"),
            Lib("org.ow2.asm:asm:9.6"),
            Lib("org.ow2.asm:asm:5.0"),
        };

        var result = GameLauncher.DedupeLibrariesByArtifact(libs);

        Assert.Single(result);
        Assert.Equal("org.ow2.asm:asm:9.6", result[0].Name);
    }

    [Fact]
    public void 规则不同的同artifact两条都保留()
    {
        // 平台特化变体：规则不同就不能只留一条（另一条是给别的平台用的）
        var libs = new List<Library>
        {
            Lib("net.java.dev.jna:jna:5.0", new OsRule { Os = new OsSpec { Name = "windows" }, Action = "allow" }),
            Lib("net.java.dev.jna:jna:5.14", new OsRule { Os = new OsSpec { Name = "osx" }, Action = "allow" }),
        };

        var result = GameLauncher.DedupeLibrariesByArtifact(libs);

        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void 非Maven坐标的库原样保留()
    {
        var libs = new List<Library>
        {
            Lib("com.example:plain:1.0"),
            Lib("native-library"),
        };

        var result = GameLauncher.DedupeLibrariesByArtifact(libs);

        Assert.Equal(2, result.Count);
    }

    // ── GC 分档 ──

    [Theory]
    [InlineData(8, "-XX:+UseG1GC")]
    [InlineData(14, "-XX:+UseG1GC")]
    [InlineData(17, "-XX:+UseZGC")]
    [InlineData(21, "-XX:+UseZGC")]
    [InlineData(24, "-XX:+UseZGC")]
    public void GC参数按Java版本分档(int javaMajor, string expected)
    {
        var args = GameLauncher.BuiltinGcArgs(javaMajor);

        Assert.Contains(expected, args);
        // G1GC 与 ZGC 不能同时出现
        Assert.False(args.Contains("-XX:+UseG1GC") && args.Contains("-XX:+UseZGC"));
    }

    [Fact]
    public void Java15以下用G1GC()
    {
        Assert.Contains("-XX:+UseG1GC", GameLauncher.BuiltinGcArgs(14));
        Assert.Contains("-XX:+UseG1GC", GameLauncher.BuiltinGcArgs(8));
    }

    [Fact]
    public void Java21以上用分代ZGC()
    {
        Assert.Contains("-XX:+ZGenerational", GameLauncher.BuiltinGcArgs(21));
        Assert.DoesNotContain("-XX:+ZGenerational", GameLauncher.BuiltinGcArgs(17));
    }

    // ── BootstrapLauncher ignoreList ──

    [Fact]
    public void ignoreList补上主jar文件名()
    {
        var args = new List<string> { "-DignoreList=.,fabric-loader", "-Xmx2G" };

        GameLauncher.FixBootstrapIgnoreList(args, "26.3-4.jar");

        Assert.StartsWith("-DignoreList=", args[0]);
        Assert.Contains("26.3-4.jar", args[0]);
        Assert.Contains("fabric-loader", args[0]);
        // 其它参数不动
        Assert.Equal("-Xmx2G", args[1]);
    }

    [Fact]
    public void 没有ignoreList参数时不新增()
    {
        var args = new List<string> { "-Xmx2G" };

        GameLauncher.FixBootstrapIgnoreList(args, "26.3-4.jar");

        Assert.Single(args);
    }

    [Fact]
    public void ignoreList已有主jar名时不重复添加()
    {
        var args = new List<string> { "-DignoreList=26.3-4.jar,asm" };

        GameLauncher.FixBootstrapIgnoreList(args, "26.3-4.jar");

        // 取 -DignoreList= 后面的部分再按逗号拆
        var value = args[0]["-DignoreList=".Length..];
        Assert.Equal(1, value.Split(',').Count(t => t == "26.3-4.jar"));
        Assert.Equal(2, value.Split(',').Length);
    }

    // ── Java 主版本解析与「先定 Java 再建参数」──

    [Theory]
    [InlineData("1.8.0_514", 8)]
    [InlineData("1.8.0", 8)]
    [InlineData("17.0.21", 17)]
    [InlineData("21.0.4+7", 21)]
    [InlineData("26.0.1", 26)]
    public void Java版本串解析主版本(string version, int expected)
    {
        Assert.True(GameLauncher.TryParseJavaMajor(version, out var major));
        Assert.Equal(expected, major);
    }

    [Fact]
    public void 无效Java版本串解析失败()
    {
        Assert.False(GameLauncher.TryParseJavaMajor("", out _));
        Assert.False(GameLauncher.TryParseJavaMajor("jdk", out _));
    }

    [Fact]
    public void Java8的JDK与内嵌JRE都能解析出主版本8()
    {
        var root = Path.Combine(Path.GetTempPath(), "starcloud-javamajor-" + Guid.NewGuid().ToString("N"));
        try
        {
            var jdkRelease = Path.Combine(root, "jdk8", "release");
            Directory.CreateDirectory(Path.GetDirectoryName(jdkRelease)!);
            File.WriteAllText(jdkRelease, "JAVA_VERSION=\"1.8.0_514\"\n");

            // JDK 自带 JRE：…/jdk8/jre/bin/java，release 在 jdk8 根
            Assert.Equal(8, GameLauncher.ResolveJavaMajor(
                Path.Combine(root, "jdk8", "jre", "bin", "java")));
            Assert.Equal(8, GameLauncher.ResolveJavaMajor(
                Path.Combine(root, "jdk8", "bin", "java")));

            // 无 release 的路径回退 17（保守 G1GC）
            Assert.Equal(17, GameLauncher.ResolveJavaMajor(
                Path.Combine(root, "unknown", "bin", "java")));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task 自动选择Java8后构建参数用G1GC而不是UseZGC()
    {
        var root = Path.Combine(Path.GetTempPath(), "starcloud-auto-java-" + Guid.NewGuid().ToString("N"));
        try
        {
            var javaExe = Path.Combine(root, "jdk8", "bin", "java");
            Directory.CreateDirectory(Path.GetDirectoryName(javaExe)!);
            File.WriteAllText(Path.Combine(root, "jdk8", "release"),
                "JAVA_VERSION=\"1.8.0_514\"\n");

            var dotMc = Path.Combine(root, "mc");
            var jar = Path.Combine(dotMc, "versions", "1.12.2", "1.12.2.jar");
            Directory.CreateDirectory(Path.GetDirectoryName(jar)!);
            File.WriteAllText(jar, "");

            var version = new MinecraftVersion
            {
                Id = "1.12.2",
                MainClass = "net.minecraft.client.main.Main",
                MinecraftArguments = "-cp ${classpath} --username ${auth_player_name}",
                Libraries =
                [
                    Lib("org.lwjgl.lwjgl:lwjgl:2.9.4-nightly-20150209"),
                    Lib("org.lwjgl.lwjgl:lwjgl_util:2.9.4-nightly-20150209"),
                ],
            };
            var options = new LaunchOptions("1.12.2", "Steve", dotMc, dotMc, 512, 1024,
                null, [], true,
                Credentials: new LaunchCredentials("uuid-1", "token-1", "msa"));
            var launcher = new GameLauncher(new InstallerService(null!), null,
                (_, _, _) => Task.FromResult(javaExe));

            var cmd = await launcher.BuildCommandLineAsync(version, options);

            Assert.Contains(javaExe, cmd);
            Assert.Contains("-XX:+UseG1GC", cmd);
            Assert.DoesNotContain("UseZGC", cmd);
            Assert.DoesNotContain("--add-opens", cmd);
            Assert.DoesNotContain("--sun-misc-unsafe-memory-access", cmd);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
