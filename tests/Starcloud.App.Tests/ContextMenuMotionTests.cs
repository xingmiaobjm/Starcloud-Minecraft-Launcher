using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Starcloud.App.Services;
using Starcloud.App.Shell;
using Xunit;

namespace Starcloud.App.Tests;

/// <summary>
/// 右键菜单打开动画（整块自上滑入 + 羽化）的接线与动效等级门控。
/// ContextMenu 每次打开都会重新 attach 视觉树，动画由全局样式 + Opened 时机重挂过渡实现。
/// </summary>
public sealed class ContextMenuMotionTests
{
    [AvaloniaFact]
    public void Context_menus_get_the_open_animation_from_the_global_style()
    {
        var (window, menu) = OpenMenu();
        try
        {
            // 附加属性来自 App.xaml 的全局 ContextMenu 样式，代码里没有任何一处单独开启。
            Assert.True(ContextMenuMotion.GetAnimate(menu));
            var transitions = Assert.IsType<Transitions>(menu.Transitions);
            Assert.Equal(2, transitions.Count);
            Assert.Single(transitions.OfType<DoubleTransition>());
            Assert.Single(transitions.OfType<TransformOperationsTransition>());

            // 起始帧：透明，且位于最终位置上方 8px（弹层窗口边界会裁掉更大的位移）。
            Assert.True(menu.Opacity < 1);
            Assert.Equal(-8, Assert.IsType<TransformOperations>(menu.RenderTransform).Value.M32, 1);

            // 推进时钟后必须落到完整可见、无偏移的终态，不能停在半透明。
            for (var i = 0; i < 20 && menu.Opacity < 1; i++)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                window.CaptureRenderedFrame();
                Thread.Sleep(20);
            }
            Assert.Equal(1, menu.Opacity);
            Assert.Equal(0, Assert.IsType<TransformOperations>(menu.RenderTransform).Value.M32, 1);
        }
        finally
        {
            menu.Close();
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Context_menus_open_without_animation_at_the_minimal_motion_level()
    {
        var settings = AppServices.Instance.Settings;
        var original = settings.UiMotionLevel;
        settings.UiMotionLevel = "minimal";
        try
        {
            var (window, menu) = OpenMenu();
            try
            {
                Assert.Null(menu.Transitions);
                Assert.Equal(1, menu.Opacity);
                Assert.Null(menu.RenderTransform);
            }
            finally
            {
                menu.Close();
                window.Close();
            }
        }
        finally
        {
            settings.UiMotionLevel = original;
        }
    }

    private static (Window Window, ContextMenu Menu) OpenMenu()
    {
        var menu = new ContextMenu { ItemsSource = new[] { new MenuItem { Header = "A" } } };
        var button = new Button { Content = "x", ContextMenu = menu };
        var window = new Window { Width = 300, Height = 200, Content = button };
        window.Show();
        window.UpdateLayout();
        menu.Open(button);
        window.UpdateLayout();
        return (window, menu);
    }
}
