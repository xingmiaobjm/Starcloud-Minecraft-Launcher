using Starcloud.Core.Services;

namespace Starcloud.App.Services.Contracts;

/// <summary>
/// 账户工作区用例：账户列表、登录会话与持久化变更。
/// 页面和 ViewModel 只依赖本契约，不直接操作 AccountStore/StarcloudIdService。
/// </summary>
public interface IAccountWorkspaceService
{
    Task EnsureInitializedAsync();
    IReadOnlyList<StoredAccount> Accounts { get; }
    StoredAccount? Find(string uuid);
    AccountSession? GetSession(string uuid);
    StarcloudSession? CurrentSession { get; }
    event Action? SessionChanged;

    Task LoginStarcloudAsync(string id, string password, CancellationToken ct);

    /// <summary>申请浏览器授权登录的设备码（不传密码，全程在浏览器完成）。</summary>
    Task<DeviceCodeTicket> RequestStarcloudDeviceCodeAsync(string? clientVersion, CancellationToken ct = default);

    /// <summary>轮询设备码直到用户确认；成功后会话已落盘。</summary>
    Task<StarcloudSession> PollStarcloudDeviceLoginAsync(DeviceCodeTicket ticket, CancellationToken ct = default);

    void LogoutStarcloud();

    /// <summary>发送 Starcloud ID 注册验证码；返回服务端建议的重发冷却秒数。</summary>
    Task<int> SendStarcloudEmailCodeAsync(string email, CancellationToken ct = default);

    /// <summary>注册新的 Starcloud ID（验证码先经邮箱发送）。</summary>
    Task RegisterStarcloudAsync(string id, string password, string email, string code, CancellationToken ct = default);

    Task<StoredAccount> AddOfflineAsync(string username);
    Task<StoredAccount> SaveMicrosoftLoginAsync(MicrosoftAuthService.LoginResult login);
    Task<StoredAccount> SaveExternalLoginAsync(YggServer server, string alias, YggAuthResult login);
    Task<bool> SetDefaultAsync(string uuid);
    Task<bool> RemoveAsync(string uuid);
    Task<bool> SetSkinAsync(string uuid, string? skinId, string? model);

    /// <summary>账户持久化变更后触发；UI 用它刷新首页/列表，不依赖具体服务。</summary>
    event Action? Changed;
}
