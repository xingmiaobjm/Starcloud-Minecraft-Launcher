using Starcloud.App.ViewModels;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Core.Services;

namespace Starcloud.App.Services.Contracts;

/// <summary>
/// 版本详情页用例：实例配置读写、文件校验补全、live 设置与初始化入口。
/// 页面只依赖本契约，不直接持有 AppServices。
/// </summary>
public interface IVersionDetailServices
{
    IVersionManagementService VersionManagement { get; }

    /// <summary>Java 运行时扫描（含该版本官方运行时目录优先级）。</summary>
    IJavaRuntimeService Java { get; }

    /// <summary>版本备份/回档（zip 快照 + 回档前安全网）。</summary>
    VersionBackupService Backups { get; }

    /// <summary>整合包导出（Modrinth / CurseForge / MultiMC 三种格式）。</summary>
    ModPackExportService Exports { get; }

    /// <summary>识别实例加载器，导出整合包时写依赖用。</summary>
    LoaderInfo DetectLoader(string versionId);

    /// <summary>实现必须每次读取最新实例（设置更新会替换整个 LauncherSettings 引用）。</summary>
    LauncherSettings Settings { get; }

    /// <summary>检查本地内容文件是否有 Modrinth 更新；无法识别或已是最新时返回 null。</summary>
    Task<UpdateCheckResult?> CheckContentUpdateAsync(
        string filePath, string? gameVersion, string? loader, CancellationToken ct);

    /// <summary>下载检查到的更新并安装到指定版本实例。</summary>
    Task<UpdateInstallResult> ApplyContentUpdateAsync(
        string versionId, string filePath, UpdateCheckResult update, CancellationToken ct);

    /// <summary>等价原 AppServices.InitializeAsync：确保服务图与 UI 状态就绪。</summary>
    Task EnsureInitializedAsync();
}
