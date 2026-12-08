using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.Core.Tests;

public class LaunchRequestMapperTests
{
    [Fact]
    public void 请求字段完整映射到启动选项()
    {
        var credentials = new LaunchCredentials("uuid-1", "token-1", "msa", "xuid-1");
        var request = new LaunchRequest(
            VersionId: "1.20.1",
            SharedDir: "/mc",
            GameDir: "/mc/versions/1.20.1",
            PlayerName: "Steve",
            Credentials: credentials,
            MinMemoryMb: 512,
            MaxMemoryMb: 4096,
            JavaExecutable: "/jre/bin/java",
            ExtraJvmArgs: ["-XX:+UseG1GC"],
            ExtraGameArgs: ["--demo"],
            EnvVars: new Dictionary<string, string> { ["A"] = "B" },
            UseBuiltinJvmArgs: false,
            Language: "en_US",
            LanguageOverride: "en_US",
            WindowWidth: 1920,
            WindowHeight: 1080,
            Fullscreen: true,
            ServerAddress: "example.com:25565",
            AgentJarPath: "/a.jar",
            AgentBase: "https://auth",
            PlayerSkinUrl: "https://skin",
            PreLaunchCommand: "echo pre",
            PostLaunchCommand: "echo post");

        var options = LaunchRequestMapper.ToOptions(request);

        Assert.Equal("1.20.1", options.VersionId);
        Assert.Equal("/mc/versions/1.20.1", options.GameDir);
        Assert.Equal("/mc", options.SharedDir);
        Assert.Equal("Steve", options.PlayerName);
        Assert.Same(credentials, options.Credentials);
        Assert.Equal(512, options.MinMemoryMb);
        Assert.Equal(4096, options.MaxMemoryMb);
        Assert.Equal("/jre/bin/java", options.JavaExecutable);
        Assert.Equal(["-XX:+UseG1GC"], options.ExtraJvmArgs);
        Assert.False(options.UseBuiltinJvmArgs);
        Assert.Equal("en_US", options.Language);
        Assert.Equal(1920, options.WindowWidth);
        Assert.True(options.Fullscreen);
        Assert.Equal("example.com:25565", options.QuickPlayMultiplayer);
        Assert.Equal("/a.jar", options.AgentJarPath);
        Assert.Equal("https://auth", options.AgentBase);
        Assert.Equal("https://skin", options.PlayerSkinUrl);
        Assert.Equal("echo pre", options.PreLaunchCommand);
        Assert.Equal("echo post", options.PostLaunchCommand);
    }
}
