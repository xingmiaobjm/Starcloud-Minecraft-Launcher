// 反馈表单地址的安全闸门：地址由云端下发的远程配置决定，客户端不盲信。
//
// 为什么要校验：feedback_url 是"点一下就打开浏览器"的字段。远程配置一旦被篡改或配错，
// 就等于把一个任意链接塞进用户手里（钓鱼页、静默下载页）。这里只放行 https + 自有域名
// 白名单，其余一律回落到内置默认地址，并在日志里留痕。

using System.Linq;

namespace Starcloud.Core.Services;

/// <summary>反馈链接的白名单校验（纯函数，可单测）。</summary>
public static class FeedbackLink
{
    /// <summary>内置默认反馈表单（飞书问卷）。云端不配置或配置非法时用它。</summary>
    public const string Default =
        "https://starcloudfur.feishu.cn/share/base/form/shrcnMiUMtf1Z85zerHxxb6UTIe";

    /// <summary>允许的域名后缀：自有站点 + 飞书/Lark 表单。</summary>
    private static readonly string[] AllowedHostSuffixes =
    [
        "starcloudfur.cn",
        "feishu.cn",
        "larksuite.com",
    ];

    /// <summary>URL 最大长度：正常飞书表单不到 100 字符，超长基本是构造出来的。</summary>
    private const int MaxLength = 512;

    /// <summary>
    /// 校验并归一化反馈地址：合法返回原地址（去掉首尾空白），非法返回 <see cref="Default"/>。
    /// </summary>
    public static string Sanitize(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return Default;
        var text = url.Trim();
        if (text.Length > MaxLength) return Default;

        // 只认 https：http 会被中间人改写，javascript:/file: 等更是危险。
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return Default;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return Default;

        // 带用户信息（user@host）的一律拒绝：肉眼看到的域名会和真实 host 不一致。
        if (!string.IsNullOrEmpty(uri.UserInfo)) return Default;

        var host = uri.Host;
        var allowed = AllowedHostSuffixes.Any(suffix =>
            host.Equals(suffix, StringComparison.OrdinalIgnoreCase)
            || host.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase));
        return allowed ? text : Default;
    }

    /// <summary>是否是一个可打开的反馈地址（供 UI 在打开前做最后一道判断）。</summary>
    public static bool IsValid(string? url) =>
        !string.IsNullOrWhiteSpace(url)
        && string.Equals(Sanitize(url), url.Trim(), StringComparison.Ordinal);
}
