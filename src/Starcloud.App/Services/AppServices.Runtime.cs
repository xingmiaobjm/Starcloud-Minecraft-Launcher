using Starcloud.Core.Application.Contracts;
using Starcloud.Stellaria.Kernel;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Core.Plugins;
using Starcloud.Core.Services;

namespace Starcloud.App.Services;

public sealed partial class AppServices
{
    // 初始化/关闭编排与内核图状态已移入 AppBootstrap；这里只保留服务图属性的读取面。
    public KernelHost Kernel { get; internal set; } = null!;
    public PluginHost PluginHost { get; internal set; } = null!;
    public ResourceCacheService ResourceCache { get; internal set; } = null!;
    public ILoaderDetector LoaderDetector => Kernel.Get<ILoaderDetector>();
    public ILoaderOptionCatalog LoaderOptions => Kernel.Get<ILoaderOptionCatalog>();
    public IVersionInstallCoordinator VersionInstall => Kernel.Get<IVersionInstallCoordinator>();
    public IconCacheService IconCache => Kernel.Get<IconCacheService>();
    public SearchTranslationService SearchTranslation => Kernel.Get<SearchTranslationService>();
    public IProjectionLibrary ProjectionLibrary => Kernel.Get<IProjectionLibrary>();
    public IProjectionEngine Projections => Kernel.Get<IProjectionEngine>();
    public ILlmGateway LlmGateway => Kernel.Get<ILlmGateway>();
    public SkinLibraryService Skins { get; internal set; } = null!;
    public IReadOnlyDictionary<string, string> DeferredKernelPlugins => _bootstrap.DeferredKernelPlugins;

    /// <summary>Terminal, idempotent shutdown. The application lifetime owner explicitly calls this on exit.</summary>
    public Task ShutdownAsync() => _bootstrap.ShutdownAsync();
}
