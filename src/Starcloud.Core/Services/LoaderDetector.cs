// 兼容壳：新调用点应使用 ILoaderDetector（系统插件 starcloud.loader-detection）。
// 这里保留旧的静态入口，内部委托给第二代识别器，避免两份识别逻辑继续漂移。

using Starcloud.Core.Services.Loaders;

namespace Starcloud.Core.Services;

public static class LoaderDetector
{
    /// <summary>返回 (加载器, MC 版本)；识别不出加载器时 Loader = "vanilla"。</summary>
    public static (string Loader, string? McVersion) Detect(string dotMc, string versionId)
    {
        var info = new SecondGenerationLoaderDetector().Detect(dotMc, versionId);
        return (info.Kind, info.McVersion);
    }
}
