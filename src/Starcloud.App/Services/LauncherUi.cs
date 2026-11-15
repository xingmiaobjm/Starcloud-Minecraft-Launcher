using Starcloud.App.Services.Contracts;
using Starcloud.App.ViewModels;

namespace Starcloud.App.Services;

/// <summary>
/// UI 组合根：LauncherViewModel 属于界面层，不再由 AppServices 服务图创建/持有。
/// 这样 Core/服务容器不会反向依赖 Avalonia ViewModel；页面后续可逐步改为构造注入。
/// </summary>
public static class LauncherUi
{
    private static LauncherViewModel? _state;
    private static readonly object Gate = new();

    public static LauncherViewModel State =>
        _state ?? throw new InvalidOperationException("LauncherUi 尚未初始化。");

    /// <summary>账户页面使用的契约入口；不暴露 AppServices 的 concrete 服务。</summary>
    public static IAccountWorkspaceService Accounts => AppServices.Instance.AccountsWorkspace;

    /// <summary>版本行重命名/复制等 CRUD 契约入口；控件不直接持有 AppServices。</summary>
    public static IVersionManagementService VersionManagement => AppServices.Instance.VersionManagement;

    public static LauncherViewModel EnsureCreated(AppServices services)
    {
        lock (Gate)
            return _state ??= new LauncherViewModel(
                services.SettingsStore,
                services.Snapshots,
                services.VersionManagement,
                services.LaunchCoordinator,
                services.Initialization,
                services.AccountAvatars);
    }
}
