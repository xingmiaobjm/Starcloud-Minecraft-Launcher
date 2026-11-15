using System.Diagnostics;

namespace Starcloud.Core.Services;

/// <summary>
/// 跨平台文件管理器/浏览器入口，避免各页面各写一套 explorer.exe / open / xdg-open。
/// </summary>
public static class PlatformShell
{
    public static void OpenDirectory(string path)
    {
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException($"目录不存在：{path}");
        if (OperatingSystem.IsWindows())
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return;
        }
        StartFileManager(OperatingSystem.IsMacOS() ? "open" : "xdg-open", path);
    }

    public static async Task OpenDirectoryAsync(string path, CancellationToken ct = default)
    {
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException($"目录不存在：{path}");
        if (OperatingSystem.IsWindows())
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return;
        }
        using var process = StartFileManager(OperatingSystem.IsMacOS() ? "open" : "xdg-open", path);
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        if (process.ExitCode != 0) throw new InvalidOperationException($"文件管理器返回错误 {process.ExitCode}。");
    }

    public static void RevealFile(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("文件不存在。", path);
        var full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows())
        {
            var info = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
            info.ArgumentList.Add("/select," + full);
            Process.Start(info);
            return;
        }
        if (OperatingSystem.IsMacOS())
        {
            var info = new ProcessStartInfo("open") { UseShellExecute = false, CreateNoWindow = true };
            info.ArgumentList.Add("-R");
            info.ArgumentList.Add(full);
            Process.Start(info);
            return;
        }
        OpenDirectory(Path.GetDirectoryName(full)!);
    }

    public static void OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new ArgumentException("只允许打开 HTTP/HTTPS 链接。", nameof(url));
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    private static Process StartFileManager(string executable, string path)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        info.ArgumentList.Add(path);
        return Process.Start(info) ?? throw new InvalidOperationException("无法启动文件管理器。");
    }
}
