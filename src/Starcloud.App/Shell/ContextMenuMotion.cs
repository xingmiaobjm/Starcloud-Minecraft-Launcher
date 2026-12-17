using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media.Transformation;
using Starcloud.App.Services;

namespace Starcloud.App.Shell;

/// <summary>
/// 右键菜单出现动画：整块自上方滑入并羽化。
/// <para><see cref="ContextMenu"/> 每次打开都会重新 attach 视觉树（attach → opened → detached → closed），
/// 所以由全局样式把 <see cref="AnimateProperty"/> 打开、在 <c>Opened</c> 时现挂过渡，每次打开都能重播。</para>
/// <para>弹层是独立的置顶窗口，位移过大边缘会被窗口边界裁掉，位移只取 <see cref="Travel"/> 像素。</para>
/// </summary>
internal static class ContextMenuMotion
{
    // 弹层是独立窗口，位移超过这个量会被窗口边界裁掉。
    private const double Travel = 8;
    private static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(170);
    private static readonly TransformOperations StartTransform = TransformOperations.Parse(
        "translateY(-" + Travel.ToString(System.Globalization.CultureInfo.InvariantCulture) + "px)");
    private static readonly TransformOperations EndTransform = TransformOperations.Parse("translateY(0px)");

    public static readonly AttachedProperty<bool> AnimateProperty =
        AvaloniaProperty.RegisterAttached<ContextMenu, bool>("Animate", typeof(ContextMenuMotion));

    static ContextMenuMotion()
    {
        AnimateProperty.Changed.AddClassHandler<ContextMenu>(static (menu, change) =>
        {
            menu.Opened -= OnOpened;
            menu.Closed -= OnClosed;
            if (!change.GetNewValue<bool>()) return;
            menu.Opened += OnOpened;
            menu.Closed += OnClosed;
        });
    }

    public static bool GetAnimate(ContextMenu menu) => menu.GetValue(AnimateProperty);
    public static void SetAnimate(ContextMenu menu, bool value) => menu.SetValue(AnimateProperty, value);

    /// <summary>「较少」及以上才播放；动效等级为空串是老配置，按默认的「均衡」处理。</summary>
    private static bool IsEnabled =>
        AppServices.Instance.Settings.UiMotionLevel is "lite" or "balanced" or "full" or "";

    private static void OnOpened(object? sender, EventArgs e)
    {
        if (sender is not ContextMenu menu) return;
        // 每次打开都重新 attach：先摘掉上一轮的过渡，否则设置起始值会被当成"反向过渡"。
        menu.Transitions = null;
        if (!IsEnabled)
        {
            // 「极少」档：确保菜单完整可见（防止上一次中途关闭留下半透明）。
            menu.Opacity = 1;
            menu.RenderTransform = null;
            return;
        }

        // 起点：透明 + 上方。都在同一次 UI 线程回调里完成，第一帧就已经是起始状态。
        menu.Opacity = 0;
        menu.RenderTransform = StartTransform;

        var duration = UiMotion.Scale(Duration);
        var easing = new CubicEaseOut();
        menu.Transitions = new Transitions
        {
            new DoubleTransition { Property = Visual.OpacityProperty, Duration = duration, Easing = easing },
            new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = duration, Easing = easing },
        };
        menu.Opacity = 1;
        menu.RenderTransform = EndTransform;
    }

    private static void OnClosed(object? sender, EventArgs e)
    {
        if (sender is not ContextMenu menu) return;
        // 关闭后交还控件：清掉过渡与临时位移，避免下次打开从中间状态起跳。
        menu.Transitions = null;
        menu.Opacity = 1;
        menu.RenderTransform = null;
    }
}
