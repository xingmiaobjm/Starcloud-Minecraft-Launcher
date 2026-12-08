using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Starcloud.App.Services;
using global::Stellaria.Controls.Animations;
using global::Stellaria.Controls.Controls;

namespace Starcloud.App.Shell;

/// <summary>
/// 列表逐行"从左往右羽化"入场（与下载页版本列表同一套参数与时机）。
/// 好友 / 存档 / 版本 / 首页列表共用，避免各自手写一份动画参数漂移。
/// 选择条编排：入场期间隐藏，揭示完成后从列表顶端之上羽化滑到已选项。
/// </summary>
internal static class ListReveal
{
    // 每个列表"本来是否显示选择条"的原始意图：一经记录不再变化。
    // 必须先于任何隐藏捕获，否则 HomePage 先 Hide 再 FeatherIn 时会把 false 当成默认，
    // 选择条就再也回不来了。
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<StellariaList, object> BarIntent = new();

    public static void FeatherIn(Control owner, ItemsControl? list, params Control?[] companions)
    {
        if (list is not { IsVisible: true }) return;
        _ = FeatherInAsync(owner, list, companions);
    }

    /// <summary>页面入场期间先藏掉选择条（错误的旧位置不能提前出现）。</summary>
    public static void HideSelectionBar(ItemsControl? list)
    {
        if (list is not StellariaList stellaria) return;
        RecordBarIntent(stellaria);
        stellaria.ShowSelectionBar = false;
    }

    private static void RecordBarIntent(StellariaList list)
    {
        if (!BarIntent.TryGetValue(list, out _))
            BarIntent.Add(list, list.ShowSelectionBar);
    }

    private static bool ShouldShowBar(StellariaList list)
    {
        RecordBarIntent(list);
        return BarIntent.TryGetValue(list, out var value) && value is true;
    }

    private static async Task FeatherInAsync(Control owner, ItemsControl list, Control?[] companions)
    {
        // 第一步就把列表和随行卡片一起藏掉：页面入场时列表区域是空白的，等转场结束再一起揭示。
        // 否则数据先绑好整片渲染，等揭示前再清零会"先看到完整列表 → 闪一下 → 重播"。
        var stellaria = list as StellariaList;
        var showBar = stellaria is not null && ShouldShowBar(stellaria);
        if (stellaria is not null) stellaria.ShowSelectionBar = false; // 转场/揭示期间不出选择条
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
            // 行全部落位后，选择条才从列表顶端之上羽化滑下来。
            if (showBar && stellaria is not null) await EnterSelectionBarAsync(stellaria);
        }
        catch
        {
            // 入场动画失败不影响列表可用；把可能残留的透明行恢复。
            foreach (var row in list.GetVisualDescendants().OfType<ListBoxItem>()) row.Opacity = 1;
            Reveal(list, companions);
            if (showBar && stellaria is not null) stellaria.ShowSelectionBar = true;
        }
    }

    private static void Reveal(ItemsControl list, Control?[] companions)
    {
        list.Opacity = 1;
        foreach (var companion in companions) if (companion is not null) companion.Opacity = 1;
    }

    /// <summary>选择条入场：从列表顶端之上（选中行上方）淡入并滑到已选项。</summary>
    private static async Task EnterSelectionBarAsync(StellariaList list)
    {
        try
        {
            var overlay = list.GetVisualDescendants().OfType<Control>()
                .FirstOrDefault(c => c.Name == "SelectionBarOverlay");
            if (overlay is null) { list.ShowSelectionBar = true; return; }

            // 起点：抬到整张列表之上，视觉上从列表顶端外面滑进来。
            var selected = list.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault(i => i.IsSelected);
            var rowTop = selected?.TranslatePoint(default, list)?.Y ?? 0;
            var lift = Math.Max(32, rowTop + (selected?.Bounds.Height ?? 40) + 12);
            var duration = UiMotion.Scale(TimeSpan.FromMilliseconds(240));
            var easing = new CubicEaseOut();

            // 先把选择条压成"透明 + 列表上方"，再显示，避免闪到旧位置。
            overlay.Opacity = 0;
            overlay.RenderTransform = TransformOperations.Parse(
                "translateY(-" + lift.ToString("0.#", CultureInfo.InvariantCulture) + "px)");
            list.ShowSelectionBar = true;
            overlay.Transitions = new Transitions
            {
                new DoubleTransition { Property = Visual.OpacityProperty, Duration = duration, Easing = easing },
                new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = duration, Easing = easing },
            };
            overlay.Opacity = 1;
            overlay.RenderTransform = TransformOperations.Parse("translateY(0px)");
            await Task.Delay(duration + TimeSpan.FromMilliseconds(30));
            // 动画结束交还控件：清掉临时过渡/位移，位置由列表自己管理。
            overlay.Transitions = null;
            overlay.RenderTransform = null;
            overlay.Opacity = 1;
        }
        catch
        {
            list.ShowSelectionBar = true; // 入场失败按默认显示
        }
    }
}
