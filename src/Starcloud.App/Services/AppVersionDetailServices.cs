using Starcloud.App.Services.Contracts;
using Starcloud.App.ViewModels;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Core.Services;

namespace Starcloud.App.Services;

/// <summary>版本详情页契约适配器：组合根知道 concrete 服务，页面只认契约。</summary>
internal sealed class AppVersionDetailServices(AppServices services) : IVersionDetailServices
{
    public IVersionManagementService VersionManagement => services.VersionManagement;
    public IJavaRuntimeService Java => services.JavaRuntimes;
    public VersionBackupService Backups { get; } = new();

    private ModPackExportService? _exports;
    public ModPackExportService Exports => _exports ??= new ModPackExportService(
        new ModrinthService(services.Download, services.ResourceCache),
        new CurseForgeService(services.Download, () => services.Settings, services.ResourceCache));

    public LoaderInfo DetectLoader(string versionId) =>
        services.Kernel.Get<ILoaderDetector>().Detect(services.Settings.DotMinecraft, versionId);

    // getter 直读：AppServices.Settings 在每次更新后替换实例，缓存引用会读到过期数据。
    public LauncherSettings Settings => services.Settings;

    public Task<UpdateCheckResult?> CheckContentUpdateAsync(
        string filePath, string? gameVersion, string? loader, CancellationToken ct) =>
        services.ContentLibrary.CheckUpdateAsync(
            filePath, GameVersionFilter.OrNull(gameVersion), NormalizeLoader(loader), ct);

    public Task<UpdateInstallResult> ApplyContentUpdateAsync(
        string versionId, string filePath, UpdateCheckResult update, CancellationToken ct) =>
        services.ContentLibrary.InstallUpdateAsync(versionId, filePath, update, ct);

    // Modrinth 只认 fabric/quilt/forge/neoforge；分支加载器按兼容面归类，其它加载器无法在 Modrinth 反查。
    private static string? NormalizeLoader(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" or "vanilla" => null,
        "legacyfabric" or "ornithe" or "babric" => "fabric",
        "cleanroom" => "forge",
        "liteloader" or "optifine" or "rift" => null,
        var other => other,
    };

    public Task EnsureInitializedAsync() => LauncherUi.EnsureCreated(services).InitializeAsync();
}
