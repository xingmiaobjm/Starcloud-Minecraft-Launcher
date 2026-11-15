using Starcloud.App.Services.Contracts;
using Starcloud.App.ViewModels;

namespace Starcloud.App.Services;

/// <summary>把内容下载窗口的契约接到现有 Core 服务；具体实现只在这里出现。</summary>
internal sealed class AppContentDownloadSessionFactory(AppServices services) : IContentDownloadSessionFactory
{
    public IContentDownloadSession Create(string kind, string versionId, string? loader, string? mcVersion) =>
        new ContentDownloadDialogSession(services, kind, versionId, loader, mcVersion);
}

internal sealed class AppContentDownloadHost(AppServices services) : IContentDownloadHost
{
    public Task EnsureInitializedAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return services.Runtime.EnsureInitializedAsync();
    }

    public Task DownloadFileAsync(string url, string destFile, string? sha1, CancellationToken ct) =>
        services.Download.DownloadFileAsync(url, destFile, sha1, ct: ct);
}
