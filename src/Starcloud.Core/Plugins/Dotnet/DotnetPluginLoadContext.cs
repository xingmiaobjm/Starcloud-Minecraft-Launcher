// .netplug 的 AssemblyLoadContext：插件依赖从自己的 load context 里加载，
// 宿主程序集（Starcloud.Kernel / Starcloud.Core / Avalonia / BCL）一律回落到默认
// 上下文，避免「同一个 IPlugin 出现两份类型身份」。
//
// 只允许 main 中的 collectible 上下文：停用插件后由 GC 回收，不重启进程换插件。

using System.Reflection;
using System.Runtime.Loader;
using Starcloud.Stellaria.Kernel;

namespace Starcloud.Core.Plugins.Dotnet;

internal sealed class DotnetPluginLoadContext : AssemblyLoadContext
{
    // 宿主侧共享程序集：插件包里即使误带了同名 DLL，也必须用宿主的那一份。
    private static readonly string[] HostAssemblyNames =
    [
        "Starcloud.Kernel",
        "Starcloud.LauncherContracts",
        "Starcloud.Core",
        "Starcloud.App",
        "Starcloud.App.Ui",
        "Starcloud.Bridge",
        "Starcloud.Plugin.Sdk",
        "Avalonia",
        "Avalonia.Base",
        "Avalonia.Controls",
        "Avalonia.Desktop",
        "Avalonia.Markup.Xaml",
        "Avalonia.Themes.Fluent",
        "Avalonia.Themes.Simple",
    ];

    private readonly AssemblyDependencyResolver? _resolver;
    private readonly string _pluginDirectory;

    public DotnetPluginLoadContext(string entryAssemblyPath)
        : base($"netplug:{Path.GetFileNameWithoutExtension(entryAssemblyPath)}", isCollectible: true)
    {
        // 没有 deps.json 的包（手写/极简工程）按目录同名 DLL 兜底，不让加载直接失败。
        var depsJson = Path.ChangeExtension(entryAssemblyPath, ".deps.json");
        _resolver = File.Exists(depsJson) ? new AssemblyDependencyResolver(entryAssemblyPath) : null;
        _pluginDirectory = Path.GetDirectoryName(entryAssemblyPath)
                           ?? throw new KernelException($"插件入口路径非法：{entryAssemblyPath}");
    }

    public string PluginDirectory => _pluginDirectory;

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (IsHostAssembly(assemblyName.Name)) return null;

        var path = _resolver?.ResolveAssemblyToPath(assemblyName);
        if (path is not null && IsInsidePluginDirectory(path))
            return LoadFromAssemblyPath(path);

        // deps.json 缺失时按同目录同名 DLL 兜底；仍找不到就交给默认上下文（宿主程序集）。
        var sibling = Path.Combine(_pluginDirectory, assemblyName.Name + ".dll");
        return File.Exists(sibling) ? LoadFromAssemblyPath(sibling) : null;
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        var path = _resolver?.ResolveUnmanagedDllToPath(unmanagedDllName);
        return path is not null ? LoadUnmanagedDllFromPath(path) : IntPtr.Zero;
    }

    private bool IsInsidePluginDirectory(string path)
    {
        var full = Path.GetFullPath(path);
        var root = _pluginDirectory + Path.DirectorySeparatorChar;
        return full.StartsWith(root,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static bool IsHostAssembly(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        foreach (var host in HostAssemblyNames)
        {
            if (string.Equals(name, host, StringComparison.Ordinal)) return true;
            // Avalonia.* 家族（Themes / Diagnostics / Skia 等）
            if (name.StartsWith(host + ".", StringComparison.Ordinal)) return true;
        }
        return false;
    }
}
