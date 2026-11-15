using System.Text.Json;
using Starcloud.App.Services.Contracts;
using Starcloud.Core.Services;

namespace Starcloud.App.Services;

/// <summary>
/// 把 Nova 页与好友页的契约接到现有服务图；AppServices 的具体引用只出现在这里与页面默认构造。
/// </summary>
internal sealed class AppNovaFriendsServices(AppServices services) : INovaPageServices, IFriendsServices
{
    private static readonly HttpClient ProbeHttp = new();

    public ISettingsStore SettingsStore => services.SettingsStore;
    public IAccountWorkspaceService Accounts => services.AccountsWorkspace;

    public Task<LlmProbeResult> ProbeEndpointAsync(string address, string key, CancellationToken ct) =>
        LlmEndpoint.ProbeAsync(ProbeHttp, address, key, ct);

    // 与原 NovaPage 内联读取逐行等价：文件缺失返回空列表，空 JSON 视为损坏。
    public async Task<IReadOnlyList<NovaPermission>> ReadPermissionsAsync()
    {
        if (!File.Exists(LauncherPaths.NovaPermissionsFile)) return [];
        return JsonSerializer.Deserialize<List<NovaPermission>>(File.ReadAllText(LauncherPaths.NovaPermissionsFile))
            ?? throw new InvalidDataException();
    }
}
