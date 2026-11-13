using System.Text.Json;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Themes.Fluent;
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
        public void Reset(LauncherSettings settings) { Settings = settings; Writes = 0; }
        internal Task<LauncherSettings> ReadSettingsAsync() => Task.FromResult(Clone(Settings));
        internal Task UpdateSettingsAsync(Action<LauncherSettings> update)
        {
            var candidate = Clone(Settings); update(candidate); Settings = candidate; Writes++;
            SettingsChanged?.Invoke(); return Task.CompletedTask;
        }
        private static LauncherSettings Clone(LauncherSettings value) =>
            JsonSerializer.Deserialize<LauncherSettings>(JsonSerializer.Serialize(value))!;
    }
}
