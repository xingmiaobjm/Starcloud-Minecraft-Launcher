// 内核 · 插件信任等级与能力裁决。
//
// 核心结论（与 README 一致）：**内核不设「内置插件」特权等级**。
// 随启动器分发和用户自行安装的插件走同一套描述、依赖与权限规则；
// 区别只在**签名状态**：
//
//   · 通过星云创新官方签名校验的插件 → 最高执行权限（可申请宿主信任插件才有的能力）
//   · 未签名 / 未知密钥            → 按「第三方未验证」处理，只能用白名单内能力
//   · 签名与内容不一致              → 拒绝加载（PluginTrustState.Invalid 由宿主裁决）
//
// 「内置」只是**分发方式**（编译期随包登记），不是信任凭据。
// 签名校验由宿主（桌面 / Bridge / 安卓）负责——内核不接触私钥，也不做密码学。

using System.Collections.Frozen;

namespace Starcloud.Stellaria.Kernel;

/// <summary>插件包的信任状态（宿主验签后告诉内核）</summary>
public enum PluginTrust
{
    /// <summary>未签名 / 未知密钥：按第三方未验证处理</summary>
    Unsigned,

    /// <summary>通过官方签名校验：可获得最高执行权限</summary>
    Verified,

    /// <summary>签名与内容不一致：宿主必须拒绝加载</summary>
    Invalid,
}

/// <summary>能力分类：决定一个插件最多能碰到什么</summary>
public enum PluginCapability
{
    /// <summary>普通能力：白名单内、需用户授权</summary>
    Standard,

    /// <summary>宿主信任能力：只有官方签名插件可用（如宿主文件系统、进程、剪贴板）</summary>
    Trusted,
}

/// <summary>能力裁决表：能力名 → 分类</summary>
public sealed class PluginTrustPolicy
{
    /// <summary>默认裁决表</summary>
    public static PluginTrustPolicy Default { get; } = new();

    /// <summary>
    /// 「宿主信任」能力名（按前缀匹配，冒号分层）。
    /// 只有 <c>host.*</c> 属于这一类——它们是"与操作系统打交道"的能力
    /// （文件系统、进程、外壳、剪贴板、JNI……），未签名插件一律拿不到。
    /// <c>launcher:*</c> 是插件面向的白名单能力，由用户授权，不属于宿主信任级。
    /// </summary>
    private static readonly string[] TrustedPrefixes =
    [
        "host.fs",
        "host.process",
        "host.shell",
        "host.registry",
        "host.clipboard",
        "host.tray",
        "host.notify",
        "host.input",
        "host.jni",
        "host.surface",
        "host.webview",
    ];

    private readonly Dictionary<string, PluginCapability> _capabilities = new(StringComparer.Ordinal);

    /// <summary>声明一个能力属于哪一类</summary>
    public PluginTrustPolicy Declare(string capability, PluginCapability level)
    {
        _capabilities[capability] = level;
        return this;
    }

    /// <summary>该能力属于哪一类（未声明 → Standard）</summary>
    public PluginCapability Classify(string capability)
    {
        if (_capabilities.TryGetValue(capability, out var level)) return level;
        foreach (var prefix in TrustedPrefixes)
            if (capability.StartsWith(prefix, StringComparison.Ordinal))
                return PluginCapability.Trusted;
        return PluginCapability.Standard;
    }

    /// <summary>该能力是否需要宿主信任（官方签名）才能使用</summary>
    public bool RequiresTrustedHost(string capability) =>
        Classify(capability) == PluginCapability.Trusted;
}

/// <summary>
/// 插件上下文里的权限视图：宿主在激活时把「签名状态 + 声明的权限」交给内核，
/// 内核据此算出这个插件**实际拿到的**权限集合。
/// </summary>
public sealed class PluginGrant
{
    /// <summary>签名状态</summary>
    public PluginTrust Trust { get; init; } = PluginTrust.Unsigned;

    /// <summary>插件清单里声明的权限</summary>
    public IReadOnlyCollection<string> Declared { get; init; } = [];

    /// <summary>裁决表（决定哪些能力需要宿主信任）</summary>
    public PluginTrustPolicy Policy { get; init; } = PluginTrustPolicy.Default;

    /// <summary>宿主是否允许该插件以"最高执行权限"运行（官方签名 + 宿主开关）</summary>
    public bool AllowTrustedHost { get; init; }

    /// <summary>
    /// 算出实际授予的权限：
    /// 未签名插件拿不到「宿主信任」级能力，只能用自己声明的白名单能力。
    /// </summary>
    public IReadOnlyCollection<string> Resolve()
    {
        if (Trust == PluginTrust.Invalid)
            return Array.Empty<string>();

        var granted = new List<string>();
        foreach (var permission in Declared)
        {
            if (string.IsNullOrWhiteSpace(permission)) continue;
            if (permission == "*")
            {
                // 通配符只对宿主信任插件有意义；未签名插件拿 "*" 等于全权，
                // 那正是「内置即全权」的老漏洞，不能靠它绕过裁决。
                if (AllowTrustedHost) granted.Add(permission);
                continue;
            }
            if (Policy.RequiresTrustedHost(permission) && !AllowTrustedHost) continue;
            granted.Add(permission);
        }
        return granted.Distinct(StringComparer.Ordinal).ToFrozenSet(StringComparer.Ordinal);
    }

    /// <summary>该插件是否拿到宿主信任能力</summary>
    public bool IsTrustedHost => Trust == PluginTrust.Verified && AllowTrustedHost;

    /// <summary>
    /// 该插件能否使用某项能力。
    /// 通过官方签名校验的插件拥有**最高执行权限**，不必逐项声明；
    /// 其它插件只能用自己声明过、且未被裁决剔除的能力。
    /// </summary>
    public bool CanUse(string capability) =>
        IsTrustedHost || Resolve().Contains(capability);
}
