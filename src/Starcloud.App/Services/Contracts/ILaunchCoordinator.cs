using Starcloud.App.ViewModels;

namespace Starcloud.App.Services.Contracts;

/// <summary>一次启动的结果：进程 id 与是否已经退出。</summary>
public sealed record LaunchStarted(int Pid, bool HasExited);

/// <summary>
/// UI 侧启动用例：账户解析、预检补全、Java/参数、进程拉起、退出观测都在实现里完成。
/// ViewModel 只依赖这个契约，不直接调用 GameLauncher/Preflight。
/// </summary>
public interface ILaunchCoordinator
{
    event Action<LocalVersionItem, int, string>? GameExited;

    Task<LaunchStarted> LaunchAsync(
        LocalVersionItem item,
        string mode,
        string? uuid,
        IProgress<string> progress,
        CancellationToken ct);
}
