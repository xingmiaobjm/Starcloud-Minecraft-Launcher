using Starcloud.App.Services.Contracts;
using Starcloud.App.ViewModels;
using Starcloud.Core.Services;

namespace Starcloud.App.Services;

/// <summary>ISettingsStore 适配器：保留 AppServices 现有的磁盘串行与 JSON 校验。</summary>
public sealed class AppSettingsStore(AppServices services) : ISettingsStore
{
    public LauncherSettings Current => services.Settings;

    public event Action? Changed
    {
        add => services.SettingsChanged += value;
        remove => services.SettingsChanged -= value;
    }

    public Task<LauncherSettings> ReadAsync() => services.ReadSettingsAsync();
    public Task UpdateAsync(Action<LauncherSettings> update) => services.UpdateSettingsAsync(update);
    public Task SaveSelectionAsync(string root, string instanceId) =>
        services.SaveSelectionAsync(root, instanceId);
    public Task SelectAccountAsync(string mode, string? uuid) =>
        services.SelectAccountAsync(mode, uuid);
    public Task ChangeDirectoryAsync(string path) => services.ChangeDirectoryAsync(path);
    public Task SetHomeModeAsync(string mode) => services.SetHomeModeAsync(mode);
}

/// <summary>快照适配器：UI 不直接调用 AppServices.ReadSnapshotAsync。</summary>
public sealed class AppVersionSnapshotService(AppServices services) : IVersionSnapshotService
{
    public Task<LauncherSnapshot> GetAsync() => services.ReadSnapshotAsync();
}

/// <summary>本地版本 CRUD 适配器。</summary>
public sealed class AppVersionManagementService(AppServices services) : IVersionManagementService
{
    public Task DeleteAsync(LocalVersionItem item) => services.DeleteVersionAsync(item);
    public Task<VersionProfile> ReadProfileAsync(LocalVersionItem item) => services.ReadVersionProfileAsync(item);
    public Task UpdateProfileAsync(LocalVersionItem item, Action<VersionProfile> update) =>
        services.UpdateVersionProfileAsync(item, update);
    public Task SetFlagAsync(LocalVersionItem item, bool favorite) =>
        services.SetVersionFlagAsync(item, favorite);
}
