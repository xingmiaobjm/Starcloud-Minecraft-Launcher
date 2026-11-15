using Starcloud.App.Services.Contracts;
using Starcloud.App.ViewModels;

namespace Starcloud.App.Services;

/// <summary>把存档库页面的契约接到现有服务；AppServices 与 LauncherUi 的具体引用只在这里出现。</summary>
internal sealed class AppSavesLibraryServices(AppServices services) : ISavesLibraryServices
{
    public ISettingsStore Settings => services.SettingsStore;

    public Func<SavesLibraryOperations> Operations => () => new SavesLibraryOperations(services.Manifest);

    public Func<Task> RefreshLauncher => async () =>
    {
        await LauncherUi.State.InitializeAsync();
        if (!LauncherUi.State.IsInitialized)
            throw new InvalidOperationException(LauncherUi.State.ErrorText ?? "启动器服务尚未初始化。");
    };
}
