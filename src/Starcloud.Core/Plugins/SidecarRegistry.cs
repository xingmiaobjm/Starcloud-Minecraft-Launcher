// 启动边车登记表：插件在自己的 manifest 里声明 contributes.sidecar，
// 这里扫已安装插件目录（unpacked / portable），产出可启动的边车后端描述。
//
// 边车（sidecar）= 随插件分发的独立进程（可执行文件或 jar），通过 stdin/stdout
// 的 JSON-RPC 协议（starcloud.launch.v1）负责实际拼参数并拉起游戏。
// 宿主只认协议，不认 HMCL / PCL 等具体实现。

using Starcloud.Core.Services;

namespace Starcloud.Core.Plugins;

/// <summary>一个可用边车后端的描述（来自插件 manifest 的 contributes.sidecar）</summary>
public sealed record SidecarBackendDescriptor(
    string Id,
    string Name,
    string PluginId,
    string PluginName,
    string Command,
    IReadOnlyList<string> Args,
    string Protocol,
    string PluginDirectory,
    string CommandPath)
{
    /// <summary>command 是 jar：需要用选定的 Java 运行时以 <c>-jar</c> 启动</summary>
    public bool RequiresJava => CommandPath.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
}

public sealed class SidecarRegistry
{
    public const string ProtocolV1 = "starcloud.launch.v1";

    private readonly List<SidecarBackendDescriptor> _entries;

    private SidecarRegistry(List<SidecarBackendDescriptor> entries) => _entries = entries;

    public IReadOnlyList<SidecarBackendDescriptor> Entries => _entries;

    public SidecarBackendDescriptor? Find(string? id) =>
        string.IsNullOrWhiteSpace(id)
            ? null
            : _entries.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 扫描 <paramref name="pluginsRoot"/> 下已安装插件的 manifest，收集有效的边车声明。
    /// 声明非法（路径越界 / 协议不支持 / 文件缺失 / id 重复）只记日志并跳过，不中断其它插件。
    /// </summary>
    public static SidecarRegistry Scan(string pluginsRoot, Action<string, string>? log = null)
    {
        log ??= LauncherLog.Write;
        var entries = new List<SidecarBackendDescriptor>();
        foreach (var layer in new[] { "unpacked", "portable" })
        {
            var root = Path.Combine(pluginsRoot, layer);
            if (!Directory.Exists(root)) continue;
            foreach (var pluginDir in Directory.EnumerateDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var manifestPath = Path.Combine(pluginDir, "manifest.json");
                if (!File.Exists(manifestPath)) continue;

                PluginManifest? manifest;
                try { manifest = PluginManifest.ParseFile(manifestPath); }
                catch (Exception ex)
                {
                    log("sidecar", $"读取清单失败 {manifestPath}：{ex.Message}");
                    continue;
                }
                if (manifest?.Contributes?.Sidecar is not { } sidecar) continue;

                // 已停用的插件不能再提供启动后端：卸载/禁用后必须回落到默认 launch.process。
                // unpacked（.mclplug / .netplug）默认停用，portable（.scplug）默认启用。
                var enabledByDefault = string.Equals(layer, "portable", StringComparison.Ordinal);
                if (!PluginStateFiles.IsEnabled(pluginsRoot, manifest.Id, enabledByDefault))
                {
                    log("sidecar", $"插件 {manifest.Id} 已停用，跳过边车 {sidecar.Id}");
                    continue;
                }

                if (!TryResolve(pluginDir, manifest, sidecar, out var descriptor, out var error))
                {
                    log("sidecar", $"插件 {manifest.Id} 的边车声明无效：{error}");
                    continue;
                }
                if (entries.Any(e => string.Equals(e.Id, descriptor.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    log("sidecar", $"边车 id 重复：{descriptor.Id}（{manifest.Id} 被跳过）");
                    continue;
                }
                entries.Add(descriptor);
            }
        }
        return new SidecarRegistry(entries);
    }

    /// <summary>把 manifest 的一条 sidecar 声明解析成描述；失败给出具体原因</summary>
    public static bool TryResolve(
        string pluginDirectory,
        PluginManifest manifest,
        PluginSidecarRef sidecar,
        out SidecarBackendDescriptor descriptor,
        out string error)
    {
        descriptor = null!;
        error = "";
        if (string.IsNullOrWhiteSpace(manifest.Id))
        {
            error = "插件缺少 id";
            return false;
        }
        if (!PluginManifest.IsValidSidecarId(sidecar.Id))
        {
            error = $"边车 id 非法：{sidecar.Id}";
            return false;
        }
        if (string.IsNullOrWhiteSpace(sidecar.Name))
        {
            error = "缺少 name";
            return false;
        }
        if (!string.Equals(sidecar.Protocol, ProtocolV1, StringComparison.Ordinal))
        {
            error = $"协议不支持：{sidecar.Protocol}（只支持 {ProtocolV1}）";
            return false;
        }
        if (string.IsNullOrWhiteSpace(sidecar.Command) || !PluginManifest.IsSafeRelativePath(sidecar.Command))
        {
            error = $"command 必须是包内相对路径：{sidecar.Command}";
            return false;
        }

        var dir = Path.GetFullPath(pluginDirectory);
        var commandPath = Path.GetFullPath(Path.Combine(dir, sidecar.Command.Replace('/', Path.DirectorySeparatorChar)));
        if (!commandPath.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            error = $"command 越出插件目录：{sidecar.Command}";
            return false;
        }
        if (!File.Exists(commandPath))
        {
            error = $"command 文件不存在：{sidecar.Command}";
            return false;
        }

        descriptor = new SidecarBackendDescriptor(
            sidecar.Id,
            sidecar.Name,
            manifest.Id,
            manifest.Name,
            sidecar.Command,
            sidecar.Args ?? [],
            sidecar.Protocol,
            dir,
            commandPath);
        return true;
    }

    /// <summary>
    /// 把描述解析成实际可执行命令：jar 用 <paramref name="javaExecutable"/> -jar 启动，
    /// 其它直接执行。manifest 里与 jar 配套写的 <c>-jar</c> 不重复传。
    /// </summary>
    public static (string Executable, IReadOnlyList<string> Args) ResolveCommand(
        SidecarBackendDescriptor descriptor,
        string? javaExecutable)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (!descriptor.RequiresJava)
            return (descriptor.CommandPath, descriptor.Args);

        if (string.IsNullOrWhiteSpace(javaExecutable))
            throw new InvalidOperationException($"边车 {descriptor.Name} 是 jar，需要可用的 Java 运行时");
        var args = new List<string> { "-jar", descriptor.CommandPath };
        foreach (var arg in descriptor.Args)
        {
            if (string.Equals(arg, "-jar", StringComparison.OrdinalIgnoreCase)) continue;
            args.Add(arg);
        }
        return (javaExecutable, args);
    }
}
