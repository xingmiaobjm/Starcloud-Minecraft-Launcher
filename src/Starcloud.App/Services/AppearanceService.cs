using System.Threading.Tasks;
namespace Starcloud.App.Services;
public sealed class AppearanceService {
    public static string? ResolveBackgroundPath(Starcloud.Core.Services.LauncherSettings settings)
    {
        var path = settings.BackgroundMode == "file" ? settings.ResolvedBackgroundPath() : null;
        return path is not null && System.IO.File.Exists(path) ? path : null;
    }
    public void ApplyTheme(string theme, Avalonia.Controls.TopLevel? root)
    {
        if (root is null) return;
        root.RequestedThemeVariant = theme switch
        {
            "light" => Avalonia.Styling.ThemeVariant.Light,
            "dark" => Avalonia.Styling.ThemeVariant.Dark,
            _ => Avalonia.Styling.ThemeVariant.Default,
        };
    }
    public Task InitializeAsync() => Task.CompletedTask;
}
