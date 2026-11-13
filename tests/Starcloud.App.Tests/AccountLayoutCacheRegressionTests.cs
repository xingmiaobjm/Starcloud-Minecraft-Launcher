using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Avalonia.Threading;
using Starcloud.App.Services;
using Starcloud.App.ViewModels;
using Starcloud.App.Views;
using Starcloud.Core.Rendering;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class AccountLayoutCacheRegressionTests
{
    [AvaloniaFact]
    public async Task Account_rows_fill_the_list_width_and_order_by_account_type()
    {
        await AppServices.InitializeAsync();
        Assert.StartsWith(TestAppBuilder.TestRoot, LauncherPaths.DataDir);
        var store = AppServices.Instance.Accounts;
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var microsoft = store.AddOrUpdateMicrosoft(Guid.NewGuid().ToString("N"), "z_ms_" + suffix);
        var offline = await StarcloudAccountWorkspaceViewModel.AddOfflineAsync("a_" + suffix);
        var external = store.AddOrUpdateExternal(Guid.NewGuid().ToString("N"), "z_ext_" + suffix, "https://example.test/yggdrasil", "https://example.test/yggdrasil", "Test server");
        var ids = new[] { microsoft.Uuid, offline.Uuid, external.Uuid };
        var page = new AccountsPage();
        var model = (StarcloudAccountWorkspaceViewModel)page.DataContext!;
        var window = new Window { Width = 1200, Height = 800, Content = page };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            await page.RefreshAsync();
            window.UpdateLayout();
            Assert.Equal(new[] { "microsoft", "offline", "external" }, model.Rows.Where(row => ids.Contains(row.Uuid)).Select(row => row.Type));
            var list = page.FindControl<ItemsControl>("AccountList")!;
            var buttons = list.GetVisualDescendants().OfType<Button>().Where(button => button.Classes.Contains("accountRow")).ToArray();
            Assert.NotEmpty(buttons);
            Assert.True(list.Bounds.Width > 700);
            Assert.All(buttons, button => Assert.True(button.Bounds.Width >= list.Bounds.Width - 2, $"Account row width {button.Bounds.Width} should fill list width {list.Bounds.Width}."));
        }
        finally
        {
            window.Close();
            foreach (var id in ids) await StarcloudAccountWorkspaceViewModel.RemoveAsync(id);
        }
    }

    [AvaloniaFact]
    public async Task Existing_original_player_cache_is_used_without_a_skin_library_binding()
    {
        Assert.StartsWith(TestAppBuilder.TestRoot, LauncherPaths.DataDir);
        var name = "cache_" + Guid.NewGuid().ToString("N")[..8];
        var cache = Path.Combine(LauncherPaths.DataDir, "skin_cache");
        Directory.CreateDirectory(cache);
        var path = Path.Combine(cache, "u_" + name + ".png");
        var rgba = Enumerable.Repeat((byte)0xFF, 64 * 64 * 4).ToArray();
        var png = PngEncoder.Encode(64, 64, rgba);
        await File.WriteAllBytesAsync(path, png);
        using var row = new StarcloudAccountRow(new StoredAccount { Username = name, Uuid = AccountStore.OfflineUuid(name), Type = "offline" });
        try
        {
            Assert.Null(row.SkinId);
            Assert.Equal(png, row.ReadCachedTexture());
            await row.LoadHeadAsync();
            Assert.True(row.HasHead);
        }
        finally { File.Delete(path); }
    }
}
