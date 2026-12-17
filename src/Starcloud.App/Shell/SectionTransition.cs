using Avalonia.Controls;
using Starcloud.App.Services;
using global::Stellaria.Controls.Animations;

namespace Starcloud.App.Shell;

/// <summary>
/// 页内二级导航切换过场：旧内容朝反方向滑出，新内容自另一侧滑入，手感与主导航一致。
/// 动画失败不阻断导航，直接落到目标状态。
/// </summary>
internal static class SectionTransition
{
    private static readonly TimeSpan ExitDuration = TimeSpan.FromMilliseconds(130);
    private static readonly TimeSpan EnterDuration = TimeSpan.FromMilliseconds(220);
    private const double Travel = 24;

    public static async Task PlayAsync(Control? leaving, Control entering, bool forward)
    {
        // 没有可视根时动画不会推进（构造期、无窗口的单元测试）：直接落到最终状态。
        if (TopLevel.GetTopLevel(entering) is null)
        {
            if (leaving is not null && leaving.IsVisible && !ReferenceEquals(leaving, entering))
            {
                leaving.IsVisible = false;
                Normalize(leaving);
            }
            entering.IsVisible = true;
            Normalize(entering);
            return;
        }

        if (leaving is not null && leaving.IsVisible && !ReferenceEquals(leaving, entering))
        {
            var exit = MotionPresets.PageExit.With(
                direction: forward ? MotionDirection.FromTop : MotionDirection.FromBottom,
                distance: Travel,
                duration: UiMotion.Scale(ExitDuration),
                fromOpacity: 0);
            try
            {
                await StellariaAnim.ExitAsync(leaving, exit).ConfigureAwait(true);
            }
            catch (Exception)
            {
                // 过场是装饰：失败时直接切换。
            }
            leaving.IsVisible = false;
            Normalize(leaving);
        }

        entering.IsVisible = true;
        entering.Opacity = 0;

        var enter = MotionPresets.PageEnter.With(
            direction: forward ? MotionDirection.FromBottom : MotionDirection.FromTop,
            distance: Travel,
            duration: UiMotion.Scale(EnterDuration));
        try
        {
            await StellariaAnim.EnterAsync(entering, enter).ConfigureAwait(true);
        }
        catch (Exception)
        {
        }
        finally
        {
            Normalize(entering);
        }
    }

    private static void Normalize(Control control)
    {
        control.Opacity = 1;
        control.RenderTransform = null;
    }
}
