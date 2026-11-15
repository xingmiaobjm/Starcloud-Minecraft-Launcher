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
    public Task<PreflightReport> CheckFilesAsync(LocalVersionItem item) =>
        services.CheckVersionAsync(item);
    public Task RepairFilesAsync(LocalVersionItem item, IProgress<BatchProgress> progress,
        CancellationToken ct) => services.RepairVersionAsync(item, progress, ct);
    public Task<LocalVersionOperationSource> CaptureLocalVersionOperationAsync(LocalVersionItem item) =>
        services.CaptureLocalVersionOperationAsync(item);
    public Task ApplyLocalVersionOperationAsync(LocalVersionOperationSource source, string newId,
        bool copy, bool copyContent, bool confirmed) =>
        services.ApplyLocalVersionOperationAsync(source, newId, copy, copyContent, confirmed);
}

/// <summary>生命周期适配器。</summary>
public sealed class AppInitialization(AppServices services) : IAppInitialization
{
    public void RetryInitialization() => services.RetryInitialization();
    public Task InitializeAsync() => services.InitializeCoreAsync();
    public Task ShutdownAsync() => services.ShutdownAsync();
}

/// <summary>账户头像适配器。</summary>
public sealed class AppAccountAvatarService(AppServices services) : IAccountAvatarService
{
    public Task<byte[]?> ReadHeadAsync(StoredAccount? account) => services.ReadAccountHeadAsync(account);
}

/// <summary>页面初始化适配器。</summary>
public sealed class AppRuntimeAdapter(AppServices services) : IAppRuntime
{
    public Task EnsureInitializedAsync() => services.InitializeCoreAsync();
}
