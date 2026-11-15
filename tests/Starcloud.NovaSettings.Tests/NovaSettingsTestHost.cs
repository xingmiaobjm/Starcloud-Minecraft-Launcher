using System.Text.Json;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Themes.Fluent;
using Starcloud.App.Services.Contracts;
using Starcloud.Core.Services;

[assembly: AvaloniaTestApplication(typeof(Starcloud.NovaSettings.Tests.NovaSettingsTestApplication))]

namespace Starcloud.NovaSettings.Tests
{
    public sealed class NovaSettingsTestApplication : Application
    {
        public override void Initialize() => Styles.Add(new FluentTheme());
        public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<NovaSettingsTestApplication>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions());
    }
}

namespace Starcloud.App.Services
{
    // Test-only stand-in for the shared graph. It never reads or writes user settings.
    public sealed class AppServices
    {
        public static AppServices Instance { get; } = new();
        public LauncherSettings Settings { get; private set; } = new();
        public StarcloudIdService StarcloudId { get; } = new();
        public int Writes { get; private set; }
        public event Action? SettingsChanged;

        public AppServices() => SettingsStore = new TestSettingsStore(this);
        public ISettingsStore SettingsStore { get; }

        public void Reset(LauncherSettings settings) { Settings = settings; Writes = 0; }
        internal Task<LauncherSettings> ReadSettingsAsync() => Task.FromResult(Clone(Settings));
        internal Task UpdateSettingsAsync(Action<LauncherSettings> update)
        {
            var candidate = Clone(Settings); update(candidate); Settings = candidate; Writes++;
            SettingsChanged?.Invoke(); return Task.CompletedTask;
        }
        private static LauncherSettings Clone(LauncherSettings value) =>
            JsonSerializer.Deserialize<LauncherSettings>(JsonSerializer.Serialize(value))!;

        /// <summary>页面测试用设置契约：只维护内存状态，不碰用户磁盘。</summary>
        private sealed class TestSettingsStore(AppServices owner) : ISettingsStore
        {
            public LauncherSettings Current => owner.Settings;
            public event Action? Changed
            {
                add => owner.SettingsChanged += value;
                remove => owner.SettingsChanged -= value;
            }
            public Task<LauncherSettings> ReadAsync() => owner.ReadSettingsAsync();
            public Task UpdateAsync(Action<LauncherSettings> update) => owner.UpdateSettingsAsync(update);
            public Task SaveSelectionAsync(string root, string instanceId)
            {
                owner.Settings.LastVersion = instanceId;
                return Task.CompletedTask;
            }
            public Task SelectAccountAsync(string mode, string? uuid) => Task.CompletedTask;
            public Task ChangeDirectoryAsync(string path)
            {
                owner.Settings.DotMinecraft = path;
                return Task.CompletedTask;
            }
            public Task SetHomeModeAsync(string mode) => Task.CompletedTask;
        }
    }
}
