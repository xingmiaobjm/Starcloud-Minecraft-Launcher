using System.Threading.Tasks;
namespace Starcloud.App.Services;
public sealed record BuiltinWallpaper(string Id, string Name, string FileName, bool PreferDark);

public sealed class AppearanceService {
    public static IReadOnlyList<BuiltinWallpaper> Wallpapers { get; } =
    [
        new("aurora", "极光", "aurora.jpg", true),
        new("nebula", "星云", "nebula.jpg", true),
        new("midnight", "子夜", "midnight.jpg", true),
        new("dawn", "破晓", "dawn.jpg", false),
        new("mist", "晨雾", "mist.jpg", false),
        new("sand", "暖沙", "sand.jpg", false),
    ];
    public static BuiltinWallpaper? FindWallpaper(string? id) => Wallpapers.FirstOrDefault(w => w.Id == id);
    public static string? ResolveBackgroundPath(Starcloud.Core.Services.LauncherSettings settings)
    {
        var path = settings.BackgroundMode == "file" ? settings.ResolvedBackgroundPath()
            : settings.BackgroundMode == "builtin" && FindWallpaper(settings.BackgroundBuiltinId) is { } wallpaper
                ? System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Wallpapers", wallpaper.FileName) : null;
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
