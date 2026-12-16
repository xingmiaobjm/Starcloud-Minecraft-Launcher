// 内置插件 · 桌面宿主能力（host.desktop）。
//
// 所有"跟 OS 打交道"的实现都在这里：文件、进程、外壳。功能插件只依赖
// IHostFileSystem / IHostProcess / IHostShell，不出现 Process.Start 或路径分隔符。
// 安卓等价物是 host.android（M4），两个插件提供同一组契约，内核不需要知道区别。

using System.Diagnostics;
using Starcloud.Launcher.Contracts;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Core.Services;

namespace Starcloud.Stellaria.Kernel.Plugins;

/// <summary>桌面宿主：文件系统 / 进程 / 外壳。</summary>
public sealed class BuiltinHostPlugin : PluginBase
{
    public const string PluginId = "host.desktop";

    public static PluginDescriptor Descriptor { get; } = new()
    {
        Id = PluginId,
        Name = "桌面宿主",
        Version = "1.0.0",
        Description = "文件系统、进程启动/终止、打开目录与链接（Windows / macOS / Linux）",
        Kind = PluginKind.Host,
        Activation = PluginActivation.Eager,
        Builtin = true,
        // 随启动器分发的官方插件：星云创新签名（构建期注入公钥校验）。
        Trust = PluginTrust.Verified,
        Provides = [typeof(IHostFileSystem), typeof(IHostProcess), typeof(IHostShell)],
        Depends = LauncherContractsPlugin.DependsOn(),
        Platforms = ["windows", "linux", "macos"],
        Permissions = ["fs.read", "fs.write", "process.spawn", "shell.open"],
    };

    public override Task InitializeAsync(IPluginContext context, CancellationToken ct = default)
    {
        base.InitializeAsync(context, ct);
        context.Services.Add<IHostFileSystem>(new DesktopFileSystem());
        context.Services.Add<IHostProcess>(new DesktopProcessHost());
        context.Services.Add<IHostShell>(new DesktopShell());
        return Task.CompletedTask;
    }

    private sealed class DesktopFileSystem : IHostFileSystem
    {
        public bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

        public string ReadText(string path) => File.ReadAllText(path);

        public void WriteText(string path, string text)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, text);
        }

        public void EnsureDirectory(string path) => Directory.CreateDirectory(path);

        public IReadOnlyList<string> List(string directory) =>
            Directory.Exists(directory)
                ? [.. Directory.EnumerateFileSystemEntries(directory)]
                : [];
    }

    private sealed class DesktopProcessHost : IHostProcess
    {
        public int Start(string fileName, IReadOnlyList<string> arguments, string workingDirectory,
            IReadOnlyDictionary<string, string>? environment = null)
        {
            var info = new ProcessStartInfo
            {
                FileName = fileName,
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var argument in arguments) info.ArgumentList.Add(argument);
            if (environment is not null)
                foreach (var (key, value) in environment) info.Environment[key] = value;

            using var process = Process.Start(info)
                ?? throw new InvalidOperationException($"进程启动失败：{fileName}");
            return process.Id;
        }

        public void Kill(int pid, bool entireTree = true)
        {
            using var process = Process.GetProcessById(pid);
            process.Kill(entireTree);
        }
    }

    private sealed class DesktopShell : IHostShell
    {
        public string PlatformTag => PlatformInfo.Tag;

        public void OpenFolder(string path)
        {
            if (PlatformInfo.IsWindows) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            else if (PlatformInfo.IsMacOS) Process.Start("open", path);
            else Process.Start("xdg-open", path);
        }

        public void OpenUrl(string url)
        {
            if (PlatformInfo.IsWindows) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            else if (PlatformInfo.IsMacOS) Process.Start("open", url);
            else Process.Start("xdg-open", url);
        }
    }
}
