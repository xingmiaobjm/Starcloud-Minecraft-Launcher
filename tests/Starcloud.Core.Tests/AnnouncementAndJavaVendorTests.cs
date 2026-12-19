// Java 发行版选包逻辑。

using System.Text.Json;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.Core.Tests;

public class AnnouncementAndJavaVendorTests
{
    [Fact]
    public void 龙井资产挑选按平台后缀与架构()
    {
        const string release = """
        {"tag_name":"dragonwell-21.0.6","assets":[
          {"name":"Alibaba_Dragonwell_Standard_21.0.6_x64_linux.tar.gz","browser_download_url":"https://example/linux.tgz"},
          {"name":"Alibaba_Dragonwell_Standard_21.0.6_x64_windows.zip","browser_download_url":"https://example/win.zip"},
          {"name":"source.zip","browser_download_url":"https://example/src.zip"}
        ]}
        """;
        using var doc = JsonDocument.Parse(release);
        var url = JavaDistributionsService.PickAsset(doc.RootElement);
        Assert.NotNull(url);
        Assert.Contains(PlatformInfo.IsWindows ? "win.zip" : "linux.tgz", url);
    }

    [Fact]
    public void 龙井无匹配资产时返回null()
    {
        using var doc = JsonDocument.Parse("""{"assets":[{"name":"readme.txt","browser_download_url":"https://example/readme"}]}""");
        Assert.Null(JavaDistributionsService.PickAsset(doc.RootElement));
    }

    [Fact]
    public void Temurin版本列表只有LTS才标LTS()
    {
        const string json = """
        {"available_releases":[8,11,17,21,25,26,27],"available_lts_releases":[8,11,17,21,25]}
        """;
        var list = JavaDistributionsService.ParseTemurinReleases(json);
        Assert.Equal(new[] { 27, 26, 25, 21, 17, 11, 8 }, list.Select(r => r.Major));
        Assert.Equal("Temurin 25（LTS）", list.First(r => r.Major == 25).Display);
        Assert.Equal("Temurin 27", list.First(r => r.Major == 27).Display);
    }

    [Fact]
    public void Temurin响应缺LTS字段时不崩且不误标()
    {
        var list = JavaDistributionsService.ParseTemurinReleases("""{"available_releases":[17,21]}""");
        Assert.Equal(2, list.Count);
        Assert.All(list, r => Assert.DoesNotContain("LTS", r.Display));
    }
}
