using System.Text;
using Starcloud.App.ViewModels;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class LauncherPageLogTailTests
{
    [Fact]
    public void ReadsLastLinesWhileWriterKeepsFileOpen()
    {
        var path = Path.Combine(Path.GetTempPath(), $"stellaria-page-tail-{Guid.NewGuid():N}.log");
        try
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
            for (var i = 0; i < 1000; i++) writer.WriteLine($"日志 {i}");
            var result = LauncherPageLogTail.Read(path, 3);
            Assert.Equal(new[] { "日志 997", "日志 998", "日志 999" }, result.Lines);
            writer.WriteLine("实时追加");
            var appended = LauncherPageLogTail.Read(path, 1);
            Assert.Equal("实时追加", Assert.Single(appended.Lines));
            Assert.NotEqual(result.Stamp, appended.Stamp);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void LargeUtf8LogHasBoundedTailWithoutPartialFirstLine()
    {
        var path = Path.Combine(Path.GetTempPath(), $"stellaria-page-tail-{Guid.NewGuid():N}.log");
        try
        {
            using (var writer = new StreamWriter(path, false, new UTF8Encoding(false)))
                for (var i = 0; i < 50000; i++) writer.WriteLine($"[12:00:00] [INFO] 游戏正在运行 · {i}");
            var result = LauncherPageLogTail.Read(path, 400);
            Assert.True(result.Truncated);
            Assert.Equal(400, result.Lines.Count);
            Assert.EndsWith("49999", result.Lines[^1]);
            Assert.All(result.Lines, line => { Assert.StartsWith("[12:00:00]", line); Assert.DoesNotContain('�', line); });
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void SingleOversizedLineIsReportedAsTruncated()
    {
        var path = Path.Combine(Path.GetTempPath(), $"stellaria-page-tail-{Guid.NewGuid():N}.log");
        try
        {
            File.WriteAllText(path, new string('x', LauncherPageLogTail.MaxReadBytes + 10));
            var result = LauncherPageLogTail.Read(path, 400);
            Assert.True(result.Truncated);
            Assert.Empty(result.Lines);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void MissingFileFailsInsteadOfReturningSampleContent()
    {
        var path = Path.Combine(Path.GetTempPath(), $"stellaria-page-tail-{Guid.NewGuid():N}.log");
        Assert.Throws<FileNotFoundException>(() => LauncherPageLogTail.Read(path, 400));
    }
}
