// 启动器契约插件：把启动器领域契约从通用内核拆出，作为所有启动器插件的前置依赖。
//
// 内核只保留纯插件机制；启动档案 / 渲染后端 / 渲染器目录 / 输入映射这些启动器契约
// 定义在本插件里。所有启动器插件（内置与外部）通过 Depends 依赖本插件，保证契约
// 先于实现可用。

using Starcloud.Stellaria.Kernel;

namespace Starcloud.Launcher.Contracts;

/// <summary>启动器契约插件（无实现，只承载契约定义与依赖锚点）。</summary>
public sealed class LauncherContractsPlugin : PluginBase
{
    public const string PluginId = "starcloud.launcher-contracts";
    public const string PluginVersion = "1.0.0";

    public static PluginDescriptor Descriptor { get; } = new()
    {
        Id = PluginId,
        Name = "启动器契约",
        Version = PluginVersion,
        Description = "启动器公共契约（启动档案 / 渲染后端 / 渲染器目录 / 输入映射），所有启动器插件的前置依赖",
        Kind = PluginKind.Engine,
        Activation = PluginActivation.Eager,
        Builtin = true,
        Trust = PluginTrust.Verified,
        Platforms = [PluginPlatforms.Any],
    };

    /// <summary>返回包含启动器契约插件依赖的 Depends 表；附加依赖原样并入。</summary>
    public static Dictionary<string, string> DependsOn(params (string Id, string Range)[] extra)
    {
        var depends = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [PluginId] = "^" + PluginVersion,
        };
        foreach (var (id, range) in extra)
            depends[id] = range;
        return depends;
    }
}
