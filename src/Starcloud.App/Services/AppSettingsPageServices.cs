using Starcloud.App.Services.Contracts;
using Starcloud.Core.Services;

namespace Starcloud.App.Services;

internal sealed class AppJavaRuntimeService(AppServices services) : IJavaRuntimeService
{
    public async Task<IReadOnlyList<JavaRuntime>> ListRuntimesAsync(CancellationToken ct = default,
        string? officialRuntimeDir = null) =>
        await services.Java.ListRuntimesAsync(ct, officialRuntimeDir: officialRuntimeDir);
}

internal sealed class AppSettingsEffects(AppServices services) : ISettingsEffects
{
    public void Apply(LauncherSettings settings, bool proxy)
    {
        LauncherLog.ApplyIntensity((LauncherLog.LogIntensity)settings.LogIntensity);
        if (proxy) services.Download.ApplyProxySettings();
    }
}
