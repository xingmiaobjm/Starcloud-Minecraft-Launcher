// Temurin 国内镜像解析回归（2026-11-09：自动下载 Java 直连 GitHub 被拒 → 启动失败）。
//
// Temurin 的安装包本体托管在 GitHub Releases，Adoptium API 只给重定向链接，
// 最终下载仍走 github.com —— 国内网络下常报「由于目标计算机积极拒绝，无法连接（github.com:443）」。
// 清华镜像的目录页不走 GitHub，这里锁住「从目录页挑出最新包 + 版本比较」两个关键行为。

using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.Core.Tests;

public class TemurinMirrorTests
{
    [Fact]
    public void 目录页_挑出最新版本()
    {
        const string html = """
<html><body>
<a href="OpenJDK17U-jdk_x64_windows_hotspot_17.0.9_11.zip">17.0.9</a>
<a href="OpenJDK17U-jdk_x64_windows_hotspot_17.0.21_9.zip">17.0.21</a>
<a href="OpenJDK17U-jdk_x64_windows_hotspot_17.0.21_8.zip">17.0.21_8</a>
<a href="OpenJDK17U-jdk_x64_windows_hotspot_17.0.21_9.zip">dup</a>
</body></html>
""";
        var url = TemurinMirror.PickLatest(html, 17, "windows", "x64");
        Assert.NotNull(url);
        Assert.EndsWith("OpenJDK17U-jdk_x64_windows_hotspot_17.0.21_9.zip", url);
        Assert.StartsWith("https://mirrors.tuna.tsinghua.edu.cn/Adoptium/17/jdk/x64/windows/", url);
    }

    [Fact]
    public void 版本比较_补丁优先于构建号()
    {
        // 17.0.21_9 与 17.0.21_8 同补丁，比构建号
        Assert.True(TemurinMirror.CompareVersions("17.0.21_9", "17.0.21_8") > 0);
        Assert.True(TemurinMirror.CompareVersions("17.0.21_8", "17.0.21_9") < 0);
        // 21.0.13 比 17.0.21 新（主次版本先比）
        Assert.True(TemurinMirror.CompareVersions("21.0.13_9", "17.0.21_9") > 0);
        Assert.Equal(0, TemurinMirror.CompareVersions("17.0.21_9", "17.0.21_9"));
    }

    [Fact]
    public void 目录页_非本平台包不误选()
    {
        const string html = """
<a href="OpenJDK17U-jdk_aarch64_linux_hotspot_17.0.21_9.tar.gz">linux arm</a>
<a href="OpenJDK17U-jdk_x64_linux_hotspot_17.0.21_9.tar.gz">linux x64</a>
""";
        var url = TemurinMirror.PickLatest(html, 17, "linux", "x64");
        Assert.NotNull(url);
        Assert.Contains("jdk_x64_linux", url);
        Assert.EndsWith(".tar.gz", url);
    }

    [Fact]
    public void 目录页_空列表返回null()
    {
        Assert.Null(TemurinMirror.PickLatest("<html>404</html>", 17, "windows", "x64"));
        Assert.Null(TemurinMirror.PickLatest("", 8, "windows", "x64"));
    }

    [Fact]
    public async Task 镜像地址_能真实解析出可用链接()
    {
        // 真网络用例：清华镜像的 Adoptium 目录页必须能解析出 17/21/25 的包
        foreach (var major in new[] { 17, 21, 25 })
        {
            var url = await TemurinMirror.TryGetUrlAsync(major, "windows", "x64");
            Assert.True(url is { Length: > 0 }, $"major {major} 未解析到镜像地址");
            Assert.Contains(major.ToString(), url);
            Assert.EndsWith(".zip", url);
        }
    }
}
