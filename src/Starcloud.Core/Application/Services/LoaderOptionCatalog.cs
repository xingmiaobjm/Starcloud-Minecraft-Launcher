using Starcloud.Core.Application.Contracts;
using Starcloud.Core.Services;

namespace Starcloud.Core.Application.Services;

/// <summary>
/// 加载器构建目录：先读本地缓存，再由 UI 调 FetchAsync 刷新。
/// 网络失败时保留缓存，避免一次超时把已有列表清空。
/// </summary>
public sealed class LoaderOptionCatalog : ILoaderOptionCatalog
{
    private static readonly (string Kind, string Name)[] Kinds =
    [
        ("forge", "Forge"),
        ("neoforge", "NeoForge"),
        ("fabric", "Fabric"),
        ("quilt", "Quilt"),
        ("legacyfabric", "Legacy Fabric"),
    ];

    private readonly Func<LauncherSettings> _settings;
    private readonly ForgeInstallerService _forge;
    private readonly FabricService _fabric;

    public LoaderOptionCatalog(Func<LauncherSettings> settings,
        ForgeInstallerService forge, FabricService fabric)
    {
        _settings = settings;
        _forge = forge;
        _fabric = fabric;
    }

    public IReadOnlyList<LoaderOption> ReadCached(string mcVersion)
    {
        var dotMc = _settings().DotMinecraft;
        return Kinds.Select(k => new LoaderOption(
            k.Kind, k.Name,
            LoaderBuildCache.Read(dotMc, k.Kind, mcVersion))).ToList();
    }

    public async Task<IReadOnlyList<LoaderOption>> FetchAsync(string mcVersion, CancellationToken ct = default)
    {
        const int timeoutMs = 8000;
        var cached = ReadCached(mcVersion).ToDictionary(o => o.Kind, o => o.Builds);

        var forgeTask = SafeAsync(() => WithTimeout(() => _forge.ListForgeBuildsAsync(mcVersion, ct), timeoutMs));
        var neoTask = SafeAsync(() => WithTimeout(() => _forge.ListNeoForgeBuildsAsync(mcVersion, ct), timeoutMs));
        var fabricTask = SafeAsync(() => ListFabricAsync(mcVersion, timeoutMs, ct));
        var quiltTask = SafeAsync(() => ListQuiltAsync(mcVersion, timeoutMs, ct));
        var legacyFabricTask = SafeAsync(() => ListLegacyFabricAsync(mcVersion, timeoutMs, ct));
        await Task.WhenAll(forgeTask, neoTask, fabricTask, quiltTask, legacyFabricTask);

        var fetched = new Dictionary<string, List<LoaderBuild>>
        {
            ["forge"] = forgeTask.Result,
            ["neoforge"] = neoTask.Result,
            ["fabric"] = fabricTask.Result,
            ["quilt"] = quiltTask.Result,
            ["legacyfabric"] = legacyFabricTask.Result,
        };

        var dotMc = _settings().DotMinecraft;
        return Kinds.Select(k =>
        {
            var list = fetched[k.Kind];
            if (list.Count == 0)
                return new LoaderOption(k.Kind, k.Name, cached.GetValueOrDefault(k.Kind) ?? []);
            LoaderBuildCache.Write(dotMc, k.Kind, mcVersion, list);
            return new LoaderOption(k.Kind, k.Name, list);
        }).ToList();
    }

    private async Task<List<LoaderBuild>> ListFabricAsync(string mcVersion, int timeoutMs, CancellationToken ct)
    {
        var loaders = await WithTimeout(() => _fabric.ListLoadersAsync(mcVersion, ct), timeoutMs);
        return loaders.Select(l => new LoaderBuild(l.Version,
            l.Loader.Stable ? null : "预览版", l.Loader.Stable)).ToList();
    }

    /// <summary>Legacy Fabric 独立入口：不再借 Fabric 列表为空时隐式回退。</summary>
    private async Task<List<LoaderBuild>> ListLegacyFabricAsync(string mcVersion, int timeoutMs, CancellationToken ct)
    {
        var loaders = await WithTimeout(() => _fabric.ListLegacyLoadersAsync(mcVersion, ct), timeoutMs);
        return loaders.Select(l => new LoaderBuild(l.Version,
            l.Loader.Stable ? null : "预览版", l.Loader.Stable)).ToList();
    }

    private async Task<List<LoaderBuild>> ListQuiltAsync(string mcVersion, int timeoutMs, CancellationToken ct)
    {
        var loaders = await WithTimeout(() => _fabric.ListQuiltLoadersAsync(mcVersion, ct), timeoutMs);
        return loaders.Select(l => new LoaderBuild(l.Version,
            l.Loader.Stable ? null : "预览版", l.Loader.Stable)).ToList();
    }

    private static async Task<List<LoaderBuild>> SafeAsync(Func<Task<List<LoaderBuild>>> work)
    {
        try { return await work(); }
        catch { return []; }
    }

    private static async Task<T> WithTimeout<T>(Func<Task<T>> work, int timeoutMs)
    {
        using var cts = new CancellationTokenSource();
        var task = work();
        var finished = await Task.WhenAny(task, Task.Delay(timeoutMs, cts.Token));
        if (finished != task) throw new TimeoutException($"拉取超过 {timeoutMs}ms");
        cts.Cancel();
        return await task;
    }
}
