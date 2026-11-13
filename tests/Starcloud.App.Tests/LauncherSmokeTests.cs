using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Starcloud.App;
using Starcloud.App.Services;
using Starcloud.App.Views;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(Starcloud.App.Tests.TestAppBuilder))]

namespace Starcloud.App.Tests;

public static class TestAppBuilder
{
    public static string TestRoot { get; } = Path.Combine(Path.GetTempPath(), "stellaria-launcher-tests", Guid.NewGuid().ToString("N"));
    public static AppBuilder BuildAvaloniaApp()
    {
        var data = Path.Combine(TestRoot, "data");
        var game = Path.Combine(TestRoot, "minecraft");
        Directory.CreateDirectory(data);
        var version = Path.Combine(game, "versions", "1.20.1");
        Directory.CreateDirectory(version);
        File.WriteAllText(Path.Combine(version, "1.20.1.json"), "{\"id\":\"1.20.1\",\"type\":\"release\",\"mainClass\":\"net.minecraft.client.main.Main\"}");
        File.WriteAllText(Path.Combine(data, "launcher.settings.json"),
            System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object> { ["dot_minecraft"] = game, ["last_version"] = "1.20.1" }));
        Environment.SetEnvironmentVariable("STARCLOUD_DATA_DIR", data);
        return AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }
}

public class LauncherSmokeTests
{
    [AvaloniaFact]
    public async Task Every_shell_route_loads_its_production_page_and_can_return_home()
    {
        var window = new MainWindow();
        try
        {
            window.Show();
            await AppServices.InitializeAsync();
            foreach (var route in new[] { "Home", "Versions", "Download", "Saves", "Friends", "Lab", "Projections", "Running", "Accounts", "Plugins", "Nova", "Logs", "Settings" })
            {
                window.NavigateToPage(route);
                window.UpdateLayout();
                await Task.Delay(60);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(route, window.CurrentPage);
                Assert.IsAssignableFrom<UserControl>(window.FindControl<ContentControl>("PageHost")!.Content);
                var snapshotDirectory = Environment.GetEnvironmentVariable("STELLARIA_VISUAL_OUTPUT_DIR");
                if (!string.IsNullOrWhiteSpace(snapshotDirectory))
                {
                    Directory.CreateDirectory(snapshotDirectory);
                    using var snapshot = new Avalonia.Media.Imaging.RenderTargetBitmap(
                        new PixelSize((int)(window.Bounds.Width * 1.5), (int)(window.Bounds.Height * 1.5)), new Vector(144, 144));
                    snapshot.Render(window);
                    snapshot.Save(Path.Combine(snapshotDirectory, route.ToLowerInvariant() + ".png"));
                }
            }
            window.NavigateToPage("Home");
            Assert.Equal("Home", window.CurrentPage);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Shell_Loads_Real_Local_Data_And_Navigates_Without_Replacing_Pages_With_Text()
    {
        var window = new MainWindow();
        try
        {
            window.Show();
            await AppServices.InitializeAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Home", window.CurrentPage);
            Assert.Single(AppServices.Instance.State.InstalledVersions);
            Assert.Equal("1.20.1", AppServices.Instance.State.InstalledVersions[0].Id);
            var home = Assert.Single(window.GetVisualDescendants().OfType<HomePage>());
            window.NavigateToPage("Versions");
            window.UpdateLayout();
            Assert.Single(window.GetVisualDescendants().OfType<VersionsPage>());
            window.NavigateToPage("Home");
            window.UpdateLayout();
            Assert.Same(home, Assert.Single(window.GetVisualDescendants().OfType<HomePage>()));
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("欢迎使用 Starcloud Launcher") == true);
        }
        finally { window.Close(); }
    }
}
