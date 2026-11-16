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
    public static void FeatherIn(Control owner, ItemsControl? list, params Control?[] companions)
    {
        if (list is not { IsVisible: true }) return;
        _ = FeatherInAsync(owner, list, companions);
    }

    private static async Task FeatherInAsync(Control owner, ItemsControl list, Control?[] companions)
    {
        // 第一步就把列表和随行卡片一起藏掉：页面入场时列表区域是空白的，等转场结束再一起揭示。
        // 否则数据先绑好整片渲染，等揭示前再清零会"先看到完整列表 → 闪一下 → 重播"。
        list.Opacity = 0;
        foreach (var companion in companions) if (companion is not null) companion.Opacity = 0;
        try
        {
            // 关键：等本次页面转场入场结束再揭示内容。不等的话数据加载从缓存秒回，
            // 羽化会与转场并行、在用户看到页面之前就播完了（"进入时动画都快结束了"）。
            await PageTransitionAnimator.EntranceTaskFor(owner);
            if (TopLevel.GetTopLevel(list) is null) return; // 等待期间已离开该页
            // 等 ItemsSource 重绑并完成一次布局，拿到新顺序/新可见的行容器。
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Loaded);
            // 再留一拍呼吸感（受动画速度倍率缩放），随后逐行羽化。
            await Task.Delay(UiMotion.Scale(TimeSpan.FromMilliseconds(40)));
            var rows = list.GetVisualDescendants().OfType<ListBoxItem>().Cast<Control>()
                .Where(c => c.IsVisible).ToList();
            if (rows.Count == 0) { Reveal(list, companions); return; } // 空列表直接显示空态
            // 先压成透明再显示容器，避免重排后的列表闪一帧（与首页版本列表同写法）。
            foreach (var row in rows) row.Opacity = 0;
            // 卡片与列表容器在动画起始这一刻一起出现，内容逐行羽化。
            Reveal(list, companions);
            await StellariaAnim.EnterStaggeredAsync(
                rows,
                MotionPresets.ListFeatherLeft.With(duration: UiMotion.Scale(TimeSpan.FromMilliseconds(300)), distance: 16),
                UiMotion.Scale(TimeSpan.FromMilliseconds(20)));
        }
        catch
        {
            // 入场动画失败不影响列表可用；把可能残留的透明行恢复。
            foreach (var row in list.GetVisualDescendants().OfType<ListBoxItem>()) row.Opacity = 1;
            Reveal(list, companions);
        }
    }

    private static void Reveal(ItemsControl list, Control?[] companions)
    {
        list.Opacity = 1;
        foreach (var companion in companions) if (companion is not null) companion.Opacity = 1;
    }
}
