using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia;
using Starcloud.App.Services;
using Starcloud.App.ViewModels;
using Starcloud.App.Views.Dialogs;
using Starcloud.App.Views.Controls;
using Starcloud.Core.Services;
using Stellaria.Controls.Animations;

namespace Starcloud.App.Views;

public partial class HomePage : UserControl
{
    private bool _versionsCollapsed;
    private bool _accountCollapsed;
    private HomeLayoutConfig _layout = HomeLayoutConfig.Default();
    private ToolboxWindow? _toolbox;
    private LauncherViewModel State => AppServices.Instance.State;
    public HomePage()
    {
        AvaloniaXamlLoader.Load(this);
        DataContext = State;
        BuildOptionalCards();
        Loaded += async (_, _) =>
        {
            _layout = new HomeLayoutStore().Load();
            await State.InitializeAsync();
            ApplySavedLayout();
            PlayCardEntrance();
        };
        Unloaded += (_, _) => CloseToolbox();
    }

    private void BuildOptionalCards()
    {
        var grid = this.FindControl<CardGridPanel>("HomeCards");
        if (grid is null) return;
        foreach (var spec in HomeCardCatalog.All.Skip(2))
        {
            var card = HomeOptionalCardFactory.Create(spec.Type, State, () => State.RequestNavigation("accounts"));
            CardGridPanel.SetCardId(card, spec.Type);
            CardGridPanel.SetCardType(card, spec.Type);
            CardGridPanel.SetColumn(card, 0);
            CardGridPanel.SetRow(card, 0);
            CardGridPanel.SetColumnSpan(card, spec.DefaultColumnSpan);
            CardGridPanel.SetRowSpan(card, spec.DefaultRowSpan);
            card.IsVisible = false;
            grid.Children.Add(card);
        }
    }
    private void Download_Click(object? sender, RoutedEventArgs e) => State.RequestNavigation("download");
    private bool _cardsEntered;

    /// <summary>首页卡片依次浮起（只在页面首次加载时播放，缓存页重新挂载不重播）。</summary>
    private void PlayCardEntrance()
    {
        if (_cardsEntered) return;
        var grid = this.FindControl<CardGridPanel>("HomeCards");
        if (grid is null) return;

        var cards = grid.Children.OfType<Control>().Where(c => c.IsVisible).ToList();
        if (cards.Count == 0) return;

        _cardsEntered = true;
        _ = StellariaAnim.EnterStaggeredAsync(
            cards,
            MotionPresets.CardRise.With(duration: TimeSpan.FromMilliseconds(260), distance: 18),
            TimeSpan.FromMilliseconds(40));
    }

    private void ApplySavedLayout()
    {
        var grid = this.FindControl<CardGridPanel>("HomeCards");
        if (grid is null) return;
        grid.IsEditing = false;
        grid.ApplyLayout(_layout);
    }
    private void Accounts_Click(object? sender, RoutedEventArgs e) => State.RequestNavigation("accounts");
    private void SwitchAccount_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var menu = new ContextMenu();
        foreach (var account in State.ModeAccounts)
        {
            var item = new MenuItem { Header = account.Username };
            item.Click += (_, _) => State.SelectedAccount = account;
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var manage = new MenuItem { Header = "管理账户" };
        manage.Click += (_, _) => State.RequestNavigation("accounts");
        menu.Items.Add(manage);
        menu.Open(button);
    }
    private void HomeLayout_Click(object? sender, RoutedEventArgs e)
    {
        var grid = this.FindControl<CardGridPanel>("HomeCards");
        if (grid is null) return;
        if (_toolbox is { IsVisible: true }) { CloseToolbox(); return; }
        grid.IsEditing = true;
        _toolbox = new ToolboxWindow();
        _toolbox.SizeRequested += (_, size) =>
        {
            if (grid.SelectedCard is { } card) grid.TryApplyCardSize(card, size.ColumnSpan, size.RowSpan);
            Grid_SelectionChanged(grid, EventArgs.Empty);
        };
        _toolbox.RemoveRequested += (_, id) => grid.RemoveCard(id);
        _toolbox.SelectionRequested += (_, id) => grid.SelectCard(id);
        _toolbox.CardDragMoved += (type, screen) => grid.ShowDropPreviewAtScreenPoint(type, screen);
        _toolbox.CardDragEnded += (type, screen, released) =>
        {
            if (!released || !grid.IsScreenPointInside(screen))
            {
                grid.CancelDrop();
                return;
            }
            grid.ShowDropPreviewAtScreenPoint(type, screen);
            grid.CommitDrop(type);
        };
        grid.SelectionChanged += Grid_SelectionChanged;
        grid.LayoutChanged += Grid_LayoutChanged;
        _toolbox.Closed += (_, _) =>
        {
            grid.CancelDrop();
            grid.IsEditing = false;
            grid.SelectionChanged -= Grid_SelectionChanged;
            grid.LayoutChanged -= Grid_LayoutChanged;
            _toolbox = null;
        };
        if (TopLevel.GetTopLevel(this) is Window owner) _toolbox.Show(owner);
        else _toolbox.Show();
        Grid_SelectionChanged(grid, EventArgs.Empty);
    }


    private void Grid_SelectionChanged(object? sender, EventArgs e)
    {
        if (_toolbox is null) return;
        var grid = (CardGridPanel)sender!;
        var card = grid.SelectedCard;
        _toolbox.SelectCard(card is null ? null : CardGridPanel.GetCardId(card), card is null ? null : new CardSize(CardGridPanel.GetColumnSpan(card), CardGridPanel.GetRowSpan(card)));
    }

    private void Grid_LayoutChanged(object? sender, EventArgs e)
    {
        var grid = (CardGridPanel)sender!;
        Grid_SelectionChanged(grid, EventArgs.Empty);
        _layout = grid.CaptureLayout(_layout);
        new HomeLayoutStore().Save(_layout);
    }

    private void CloseToolbox()
    {
        if (_toolbox is { IsVisible: true } toolbox) toolbox.Close();
    }
    private async void HomeMode_Click(object? sender, RoutedEventArgs e)
    { if ((sender as MenuItem)?.Tag is string mode) await State.SetHomeModeAsync(mode); }
    private async void Version_DoubleTapped(object? sender, TappedEventArgs e)
    { if (State.HomeSelection is { } item) await State.LaunchVersionAsync(item); }
    private void CollapseVersions_Click(object? sender, RoutedEventArgs e)
    {
        _versionsCollapsed = !_versionsCollapsed;
        var card = this.FindControl<Border>("VersionCard")!;
        card.Height = _versionsCollapsed ? 88 : double.NaN;
        card.VerticalAlignment = _versionsCollapsed ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
        this.FindControl<Grid>("VersionHeader")!.IsVisible = !_versionsCollapsed;
        this.FindControl<Grid>("VersionListArea")!.IsVisible = !_versionsCollapsed;
        this.FindControl<Grid>("CompactVersionArea")!.IsVisible = _versionsCollapsed;
    }
    private void CollapseAccount_Click(object? sender, RoutedEventArgs e)
    {
        _accountCollapsed = !_accountCollapsed;
        var card = this.FindControl<Border>("AccountCard")!;
        card.Height = _accountCollapsed ? 88 : double.NaN;
        card.VerticalAlignment = _accountCollapsed ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
        this.FindControl<ListBox>("AccountModeBar")!.IsVisible = !_accountCollapsed;
        this.FindControl<Grid>("AccountArea")!.IsVisible = !_accountCollapsed;
        this.FindControl<StackPanel>("LaunchStatusArea")!.MaxHeight = _accountCollapsed ? 0 : double.PositiveInfinity;
    }
}
