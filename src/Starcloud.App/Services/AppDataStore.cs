using System.Text.Json;
using Starcloud.Core.Services;

namespace Starcloud.App.Services;

/// <summary>
/// 应用数据层：设置文件的校验/原子写和跨服务磁盘串行化。
/// AppServices 保留同名包装方法，页面与测试的调用面不变。
/// </summary>
internal sealed class AppDataStore(SemaphoreSlim gate)
{
    public LauncherSettings Settings { get; set; } = new();

    // 测试 seam：暴露磁盘串行化闸门，替代对 AppServices._diskGate 的反射。
    internal SemaphoreSlim Gate => gate;

    /// <summary>在 Core 的容错加载器覆盖原文件之前先验证结构。</summary>
    public void Load()
    {
        ValidateJsonFile(LauncherPaths.SettingsFile, JsonValueKind.Object);
        ValidateJsonFile(LauncherPaths.AccountsFile, JsonValueKind.Array);
        Settings = LauncherSettings.Load();
    }

    public Task<LauncherSettings> ReadSettingsAsync() => OnDiskAsync(() =>
        JsonSerializer.Deserialize<LauncherSettings>(
            JsonSerializer.Serialize(Settings, SettingsJson.Options), SettingsJson.Options)!);

    public async Task UpdateSettingsAsync(Action<LauncherSettings> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        await OnDiskAsync(() =>
        {
            var candidate = JsonSerializer.Deserialize<LauncherSettings>(
                JsonSerializer.Serialize(Settings, SettingsJson.Options), SettingsJson.Options)!;
            update(candidate);
            Directory.CreateDirectory(LauncherPaths.DataDir);
            var temporary = LauncherPaths.SettingsFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, JsonSerializer.Serialize(candidate, SettingsJson.Options));
                File.Move(temporary, LauncherPaths.SettingsFile, true);
                Settings = candidate;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }).ConfigureAwait(false);
    }

    internal Task OnDiskAsync(Action action) => OnDiskAsync(() => { action(); return true; });

    internal Task<T> OnDiskAsync<T>(Func<T> action) => Task.Run(async () =>
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try { return action(); }
        finally { gate.Release(); }
    });

    internal Task<T> OnDiskAsync<T>(Func<Task<T>> action) => Task.Run(async () =>
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try { return await action().ConfigureAwait(false); }
        finally { gate.Release(); }
    });

    internal static InstanceSettingsStore ReadProfiles(string root)
    {
        ValidateJsonFile(Path.Combine(root, "starcloud", "version-settings.json"), JsonValueKind.Object);
        return new InstanceSettingsStore(root);
    }

    internal static void ValidateJsonFile(string path, JsonValueKind expected)
    {
        if (!File.Exists(path)) return;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var json = document.RootElement;
            if (json.ValueKind != expected) throw new JsonException("JSON 根节点类型不正确");
            // Validate field types too: Core otherwise catches deserialization errors and
            // returns defaults, which would overwrite the original data on the next save.
            if (PlatformInfo.PathComparer.Equals(path, LauncherPaths.SettingsFile))
                _ = json.Deserialize<LauncherSettings>();
            else if (PlatformInfo.PathComparer.Equals(path, LauncherPaths.AccountsFile))
                _ = json.Deserialize<List<StoredAccount>>();
            else if (json.TryGetProperty("profiles", out var profiles))
            {
                if (profiles.ValueKind != JsonValueKind.Object) throw new JsonException("profiles 必须为对象");
                foreach (var profile in profiles.EnumerateObject())
                    if (profile.Value.ValueKind != JsonValueKind.Null) _ = profile.Value.Deserialize<VersionProfile>();
            }
        }
        catch (JsonException ex) { throw new InvalidDataException($"数据文件无法解析，原文件已保留：{path}。{ex.Message}", ex); }
    }
}
