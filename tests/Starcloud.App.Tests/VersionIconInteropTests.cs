using Avalonia.Headless.XUnit;
using Starcloud.App.ViewModels;
using Xunit;

namespace Starcloud.App.Tests;

/// <summary>版本图标解析：自有自定义 → PCL 的 PCL/Logo.png → 加载器默认（Forge=铁砧）。</summary>
public sealed class VersionIconInteropTests
{
    // 1x1 有效 PNG
    private const string TinyPngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    [AvaloniaFact]
    public void Pcl_logo_is_read_when_no_own_icon_is_configured()
    {
        var root = NewRoot();
        try
        {
            WritePclLogo(root, "1.0.1");

            var icon = LocalVersionAssets.LoadVersionIcon(root, "forge", "release", null, "1.0.1");

            Assert.NotNull(icon);
        }
        finally { Cleanup(root); }
    }

    [AvaloniaFact]
    public void Own_custom_icon_takes_priority_over_the_pcl_logo()
    {
        var root = NewRoot();
        try
        {
            WritePclLogo(root, "1.0.1");
            // 自己的自定义图标是坏文件：如果优先级正确，解析会尝试它并失败（返回 null），
            // 而不是回退到有效的 PCL Logo。
            var icons = Path.Combine(root, "starcloud", "icons");
            Directory.CreateDirectory(icons);
            File.WriteAllText(Path.Combine(icons, "broken.png"), "not a png");

            var icon = LocalVersionAssets.LoadVersionIcon(root, "forge", "release", "broken.png", "1.0.1");

            Assert.Null(icon);
        }
        finally { Cleanup(root); }
    }

    [AvaloniaFact]
    public void Forge_falls_back_to_the_bundled_anvil_when_no_custom_icon_exists()
    {
        var root = NewRoot();
        try
        {
            var icon = LocalVersionAssets.LoadVersionIcon(root, "forge", "release", null, "1.0.1");

            Assert.NotNull(icon);
        }
        finally { Cleanup(root); }
    }

    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "starcloud-icon-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void WritePclLogo(string root, string versionId)
    {
        var directory = Path.Combine(root, "versions", versionId, "PCL");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "Logo.png"), Convert.FromBase64String(TinyPngBase64));
    }

    private static void Cleanup(string root)
    {
        try { Directory.Delete(root, recursive: true); } catch (IOException) { }
    }
}
