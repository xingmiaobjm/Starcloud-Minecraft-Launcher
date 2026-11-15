using Starcloud.App.Services.Contracts;
using Starcloud.App.ViewModels;
using Starcloud.Core.Services;

namespace Starcloud.App.Services;

/// <summary>版本详情页契约适配器：组合根知道 concrete 服务，页面只认契约。</summary>
internal sealed class AppVersionDetailServices(AppServices services) : IVersionDetailServices
{
    public IVersionManagementService VersionManagement => services.VersionManagement;
    public IJavaRuntimeService Java => services.JavaRuntimes;

    // getter 直读：AppServices.Settings 在每次更新后替换实例，缓存引用会读到过期数据。
    public LauncherSettings Settings => services.Settings;

    public Task EnsureInitializedAsync() => LauncherUi.EnsureCreated(services).InitializeAsync();
}
