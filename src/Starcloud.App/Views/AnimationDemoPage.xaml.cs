using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Styling;
using System;
using System.Threading.Tasks;

namespace Starcloud.App.Views
{
    public partial class AnimationDemoPage : UserControl
    {
        public AnimationDemoPage()
        {
            InitializeComponent();
            Loaded += OnLoaded;
        }

        private void InitializeComponent()
        {
            Avalonia.Markup.Xaml.AvaloniaXamlLoader.Load(this);
        }

        private async void OnLoaded(object? sender, RoutedEventArgs e)
        {
            await Task.Delay(100);
            await AnimateListItems();
        }

        private async void ReplayAnimation_Click(object? sender, RoutedEventArgs e)
        {
            var demoList = this.FindControl<ListBox>("DemoList");
            if (demoList == null) return;

            // 重置所有项目
            foreach (var item in demoList.GetLogicalDescendants())
            {
                if (item is ListBoxItem listItem)
                {
                    listItem.Opacity = 0;
                    listItem.RenderTransform = new TranslateTransform(-40, 0);
                }
            }

            await Task.Delay(50);
            await AnimateListItems();
        }

        private async Task AnimateListItems()
        {
            var demoList = this.FindControl<ListBox>("DemoList");
            if (demoList == null) return;

            int index = 0;
            foreach (var item in demoList.GetLogicalDescendants())
            {
                if (item is ListBoxItem listItem)
                {
                    await Task.Delay(index * 50);
                    
                    var opacityAnimation = new Avalonia.Animation.Animation
                    {
                        Duration = TimeSpan.FromMilliseconds(400),
                        Easing = new CubicEaseOut(),
                        Children =
                        {
                            new KeyFrame
                            {
                                Cue = new Cue(0),
                                Setters = { new Avalonia.Styling.Setter(OpacityProperty, 0.0) }
                            },
                            new KeyFrame
                            {
                                Cue = new Cue(1),
                                Setters = { new Avalonia.Styling.Setter(OpacityProperty, 1.0) }
                            }
                        }
                    };

                    var translateAnimation = new Avalonia.Animation.Animation
                    {
                        Duration = TimeSpan.FromMilliseconds(500),
                        Easing = new CubicEaseOut(),
                        Children =
                        {
                            new KeyFrame
                            {
                                Cue = new Cue(0),
                                Setters = { new Avalonia.Styling.Setter(TranslateTransform.XProperty, -40.0) }
                            },
                            new KeyFrame
                            {
                                Cue = new Cue(1),
                                Setters = { new Avalonia.Styling.Setter(TranslateTransform.XProperty, 0.0) }
                            }
                        }
                    };

                    _ = opacityAnimation.RunAsync(listItem);
                    if (listItem.RenderTransform is TranslateTransform transform)
                    {
                        _ = translateAnimation.RunAsync(transform);
                    }
                    
                    index++;
                }
            }
        }
    }
}
