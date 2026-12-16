// 内核组合根：桌面 App 与 Bridge 共用同一份插件登记表。
//
// 只登记、不启动：Plan()/Providers() 只依赖描述符，诊断命令不会因此构造重复服务。
// 需要真正运行的宿主（桌面 App）自己再 StartAsync。

using Starcloud.Core.Services;
using Starcloud.Launcher.Contracts;
using Starcloud.Stellaria.Kernel.Plugins;

namespace Starcloud.Stellaria.Kernel;

public sealed class KernelCompositionOptions
{
    public required string DataRoot { get; init; }
    public required string Platform { get; init; }
    public Action<string, string>? Log { get; init; }
    public required Func<LauncherSettings> Settings { get; init; }
    /// <summary>桌面宿主能力插件（Bridge/安卓宿主传 false）。</summary>
    public bool IncludeDesktopHost { get; init; } = true;
}

public static class KernelComposition
{
    public static KernelHost Create(KernelCompositionOptions options)
    {
        var kernel = new KernelHost(new KernelOptions
        {
            DataRoot = options.DataRoot,
            Platform = options.Platform,
            Log = options.Log,
            ContractAliases = BuildContractAliases(),
            // 宿主信任级契约：未签名插件不得注册 / 取用（需官方签名）。
            TrustedContracts = new HashSet<Type>
            {
                typeof(Contracts.IHostFileSystem),
                typeof(Contracts.IHostProcess),
                typeof(Contracts.IHostShell),
            },
            // 仅限官方签名的领域：未验签插件登记时会被内核剔除对应契约。
            OfficialOnlyContracts = PluginDomains.OfficialOnlyContracts,
            // 随包分发的官方插件带签名，可获得最高执行权限。
            AllowTrustedHostPlugins = true,
        });

        var settings = options.Settings;
        var isDesktop = options.Platform.StartsWith("windows", StringComparison.OrdinalIgnoreCase)
                        || options.Platform.StartsWith("linux", StringComparison.OrdinalIgnoreCase)
                        || options.Platform.StartsWith("macos", StringComparison.OrdinalIgnoreCase)
                        || options.Platform.StartsWith("osx", StringComparison.OrdinalIgnoreCase);

        // 启动器契约插件：所有启动器插件的前置依赖，最先登记。
        kernel.Register(LauncherContractsPlugin.Descriptor, _ => new LauncherContractsPlugin());

        if (options.IncludeDesktopHost && isDesktop)
            kernel.Register(Plugins.BuiltinHostPlugin.Descriptor, _ => new Plugins.BuiltinHostPlugin());

        kernel.Register(Plugins.BuiltinDownloadPlugin.Descriptor, _ => new Plugins.BuiltinDownloadPlugin(settings));
        kernel.Register(Plugins.BuiltinLoaderDetectionPlugin.Descriptor, _ => new Plugins.BuiltinLoaderDetectionPlugin());
        kernel.Register(Plugins.BuiltinVersionInstallPlugin.Descriptor, _ => new Plugins.BuiltinVersionInstallPlugin(settings));
        kernel.Register(Plugins.BuiltinJavaRuntimePlugin.Descriptor, _ => new Plugins.BuiltinJavaRuntimePlugin());
        kernel.Register(Plugins.BuiltinLaunchProcessPlugin.Descriptor, _ => new Plugins.BuiltinLaunchProcessPlugin());
        kernel.Register(Plugins.BuiltinSidecarLaunchPlugin.Descriptor, _ => new Plugins.BuiltinSidecarLaunchPlugin(settings));
        kernel.Register(Plugins.BuiltinVersionPlugin.Descriptor, _ => new Plugins.BuiltinVersionPlugin());
        kernel.Register(Plugins.BuiltinTranslatePlugin.Descriptor, _ => new Plugins.BuiltinTranslatePlugin());
        kernel.Register(Plugins.BuiltinIconCachePlugin.Descriptor, _ => new Plugins.BuiltinIconCachePlugin(settings));
        kernel.Register(Plugins.BuiltinProjectionPlugin.Descriptor, _ => new Plugins.BuiltinProjectionPlugin(settings));
        kernel.Register(Plugins.BuiltinProjectionEnginePlugin.Descriptor, _ => new Plugins.BuiltinProjectionEnginePlugin(settings));
        kernel.Register(Plugins.BuiltinLlmGatewayPlugin.Descriptor, _ => new Plugins.BuiltinLlmGatewayPlugin(settings));
        kernel.Register(Plugins.BuiltinSkinPlugin.Descriptor, _ => new Plugins.BuiltinSkinPlugin(new SkinLibraryService()));
        return kernel;
    }

    private static Dictionary<string, Type> BuildContractAliases()
    {
        var aliases = new Dictionary<string, Type>(StringComparer.Ordinal)
        {
            ["host.fs"] = typeof(Contracts.IHostFileSystem),
            ["host.process"] = typeof(Contracts.IHostProcess),
            ["host.shell"] = typeof(Contracts.IHostShell),
        };
        foreach (var (id, contract) in PluginDomains.Aliases) aliases[id] = contract;
        return aliases;
    }
}
