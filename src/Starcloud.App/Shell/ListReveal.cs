using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Starcloud.App.Services;
using Stellaria.Controls.Animations;

namespace Starcloud.App.Shell;

/// <summary>
/// 列表逐行"从左往右羽化"入场（与下载页版本列表同一套参数与时机）。
/// 好友 / 存档 / 版本列表共用，避免各自手写一份动画参数漂移。
/// </summary>
internal static class ListReveal
{
    public static void FeatherIn(ItemsControl? list)
    {
        if (list is not { IsVisible: true }) return;
        _ = FeatherInAsync(list);
    }

    private static async Task FeatherInAsync(ItemsControl list)
    {
        try
        {
            // 等 ItemsSource 重绑并完成一次布局，拿到新顺序/新可见的行容器。
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Loaded);
            var rows = list.GetVisualDescendants().OfType<ListBoxItem>().Cast<Control>()
                .Where(c => c.IsVisible).ToList();
            if (rows.Count == 0) return;
            // 先压成透明再播放，避免重排后的列表闪一帧（与首页版本列表同写法）。
            foreach (var row in rows) row.Opacity = 0;
            await StellariaAnim.EnterStaggeredAsync(
                rows,
                MotionPresets.ListFeatherLeft.With(duration: UiMotion.Scale(TimeSpan.FromMilliseconds(300)), distance: 16),
                UiMotion.Scale(TimeSpan.FromMilliseconds(20)));
        }
        catch
        {
            // 入场动画失败不影响列表可用；把可能残留的透明行恢复。
            foreach (var row in list.GetVisualDescendants().OfType<ListBoxItem>()) row.Opacity = 1;
        }
    }
}
