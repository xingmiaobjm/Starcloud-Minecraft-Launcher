using Starcloud.Core.Services;

namespace Starcloud.App.Services.Contracts;

/// <summary>
/// Nova 设置页用例：设置读写、Starcloud 会话、服务商连接探测与本机许可档位读取。
/// 页面只依赖本契约，不接触 AppServices；实现由组合根在页面默认构造中提供。
/// </summary>
public interface INovaPageServices
{
    /// <summary>设置读写与变更通知（ISettingsStore 契约）。</summary>
    ISettingsStore SettingsStore { get; }

    /// <summary>Starcloud 会话能力（复用账户工作区契约）：当前会话、登录/登出与会话变更通知。</summary>
    IAccountWorkspaceService Accounts { get; }

    /// <summary>服务商连接测试：按地址与 Key 读取模型列表；HttpClient 由组合根持有，页面不直接发起网络请求。</summary>
    Task<LlmProbeResult> ProbeEndpointAsync(string address, string key, CancellationToken ct);

    /// <summary>读取本机保存的 Nova 动手许可档位（nova.permissions.json）；文件缺失返回空列表。</summary>
    Task<IReadOnlyList<NovaPermission>> ReadPermissionsAsync();
}
