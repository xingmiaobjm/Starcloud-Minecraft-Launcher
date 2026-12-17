using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Starcloud.App.ViewModels;
using Starcloud.Core.Services;

namespace Starcloud.App.Views.Controls;

/// <summary>Builds the optional home cards from the launcher's live state.</summary>
public static class HomeOptionalCardFactory
{
    public static Border Create(string type, LauncherViewModel state, Action openAccounts)
    {
        var root = new global::Stellaria.Controls.Controls.AcrylicBorder
        {
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16),
            Padding = new Thickness(12), Classes = { "surface" }, DataContext = state,
            ClipToBounds = true,
        };
        root.Bind(Border.BackgroundProperty, root.GetResourceObservable("AppSurfaceBrush"));
        root.Bind(global::Stellaria.Controls.Controls.AcrylicBorder.TintOpacityProperty, root.GetResourceObservable("AppAcrylicTintOpacity"));
        root.Bind(Border.BorderBrushProperty, root.GetResourceObservable("AppBorderBrush"));
        root.Child = type switch
        {
            HomeCardCatalog.AccountPicker => AccountPicker(root, state, openAccounts),
            HomeCardCatalog.Launch => Launch(root),
            HomeCardCatalog.Favorites => VersionList(root, type, "收藏的版本", nameof(LauncherViewModel.FavoriteCardVersions), "还没有收藏的版本", state),
            HomeCardCatalog.Recent => VersionList(root, type, "最近的版本", nameof(LauncherViewModel.RecentCardVersions), "还没有启动过的版本", state),
            HomeCardCatalog.MostPlayed => VersionList(root, type, "游玩时长", nameof(LauncherViewModel.MostPlayedCardVersions), "还没有玩过的版本", state, showPlayTime: true),
            _ => VersionList(root, type, HomeCardCatalog.Resolve(type).DisplayName, nameof(LauncherViewModel.InstalledVersions), "还没有已安装的版本", state),
        };
        return root;
    }

    private static Control AccountPicker(Border root, LauncherViewModel state, Action openAccounts)
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 8 };
        var mode = new ListBox
        {
            Classes = { "segmented" }, Height = 38,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Items = { new ListBoxItem { Content = "正版" }, new ListBoxItem { Content = "外置" }, new ListBoxItem { Content = "离线" } },
        };
        mode.Bind(ListBox.ForegroundProperty, mode.GetResourceObservable("AppTextBrush"));
        mode.Bind(ListBox.SelectedIndexProperty, new Binding(nameof(LauncherViewModel.AccountModeIndex)) { Mode = BindingMode.TwoWay });
        mode.Bind(Control.IsEnabledProperty, new Binding(nameof(LauncherViewModel.CanEdit)));
        AutomationProperties.SetName(mode, "游戏账户类型");
        grid.Children.Add(mode);

        var avatarContent = new Grid();
        var head = new Image { Stretch = Stretch.UniformToFill };
        head.Bind(Image.SourceProperty, new Binding(nameof(LauncherViewModel.AccountHead)));
        head.Bind(Control.IsVisibleProperty, new Binding(nameof(LauncherViewModel.HasAccountHead)));
        avatarContent.Children.Add(head);
        var initial = Text(fontSize: 16);
        initial.FontWeight = FontWeight.Medium;
        initial.HorizontalAlignment = HorizontalAlignment.Center;
        initial.VerticalAlignment = VerticalAlignment.Center;
        initial.Bind(TextBlock.TextProperty, new Binding(nameof(LauncherViewModel.AccountInitial)));
        initial.Bind(Control.IsVisibleProperty, new Binding("!" + nameof(LauncherViewModel.HasAccountHead)));
        avatarContent.Children.Add(initial);
        var avatar = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(12),
            ClipToBounds = true, Child = avatarContent, VerticalAlignment = VerticalAlignment.Center,
        };
        avatar.Bind(Border.BackgroundProperty, avatar.GetResourceObservable("AppAccentSubtleBrush"));

        var account = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 10 };
        account.Children.Add(avatar);
        var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        Grid.SetColumn(details, 1);
        var name = Text(fontSize: 13);
        name.FontWeight = FontWeight.Medium;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.Bind(TextBlock.TextProperty, new Binding(nameof(LauncherViewModel.AccountName)));
        details.Children.Add(name);
        var hint = Text("点击切换账户", 11, secondary: true);
        hint.TextWrapping = TextWrapping.Wrap;
        hint.Bind(Control.IsVisibleProperty, new Binding(nameof(LauncherViewModel.HasAccount)));
        var hintArea = new Border { Child = hint };
        details.Children.Add(hintArea);
        var emptyHint = Text(fontSize: 11, secondary: true);
        emptyHint.TextWrapping = TextWrapping.Wrap;
        emptyHint.Bind(TextBlock.TextProperty, new Binding(nameof(LauncherViewModel.AccountHint)));
        emptyHint.Bind(Control.IsVisibleProperty, new Binding("!" + nameof(LauncherViewModel.HasAccount)));
        details.Children.Add(emptyHint);
        account.Children.Add(details);

        var picker = new Button
        {
            Content = account, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        picker.Bind(Control.IsEnabledProperty, new Binding(nameof(LauncherViewModel.CanEdit)));
        AutomationProperties.SetName(picker, "切换或管理账户");
        ToolTip.SetTip(picker, "切换或管理账户");
        picker.Click += (_, _) => OpenAccountMenu(picker, state, openAccounts);
        Grid.SetRow(picker, 1);
        grid.Children.Add(picker);
        AdaptSize(root, HomeCardCatalog.AccountPicker, (_, height) => hintArea.IsVisible = height >= 4);
        return grid;
    }

    private static void OpenAccountMenu(Button picker, LauncherViewModel state, Action openAccounts)
    {
        if (!state.CanEdit) return;
        var menu = new ContextMenu();
        menu.Bind(ContextMenu.BackgroundProperty, menu.GetResourceObservable("AppDialogBackgroundBrush"));
        menu.Bind(ContextMenu.BorderBrushProperty, menu.GetResourceObservable("AppBorderBrush"));
        menu.Bind(ContextMenu.ForegroundProperty, menu.GetResourceObservable("AppTextBrush"));
        if (state.ModeAccounts.Count == 0)
            menu.Items.Add(new MenuItem { Header = "当前模式还没有账户", IsEnabled = false });
        foreach (var account in state.ModeAccounts)
        {
            var item = new MenuItem { Header = account.Username };
            if (state.SelectedAccount?.Uuid == account.Uuid)
                item.Icon = Text("✓", 12);
            item.Bind(Control.IsEnabledProperty, new Binding(nameof(LauncherViewModel.CanEdit)) { Source = state });
            item.Click += (_, _) =>
            {
                if (state.CanEdit && state.ModeAccounts.Contains(account)) state.SelectedAccount = account;
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var manage = new MenuItem { Header = "管理账户…" };
        manage.Click += (_, _) => openAccounts();
        menu.Items.Add(manage);
        picker.ContextMenu?.Close();
        picker.ContextMenu = menu;
        menu.Open(picker);
    }

    private static Control Launch(Border root)
    {
        var content = new StackPanel { Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center };
        content.Children.Add(new TextBlock { Text = "▷", FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center });
        var title = new TextBlock
        {
            FontSize = 13, FontWeight = FontWeight.Medium,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        title.Bind(TextBlock.TextProperty, new Binding(nameof(LauncherViewModel.LaunchTitle)));
        content.Children.Add(title);
        var version = new TextBlock
        {
            FontSize = 11, Opacity = 0.72, MaxWidth = 150,
            TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center,
        };
        version.Bind(TextBlock.TextProperty, new Binding(nameof(LauncherViewModel.LaunchVersionText)));
        content.Children.Add(version);
        var button = new Button
        {
            Foreground = Brushes.White, BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 10),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Content = content,
        };
        button.Bind(Button.BackgroundProperty, button.GetResourceObservable("AppAccentBrush"));
        button.Bind(Button.CommandProperty, new Binding(nameof(LauncherViewModel.LaunchCommand)));
        var tip = new TextBlock();
        tip.Bind(TextBlock.TextProperty, new Binding(nameof(LauncherViewModel.LaunchVersionText)) { Source = root.DataContext });
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, "启动游戏");
        AdaptSize(root, HomeCardCatalog.Launch, (width, height) =>
        {
            title.IsVisible = width >= 2;
            // Preserve WinUI's four-row subtitle threshold; smaller presets expose it in the tooltip.
            version.IsVisible = width >= 2 && height >= 4;
        });
        return button;
    }

    private static Control VersionList(Border root, string type, string title, string itemsPath, string emptyText,
        LauncherViewModel state, bool showPlayTime = false)
    {
        var panel = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 6 };
        var header = Text(title, 13);
        header.FontWeight = FontWeight.Medium;
        panel.Children.Add(header);
        var list = new MiniVersionList(state, emptyText, showPlayTime);
        list.Bind(MiniVersionList.VersionsProperty, new Binding(itemsPath));
        list.Bind(Control.IsEnabledProperty, new Binding(nameof(LauncherViewModel.CanEdit)));
        Grid.SetRow(list, 1);
        panel.Children.Add(list);
        AdaptSize(root, type, list.ApplyCardSize);
        return panel;
    }

    private static Button MiniRow(LocalVersionItem item, bool showKind, bool showPlayTime, LauncherViewModel state)
    {
        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("20,*,Auto,Auto"), ColumnSpacing = 8 };
        Control icon;
        if (item.Icon is { } image)
            icon = new Image { Source = image, Width = 20, Height = 20 };
        else
        {
            var fallback = Text("\uEA94", 14, secondary: true);
            fallback.Bind(TextBlock.FontFamilyProperty, fallback.GetResourceObservable("ScIconFont"));
            icon = fallback;
        }
        icon.VerticalAlignment = VerticalAlignment.Center;
        content.Children.Add(icon);
        var name = Text(item.Id, 12);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(name, 1);
        content.Children.Add(name);
        if (showKind)
        {
            var kind = Text(item.KindText, 11, secondary: true);
            kind.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(kind, 2);
            content.Children.Add(kind);
        }
        if (showPlayTime)
        {
            var time = Text(item.PlayTimeText, 11, secondary: true);
            time.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(time, 3);
            content.Children.Add(time);
        }
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(6, 4), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0),
            Background = Brushes.Transparent, Content = content,
        };
        button.Bind(Button.ForegroundProperty, button.GetResourceObservable("AppTextBrush"));
        ToolTip.SetTip(button, showPlayTime ? $"{item.Id} · {item.KindText} · {item.PlayTimeText}" : $"{item.Id} · {item.KindText}");
        AutomationProperties.SetName(button, $"选择版本 {item.Id}");
        // Mini lists select the shared version; only the dedicated launch action starts a game.
        button.Click += (_, _) => { if (state.CanEdit) state.SelectedVersion = item; };
        return button;
    }

    private static TextBlock Text(string? text = null, double fontSize = 12, bool secondary = false)
    {
        var block = new TextBlock { Text = text, FontSize = fontSize };
        block.Bind(TextBlock.ForegroundProperty, block.GetResourceObservable(secondary ? "AppSecondaryTextBrush" : "AppTextBrush"));
        return block;
    }

    private static void AdaptSize(Border root, string type, Action<int, int> apply)
    {
        var spec = HomeCardCatalog.Resolve(type);
        apply(spec.DefaultColumnSpan, spec.DefaultRowSpan);
        // Observe the existing attached properties so layout changes need no page/panel changes.
        root.PropertyChanged += (_, change) =>
        {
            if (change.Property == CardGridPanel.ColumnSpanProperty || change.Property == CardGridPanel.RowSpanProperty)
                apply(CardGridPanel.GetColumnSpan(root), CardGridPanel.GetRowSpan(root));
        };
    }

    private sealed class MiniVersionList : StackPanel, ICardSizeAware
    {
        public static readonly StyledProperty<IReadOnlyList<LocalVersionItem>?> VersionsProperty =
            AvaloniaProperty.Register<MiniVersionList, IReadOnlyList<LocalVersionItem>?>(nameof(Versions));
        private readonly LauncherViewModel _state;
        private readonly string _emptyText;
        private readonly bool _showPlayTime;
        private int _width = 3;
        private int _height = 2;

        public IReadOnlyList<LocalVersionItem>? Versions
        {
            get => GetValue(VersionsProperty);
            set => SetValue(VersionsProperty, value);
        }

        public MiniVersionList(LauncherViewModel state, string emptyText, bool showPlayTime)
        {
            _state = state;
            _emptyText = emptyText;
            _showPlayTime = showPlayTime;
            Spacing = 2;
        }

        public void ApplyCardSize(int columnSpan, int rowSpan)
        {
            _width = columnSpan;
            _height = rowSpan;
            Rebuild();
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == VersionsProperty) Rebuild();
        }

        private void Rebuild()
        {
            Children.Clear();
            if (Versions is not { Count: > 0 } items)
            {
                var empty = Text(_emptyText, 11, secondary: true);
                empty.Margin = new Thickness(6, 6, 0, 0);
                empty.TextWrapping = TextWrapping.Wrap;
                Children.Add(empty);
                return;
            }
            foreach (var item in items.Take(Math.Clamp(_height - 1, 1, 8)))
                Children.Add(MiniRow(item, _width >= 4, _showPlayTime, _state));
        }
    }
}
