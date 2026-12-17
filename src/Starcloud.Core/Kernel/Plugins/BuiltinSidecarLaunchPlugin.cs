// 内置启动后端 · launch.sidecar：只在设置里明确选了边车（launch_sidecar_id）时才注册。
//
// 为什么按设置门控注册：内核的 IGameLaunchBackend 允许多个提供者；如果边车后端
// 在没配置时也注册，未选提供者就会变成「多义」，把默认的 launch.process 也拖下水。
// 选择边车 = 显式写 LaunchSidecarId + 在能力提供者页选中 launch.sidecar（或由后注册获胜）。

using Starcloud.Launcher.Contracts;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Core.Plugins;
using Starcloud.Core.Services;
using Starcloud.Core.Services.Launch;

namespace Starcloud.Stellaria.Kernel.Plugins;

public sealed class BuiltinSidecarLaunchPlugin(Func<LauncherSettings> settings) : PluginBase
{
    public const string PluginId = SidecarLaunchBackend.BackendId;

    public static PluginDescriptor Descriptor { get; } = new()
    {
        Id = PluginId,
        Name = "边车协议启动",
        Version = "1.0.0",
        Description = "通过插件分发的边车进程（HMCL 核心等）拼参数并启动游戏（starcloud.launch.v1）",
        Kind = PluginKind.Engine,
        Activation = PluginActivation.Eager,
        Builtin = true,
        Domains = [PluginDomains.LaunchBackend],
        Trust = PluginTrust.Verified,
        Provides = [typeof(IGameLaunchBackend)],
        Depends = LauncherContractsPlugin.DependsOn(),
        Requires = new Dictionary<string, string> { ["host.process"] = "^1.0" },
        Platforms = ["windows", "linux", "macos"],
        Permissions = ["process.spawn", "fs.read:minecraft"],
    };

    public override Task InitializeAsync(IPluginContext context, CancellationToken ct = default)
    {
        base.InitializeAsync(context, ct);
        var configured = settings().LaunchSidecarId;
        if (string.IsNullOrWhiteSpace(configured))
        {
            KernelLog.Write("sidecar", "未配置 launch_sidecar_id：launch.sidecar 不参与提供者切换");
            return Task.CompletedTask;
        }

        var registry = SidecarRegistry.Scan(LauncherPaths.PluginsDir);
        var descriptor = registry.Find(configured);
        if (descriptor is null)
        {
            KernelLog.Write("sidecar",
                $"配置的边车 {configured} 未找到（插件未安装/未启用/声明无效），launch.sidecar 不注册");
            return Task.CompletedTask;
        }

        var download = context.Kernel.Get<DownloadService>();
        var java = new JavaService(download, () => JavaService.ResolveProvider(context.Kernel));
        var installer = new InstallerService(download);

        // 需要 Java 时：走 JavaService 的提供者路由（含第三方 macOS JRE 插件），失败回落内置 Temurin
        Func<int, CancellationToken, Task<string>> ensureJava = (major, token) =>
            java.DownloadRuntimeAsync(major, null, token);

        // 边车协议 runtime.ensure 要的「游戏需要哪个 Java 主版本」：与 GameLauncher 同一套判定
        Func<LaunchRequest, CancellationToken, Task<int>> requiredGameJava = async (request, token) =>
        {
            try
            {
                var version = await installer.LoadVersionAsync(request.SharedDir, request.VersionId, token)
                    .ConfigureAwait(false);
                return JavaRequirement.Resolve(request.VersionId, version.JavaVersion);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LauncherLog.Write("sidecar", $"读取版本 {request.VersionId} 判断 Java 主版本失败，按 17 处理：{ex.Message}");
                return 17;
            }
        };

        var backend = new SidecarLaunchBackend(
            settings, registry, ensureJava, requiredGameJava, SelfUpdateService.CurrentVersion());
        context.Services.Add<IGameLaunchBackend>(backend);
        KernelLog.Write("sidecar", $"边车启动后端已注册：{descriptor.Name}（{descriptor.Id}，插件 {descriptor.PluginId}）");
        return Task.CompletedTask;
    }
}
