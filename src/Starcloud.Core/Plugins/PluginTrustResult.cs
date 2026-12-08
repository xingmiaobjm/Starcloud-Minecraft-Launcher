// 插件信任裁决结果：整包完整性 + 签名状态的合并结论。
//
// 安装、启用、加载三条路径都必须走这一个入口（PluginIntegrity.Evaluate），
// 避免"安装时验过、加载时不再验"这类绕过。

using Starcloud.Stellaria.Kernel;

namespace Starcloud.Core.Plugins;

/// <summary>插件信任裁决结果</summary>
/// <param name="State">信任状态</param>
/// <param name="Detail">说明（失败原因或签名说明）</param>
public readonly record struct PluginTrustResult(PluginTrustState State, string Detail)
{
    /// <summary>是否允许加载</summary>
    public bool CanLoad => State != PluginTrustState.Invalid;

    /// <summary>是否拿到最高执行权限（官方签名通过）</summary>
    public bool IsVerified => State == PluginTrustState.Verified;

    /// <summary>转成内核的信任等级</summary>
    public PluginTrust ToKernelTrust() => State switch
    {
        PluginTrustState.Verified => PluginTrust.Verified,
        PluginTrustState.Invalid => PluginTrust.Invalid,
        _ => PluginTrust.Unsigned,
    };
}
