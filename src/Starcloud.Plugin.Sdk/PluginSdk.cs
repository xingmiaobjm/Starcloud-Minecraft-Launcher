// 插件 SDK 的引用锚点：.netplug 插件只要引用本项目，就能同时拿到内核与领域契约。

namespace Starcloud.Plugin.Sdk;

/// <summary>插件 SDK 标识（版本与本仓库同源）。</summary>
public static class PluginSdk
{
    /// <summary>当前插件 API 版本（与 <c>KernelVersion.ApiVersion</c> 一致）。</summary>
    public const string ApiVersion = "2.0";

    /// <summary>插件包扩展名。</summary>
    public const string PackageExtension = ".netplug";
}
