// 宿主能力契约：插件只认这些接口，具体实现在宿主插件里（桌面 host.desktop、安卓 host.android）。
//
// 这是"一个内核共用"的关键边界：功能插件写 requires { "host.fs": "^1.0" }，
// 不关心自己跑在 Windows 还是 Android；平台差异全部收敛在宿主插件内部。

using System.Collections.Generic;

namespace Starcloud.Stellaria.Kernel.Contracts;

/// <summary>宿主文件系统（桌面=本地路径；安卓=应用私有目录/SAF 代理）。</summary>
public interface IHostFileSystem
{
    bool Exists(string path);
    string ReadText(string path);
    void WriteText(string path, string text);
    void EnsureDirectory(string path);
    IReadOnlyList<string> List(string directory);
}

/// <summary>宿主进程能力（桌面=Process.Start；安卓=JNI/Activity 调度）。</summary>
public interface IHostProcess
{
    /// <summary>启动一个进程，返回 pid；同步失败抛异常。</summary>
    int Start(string fileName, IReadOnlyList<string> arguments, string workingDirectory,
        IReadOnlyDictionary<string, string>? environment = null);

    void Kill(int pid, bool entireTree = true);
}

/// <summary>宿主外壳能力：平台标识、打开目录/链接。</summary>
public interface IHostShell
{
    /// <summary>平台标识（windows-x64 / linux-arm64 / android-arm64 …）。</summary>
    string PlatformTag { get; }

    void OpenFolder(string path);
    void OpenUrl(string url);
}
