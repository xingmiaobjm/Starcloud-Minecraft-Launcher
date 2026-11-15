using Starcloud.Core.Services;

namespace Starcloud.App.Services.Contracts;

/// <summary>
/// 好友页用例：服务初始化与 Starcloud 会话订阅。
/// 会话能力复用 <see cref="IAccountWorkspaceService"/>（CurrentSession/SessionChanged/EnsureInitializedAsync），不另造契约。
/// </summary>
public interface IFriendsServices
{
    /// <summary>Starcloud 会话能力（复用账户工作区契约）。</summary>
    IAccountWorkspaceService Accounts { get; }
}
