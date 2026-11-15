using Starcloud.Core.Services;

namespace Starcloud.App.Services.Contracts;

/// <summary>设置读写用例：页面不直接碰 AppServices 的磁盘细节。</summary>
public interface ISettingsStore
{
    LauncherSettings Current { get; }
    event Action? Changed;

    Task<LauncherSettings> ReadAsync();
    Task UpdateAsync(Action<LauncherSettings> update);
    Task SaveSelectionAsync(string root, string instanceId);
    Task SelectAccountAsync(string mode, string? uuid);
    Task ChangeDirectoryAsync(string path);
    Task SetHomeModeAsync(string mode);
}
