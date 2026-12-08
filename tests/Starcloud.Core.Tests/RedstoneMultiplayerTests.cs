// 红石联机纯逻辑测试：stdout 解析与中继列表过滤（离线，不启动进程/不发网络）。
using Starcloud.Core.Services.Multiplayer;
using Xunit;

namespace Starcloud.Core.Tests;

public class RedstoneMultiplayerTests
{
    [Fact]
    public void 邀请地址从带颜色的内核输出里解析()
    {
        const string line =
            "\u001b[2m2026-11-23T18:54:29.734Z\u001b[0m \u001b[32m INFO\u001b[0m " +
            "\u001b[2mhongshi::client\u001b[0m\u001b[2m:\u001b[0m tunnel created, hand the endpoint above, " +
            "uuid=91ba port=35473 \u001b[3mendpoint\u001b[0m\u001b[3m=\u001b[0mcd.hongshi.site:35473";
        Assert.Equal("cd.hongshi.site:35473", RedstoneProtocol.EndpointOf(line));
    }

    [Fact]
    public void 没有endpoint的行返回null()
    {
        Assert.Null(RedstoneProtocol.EndpointOf("INFO starting tunnel"));
        Assert.Null(RedstoneProtocol.EndpointOf(""));
        Assert.Null(RedstoneProtocol.EndpointOf(null));
    }

    [Fact]
    public void ANSI转义被剥离()
    {
        Assert.Equal("hello", RedstoneProtocol.StripAnsi("\u001b[31mhello\u001b[0m"));
    }

    [Fact]
    public void 中继列表过滤迁移公告并保留地区名()
    {
        const string json = """
        {
          "成都": "cd.hongshi.site",
          "更多服务器已迁移至hongshi 2.1": "help.hongshi.site",
          "南京": "nj.hongshi.site"
        }
        """;
        var relays = RedstoneProtocol.ParseRelays(json);
        Assert.Equal(2, relays.Count);
        Assert.Equal("成都", relays[0].Region);
        Assert.Equal("cd.hongshi.site", relays[0].Host);
        Assert.DoesNotContain(relays, r => r.Host == "help.hongshi.site");
    }

    [Fact]
    public void 中继列表空对象返回空表()
    {
        Assert.Empty(RedstoneProtocol.ParseRelays("{}"));
        Assert.Empty(RedstoneProtocol.ParseRelays("[]"));
    }
}
