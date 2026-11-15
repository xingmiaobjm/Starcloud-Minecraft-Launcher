using Starcloud.App.ViewModels;

namespace Starcloud.App.Services.Contracts;

/// <summary>
/// 存档库页面的用例边界：VM 只依赖本契约，不接触 AppServices；
/// 实现 <see cref="Starcloud.App.Services.AppSavesLibraryServices"/> 由组合根在默认构造一行里提供。
/// 启动/版本列表等 UI 状态读取（LauncherUi.State）属已知遗留，暂不走契约。
/// </summary>
public interface ISavesLibraryServices
{
    /// <summary>设置存取：Current 每次取到最新设置（UpdateAsync 后引用被整体替换），Changed 在设置落盘后触发重扫。</summary>
    ISettingsStore Settings { get; }

    /// <summary>存档操作工厂；适配器按 () => new SavesLibraryOperations(services.Manifest) 提供，与原直连写法等价。</summary>
    Func<SavesLibraryOperations> Operations { get; }

    /// <summary>扫描前的启动器就绪门：确保 LauncherUi.State 已初始化，未就绪时抛「启动器服务尚未初始化。」。</summary>
    Func<Task> RefreshLauncher { get; }
}
