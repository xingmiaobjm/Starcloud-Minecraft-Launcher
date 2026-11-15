using Starcloud.App.Services;
using Starcloud.App.Services.Contracts;
using Avalonia.Controls;
using Starcloud.App.Views.Dialogs;

namespace Starcloud.App.Views;

public partial class VersionDetailPage
{
    private async Task DeleteContentAsync(VersionDetailContentEntry entry, string root, int category, int generation, int contentGeneration)
    {
        if (_loading || _saving || _working || _item is not { } item || _settings is null ||
            generation != _generation || contentGeneration != _contentGeneration ||
            category is < 0 or > 2 || !entry.CanToggle ||
            TopLevel.GetTopLevel(this) is not Window { IsVisible: true } owner) return;
        if (LauncherUi.State.IsBusy)
        {
            Named<TextBlock>("StatusText").Text = "有活动操作，请稍后再删除内容。";
            return;
        }

        _working = true;
        CancelContent(); // Invalidate old row handlers and any in-flight listing before showing the modal.
        var operationContentGeneration = _contentGeneration;
        UpdateAvailability();
        try
        {
            var filename = Path.GetFileName(entry.Path);
            var dialog = new ThemedDialog
            {
                Title = "删除内容文件",
                Content = $"确定要删除 {filename} 吗？此操作不可恢复。",
                PrimaryButtonText = "删除",
                CloseButtonText = "取消",
                DefaultButton = DialogButton.Close,
            };
            var result = await dialog.ShowAsync(owner);
            if (result != DialogResult.Primary || generation != _generation ||
                operationContentGeneration != _contentGeneration || !ReferenceEquals(_item, item) ||
                category != Named<ListBox>("ContentCategories").SelectedIndex) return;
            if (LauncherUi.State.IsBusy) throw new InvalidOperationException("有活动操作，请稍后再删除内容。");
            // Stay on the UI thread between the final page check and the small filesystem mutation.
            // Core liveness, isolation, file metadata and link checks run again after confirmation.
            VersionDetailContent.Delete(item, _services.Settings, root, category, entry, confirmed: true);
            Named<TextBlock>("StatusText").Text = $"{filename} 已删除。";
        }
        catch (Exception error)
        {
            if (generation == _generation) Named<TextBlock>("StatusText").Text = $"删除失败：{error.Message}";
        }
        finally
        {
            _working = false;
            UpdateAvailability();
            // Also replace invalidated row handlers after cancellation; a second click must still work.
            if (generation == _generation && operationContentGeneration == _contentGeneration)
                await RefreshContentAsync();
        }
    }
}
