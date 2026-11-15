using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Starcloud.App.Services;
using Starcloud.App.ViewModels;
using Starcloud.App.Views.Dialogs;
using Starcloud.Core.Services;

namespace Starcloud.App.Views;

public partial class NovaPage : UserControl
{
    private readonly AppServices _services;
    private readonly Func<string, string, CancellationToken, Task<LlmProbeResult>> _probeEndpoint;
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private static readonly HttpClient ProbeHttp = new();
    private static readonly HttpClient CheckinHttp = new() { Timeout = TimeSpan.FromSeconds(10) };
    private LauncherSettings? _settings;
    private CancellationTokenSource? _lifetime, _probe;
    private bool _active, _painting, _saving, _quotaBusy, _checkinBusy;
    private int _revision, _editorRevision, _lifecycle;
    private NovaQuota? _quota;
    private StarcloudSession? _quotaSession, _checkinSession;
    private DateTimeOffset? _quotaCheckedAt;
    private bool _signedToday;
    private T Control<T>(string name) where T : Control => this.FindControl<T>(name)!;

    public NovaPage() : this(AppServices.Instance, (address, key, ct) => LlmEndpoint.ProbeAsync(ProbeHttp, address, key, ct)) { }

    internal NovaPage(AppServices services, Func<string, string, CancellationToken, Task<LlmProbeResult>> probeEndpoint)
    {
        _services = services; _probeEndpoint = probeEndpoint;
        InitializeComponent();
        Control<ComboBox>("LlmPresetBox").ItemsSource = NovaSettingsData.Presets.Select(p => p.Name).ToArray();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (_active) return;
        _active = true;
        var lifecycle = ++_lifecycle;
        _lifetime = new CancellationTokenSource();
        _services.SettingsStore.Changed += OnSettingsChanged;
        try
        {
            await RefreshSettingsAsync();
            if (!_active || lifecycle != _lifecycle || _settings is null) return;
            _services.StarcloudId.SessionChanged += OnSessionChanged;
            await RefreshMemoryAsync();
            await RefreshPermissionsAsync();
        }
        catch { if (_active) Status("Nova 设置读取失败，原文件已保留。请重新进入页面重试。"); }
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        _active = false; _revision++; _lifecycle++;
        _services.SettingsStore.Changed -= OnSettingsChanged;
        if (_services.StarcloudId is not null) _services.StarcloudId.SessionChanged -= OnSessionChanged;
        _lifetime?.Cancel(); _lifetime?.Dispose(); _lifetime = null;
        CloseEditor();
        _quota = null; _quotaSession = null; _quotaCheckedAt = null;
        _checkinSession = null; _signedToday = false;
    }

    private void OnSettingsChanged() => Dispatcher.UIThread.Post(async () =>
    {
        if (!_active) return;
        try { await RefreshSettingsAsync(); }
        catch { Status("设置刷新失败，请重新进入页面重试。"); }
    });

    private void OnSessionChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (!_active) return;
        _quota = null; _quotaSession = null; _quotaCheckedAt = null;
        _checkinSession = null; _signedToday = false;
        UpdateAccount(); ApplyQuota(); UpdateCheckin();
    });

    private async Task RefreshSettingsAsync()
    {
        var revision = ++_revision;
        var settings = await _services.SettingsStore.ReadAsync();
        if (!_active || revision != _revision) return;
        _settings = settings;
        _painting = true;
        try { Control<ToggleSwitch>("GatewaySwitch").IsChecked = settings.NovaGatewayEnabled; }
        finally { _painting = false; }
        UpdateAccount(); RefreshProfiles(); ApplyQuota(); UpdateCheckin();
        Control<StackPanel>("SettingsBody").IsEnabled = !_saving;
    }

    private void UpdateAccount()
    {
        var session = _services.StarcloudId.Current;
        Control<Grid>("LoginForm").IsVisible = session is null;
        Control<Grid>("AccountInfo").IsVisible = session is not null;
        var secrets = Secrets();
        Control<TextBlock>("UserSub").Text = session is null ? ""
            : NovaSettingsData.HideCredentials($"{session.DisplayName} · {session.UserId}", secrets);
        Control<TextBlock>("AccountAvatarText").Text = session is null || string.IsNullOrWhiteSpace(session.DisplayName)
            ? "?" : System.Globalization.StringInfo.GetNextTextElement(session.DisplayName).ToUpperInvariant();
    }

    private string?[] Secrets() => (_settings?.NovaLlmProfiles.Select(p => (string?)p.ApiKey) ?? [])
        .Append(_settings?.NovaLlmApiKey).Append(_services.StarcloudId?.Current?.ApiKey)
        .Append(Control<TextBox>("LlmKeyBox").Text).ToArray();

    private void Status(string text)
    {
        Control<TextBlock>("PageStatus").Text = NovaSettingsData.HideCredentials(text, Secrets());
        Control<TextBlock>("PageStatus").IsVisible = text.Length > 0;
    }

    private void LlmHint(string text)
    {
        Control<TextBlock>("LlmSaveHint").Text = NovaSettingsData.HideCredentials(text, Secrets());
        Control<TextBlock>("LlmSaveHint").IsVisible = text.Length > 0;
    }

    private async Task<bool> SaveAsync(Action<LauncherSettings> update)
    {
        if (!_active || _saving) return false;
        var lifecycle = _lifecycle;
        await _saveGate.WaitAsync();
        _saving = true; Control<StackPanel>("SettingsBody").IsEnabled = false;
        try
        {
            await _services.SettingsStore.UpdateAsync(update);
            if (!_active || lifecycle != _lifecycle) return false;
            await RefreshSettingsAsync();
            if (_active) Status("");
            return true;
        }
        catch
        {
            if (_active)
            {
                Status("设置保存失败，未确认保存成功。请检查本机数据目录权限后重试。");
                try { await RefreshSettingsAsync(); } catch { }
            }
            return false;
        }
        finally
        {
            _saving = false;
            if (_active) Control<StackPanel>("SettingsBody").IsEnabled = _settings is not null;
            _saveGate.Release();
        }
    }

    private async void Gateway_Toggled(object? sender, RoutedEventArgs e)
    {
        if (_painting || _settings is null || !_active || _saving) return;
        var enabled = Control<ToggleSwitch>("GatewaySwitch").IsChecked == true;
        await SaveAsync(s => s.NovaGatewayEnabled = enabled);
    }

    private void ApplyQuota()
    {
        if (_settings is null) return;
        var session = _services.StarcloudId.Current;
        var quota = session == _quotaSession ? _quota : null;
        var hint = NovaSettingsData.QuotaHint(_settings, session, quota);
        Control<StackPanel>("QuotaBody").IsVisible = hint.Length == 0;
        Control<TextBlock>("QuotaHintText").IsVisible = hint.Length > 0;
        Control<TextBlock>("QuotaHintText").Text = hint;
        Control<Button>("QuotaRefreshBtn").IsEnabled = !_quotaBusy && NovaGatewayClient.IsQuotaRelevant(_settings, session);
        if (hint.Length > 0 || quota is null) return;
        Control<TextBlock>("QuotaUsedText").Text = NovaGatewayClient.UsedText(quota);
        Control<TextBlock>("QuotaRemainingText").Text = NovaGatewayClient.RemainingText(quota);
        Control<ProgressBar>("QuotaBar").Value = quota.UsedRatio * 100;
        Control<TextBlock>("QuotaResetText").Text = NovaGatewayClient.ResetText(quota.ResetAt)
            + " · " + NovaGatewayClient.CheckedText(_quotaCheckedAt);
        Control<Border>("QuotaChip").Background = new SolidColorBrush(Color.Parse(quota.Exhausted ? "#E24A44" : quota.RemainingRatio < .2 ? "#FFE0A0" : "#FFD21A"));
    }

    private async void QuotaRefresh_Click(object? sender, RoutedEventArgs e)
    {
        if (_quotaBusy || _settings is null || _lifetime is null) return;
        var session = _services.StarcloudId.Current;
        if (!NovaGatewayClient.IsQuotaRelevant(_settings, session)) return;
        var cancellation = _lifetime.Token;
        _quotaBusy = true; ApplyQuota();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var quota = await NovaGatewayClient.FetchQuotaAsync(session!.ApiKey, timeout.Token);
            if (cancellation.IsCancellationRequested || !_active || session != _services.StarcloudId.Current) return;
            if (quota is not { Limit: > 0 } || quota.Used < 0 || quota.Remaining < 0)
            { Status("未能取得有效额度。已有数值保留为上次查询结果，请稍后刷新。"); return; }
            _quota = quota; _quotaSession = session; _quotaCheckedAt = DateTimeOffset.Now;
            // The Core cache has no account owner: never display it blindly after a login change.
            await SaveAsync(s => { if (session == _services.StarcloudId.Current) s.CacheQuota(quota); });
        }
        catch { if (_active && !cancellation.IsCancellationRequested) Status("额度刷新失败，请稍后重试。"); }
        finally { _quotaBusy = false; if (_active) ApplyQuota(); }
    }

    private void RefreshProfiles()
    {
        if (_settings is null) return;
        var list = Control<StackPanel>("ProfileList"); list.Children.Clear();
        var rows = NovaSettingsData.ProfileRows(_settings, _services.StarcloudId.Current?.ApiKey);
        Control<StackPanel>("ProfileEmptyText").IsVisible = rows.Count == 0;
        foreach (var row in rows)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8 };
            var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            heading.Children.Add(new TextBlock { Text = row.Name, FontSize = 12, FontWeight = FontWeight.Medium });
            if (row.IsActive) heading.Children.Add(new TextBlock { Text = "当前使用", FontSize = 11 });
            var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(heading);
            var detail = new TextBlock { Text = row.Detail }; detail.Classes.Add("novaHint"); text.Children.Add(detail);
            grid.Children.Add(text);
            var activate = new Button { Content = "设为当前", FontSize = 12, Padding = new Thickness(10, 4), IsVisible = !row.IsActive, VerticalAlignment = VerticalAlignment.Center };
            activate.Click += async (_, _) => await SaveAsync(s => NovaSettingsData.ActivateProfile(s, row.Id));
            Grid.SetColumn(activate, 1); grid.Children.Add(activate);
            var delete = new Button { Content = "删除", FontSize = 12, Padding = new Thickness(10, 4), VerticalAlignment = VerticalAlignment.Center };
            delete.Click += async (_, _) =>
            {
                if (await ConfirmAsync("删除模型", "删除后该模型的 API Key 也会从本机移除，确定吗？", "删除"))
                    if (await SaveAsync(s => NovaSettingsData.DeleteProfile(s, row.Id))) LlmHint("已删除模型。");
            };
            Grid.SetColumn(delete, 2); grid.Children.Add(delete);
            list.Children.Add(new Border { Child = grid, Padding = new Thickness(10, 8), CornerRadius = new CornerRadius(8) });
        }
    }

    private void LlmAddOpen_Click(object? sender, RoutedEventArgs e)
    {
        CloseEditor();
        Control<Border>("LlmAddPanel").IsVisible = true; Control<Button>("LlmAddOpenBtn").IsVisible = false;
        Control<ComboBox>("LlmPresetBox").SelectedIndex = 0;
        ApplyPreset(); LlmHint("");
    }

    private void LlmPreset_SelectionChanged(object? sender, SelectionChangedEventArgs e) => ApplyPreset();
    private void ApplyPreset()
    {
        var index = Control<ComboBox>("LlmPresetBox").SelectedIndex;
        if (index < 0 || index >= NovaSettingsData.Presets.Count) return;
        _editorRevision++; _probe?.Cancel();
        var preset = NovaSettingsData.Presets[index];
        Control<TextBox>("LlmBaseUrlBox").Text = preset.BaseUrl;
        Control<TextBox>("LlmBaseUrlBox").IsReadOnly = preset.BaseUrl.Length > 0;
        Control<TextBox>("ProfileNameBox").Text = preset.Name.Split(' ', '（')[0];
        Control<TextBox>("LlmKeyBox").Text = "";
        Control<TextBox>("LlmKeyBox").PlaceholderText = preset.KeyRequired ? "请输入服务商 API Key" : "可留空";
        Control<ComboBox>("LlmModelSuggestions").ItemsSource = preset.Models;
        Control<ComboBox>("LlmModelSuggestions").SelectedIndex = preset.Models.Length > 0 ? 0 : -1;
        Control<TextBox>("LlmModelBox").Text = preset.Models.FirstOrDefault() ?? "";
        Control<TextBlock>("LlmTestHint").IsVisible = false;
    }

    private void LlmModel_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Control<ComboBox>("LlmModelSuggestions").SelectedItem is string model) Control<TextBox>("LlmModelBox").Text = model;
    }

    private async void LlmAdd_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var index = Control<ComboBox>("LlmPresetBox").SelectedIndex;
            if (index < 0 || index >= NovaSettingsData.Presets.Count) { LlmHint("请选择服务商。"); return; }
            var profile = NovaSettingsData.CreateProfile(Control<TextBox>("ProfileNameBox").Text ?? "",
                Control<TextBox>("LlmBaseUrlBox").Text ?? "", Control<TextBox>("LlmKeyBox").Text ?? "",
                Control<TextBox>("LlmModelBox").Text ?? "", NovaSettingsData.Presets[index].KeyRequired);
            if (await SaveAsync(s => NovaSettingsData.AddProfile(s, profile)))
            { CloseEditor(); LlmHint("已保存模型档案；第一个模型自动设为当前。保存不代表已通过连接测试。"); }
        }
        catch (ArgumentException ex) { LlmHint(ex.Message); }
        catch { LlmHint("模型档案保存失败，请重试。"); }
    }

    private async void LlmTest_Click(object? sender, RoutedEventArgs e)
    {
        if (_lifetime is null) return;
        string address;
        try { address = NovaSettingsData.ValidateEndpoint(Control<TextBox>("LlmBaseUrlBox").Text ?? ""); }
        catch (ArgumentException ex) { LlmHint(ex.Message); return; }
        _probe?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _probe = request;
        var revision = ++_editorRevision;
        var key = Control<TextBox>("LlmKeyBox").Text ?? "";
        var typedModel = Control<TextBox>("LlmModelBox").Text ?? "";
        Control<Button>("LlmTestBtn").IsEnabled = false;
        var hint = Control<TextBlock>("LlmTestHint"); hint.IsVisible = true; hint.Text = "正在读取服务商模型列表…";
        try
        {
            var result = await _probeEndpoint(address, key, request.Token);
            if (request.IsCancellationRequested || revision != _editorRevision || !_active
                || key != (Control<TextBox>("LlmKeyBox").Text ?? "")
                || address != NovaSettingsData.ValidateEndpoint(Control<TextBox>("LlmBaseUrlBox").Text ?? "")) return;
            // Never render an upstream error body: it may echo credentials.
            if (!result.Ok) { hint.Text = result.StatusCode > 0 ? $"连接失败（HTTP {result.StatusCode}），请检查地址、凭据和服务商状态。" : "连接失败或超时，请检查服务是否启动及网络状态。"; return; }
            var models = result.Models.Where(m => !Secrets().Any(s => !string.IsNullOrEmpty(s) && m.Contains(s, StringComparison.Ordinal))).ToArray();
            Control<ComboBox>("LlmModelSuggestions").ItemsSource = models;
            if (typedModel == (Control<TextBox>("LlmModelBox").Text ?? ""))
                Control<TextBox>("LlmModelBox").Text = typedModel.Length > 0 ? typedModel : models.FirstOrDefault() ?? "";
            hint.Text = models.Length == 0 ? "连接正常，服务商未列出可用模型，请手动填写模型名。"
                : typedModel.Length > 0 && !models.Contains(typedModel) ? $"连接正常，返回 {models.Length} 个模型；填写的模型不在列表中，请重新选择。"
                : $"连接正常，已读取 {models.Length} 个模型。";
        }
        catch { if (_active && !request.IsCancellationRequested && revision == _editorRevision) hint.Text = "连接测试失败，请检查接入配置后重试。"; }
        finally
        {
            if (ReferenceEquals(_probe, request)) { _probe = null; Control<Button>("LlmTestBtn").IsEnabled = true; }
        }
    }

    private void CloseEditor()
    {
        _editorRevision++; _probe?.Cancel(); _probe = null;
        Control<TextBox>("LlmKeyBox").Text = ""; Control<TextBlock>("LlmTestHint").IsVisible = false;
        Control<Border>("LlmAddPanel").IsVisible = false; Control<Button>("LlmAddOpenBtn").IsVisible = true;
        Control<Button>("LlmTestBtn").IsEnabled = true;
    }
    private void LlmAddCancel_Click(object? sender, RoutedEventArgs e) => CloseEditor();

    private async Task<bool> ConfirmAsync(string title, string message, string action)
    {
        var dialog = new ThemedDialog { Title = title, Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 420, Margin = new Thickness(20) },
            PrimaryButtonText = action, CloseButtonText = "取消", DefaultButton = DialogButton.Close };
        return await dialog.ShowAsync(TopLevel.GetTopLevel(this) as Window) == DialogResult.Primary && _active;
    }

    private async void Login_Click(object? sender, RoutedEventArgs e)
    {
        if (_lifetime is null) return;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var id = new TextBox { PlaceholderText = "Starcloud ID" };
        var password = new TextBox { PlaceholderText = "密码", PasswordChar = '●' };
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 360 };
        var body = new StackPanel { Spacing = 10, Margin = new Thickness(20), Width = 360 };
        body.Children.Add(new TextBlock { Text = "登录 Starcloud ID", FontWeight = FontWeight.SemiBold });
        body.Children.Add(id); body.Children.Add(password); body.Children.Add(hint);
        var dialog = new ThemedDialog { Title = "登录 Starcloud ID", Content = body, PrimaryButtonText = "登录", CloseButtonText = "取消", DefaultButton = DialogButton.Primary };
        using var registration = cancellation.Token.Register(() => Dispatcher.UIThread.Post(() => { if (dialog.IsVisible) dialog.CloseWithResult(DialogResult.None); }));
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            if (string.IsNullOrWhiteSpace(id.Text) || string.IsNullOrEmpty(password.Text)) { hint.Text = "请输入账户和密码。"; return; }
            dialog.IsPrimaryButtonEnabled = false;
            try
            {
                await _services.StarcloudId.LoginAsync(id.Text, password.Text, cancellation.Token);
                if (!cancellation.IsCancellationRequested) dialog.CloseWithResult(DialogResult.Primary);
            }
            catch { if (!cancellation.IsCancellationRequested) hint.Text = "登录失败，请检查账户、密码和网络后重试。"; }
            finally { password.Text = ""; dialog.IsPrimaryButtonEnabled = true; }
        };
        dialog.Closed += (_, _) => { cancellation.Cancel(); password.Text = ""; };
        await dialog.ShowAsync(TopLevel.GetTopLevel(this) as Window);
        if (_active) { UpdateAccount(); ApplyQuota(); UpdateCheckin(); }
    }

    private async void Logout_Click(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmAsync("退出登录", "退出后会删除本机保存的 Starcloud ID 会话。确定退出吗？", "退出")) return;
        try { _services.StarcloudId.Logout(); UpdateAccount(); ApplyQuota(); UpdateCheckin(); }
        catch { Status("退出未完全完成，请检查本机会话文件权限后重试。"); }
    }

    private async void MemoryRefresh_Click(object? sender, RoutedEventArgs e) => await RefreshMemoryAsync();
    private async Task RefreshMemoryAsync()
    {
        var lifecycle = _lifecycle;
        try
        {
            var memory = await Task.Run(() => NovaSettingsData.ReadMemory(LauncherPaths.NovaMomentsFile));
            if (!_active || lifecycle != _lifecycle) return;
            Control<TextBlock>("MemoryStatsText").Text = memory.Stats;
            Control<SelectableTextBlock>("MemoryReportText").Text = NovaSettingsData.HideCredentials(memory.Report, Secrets());
        }
        catch
        {
            if (!_active) return;
            Control<TextBlock>("MemoryStatsText").Text = "游戏记录读取失败，统计未知。";
            Control<SelectableTextBlock>("MemoryReportText").Text = "本机文件已保留，请检查游戏记录文件后刷新。";
        }
    }

    private async Task RefreshPermissionsAsync()
    {
        var lifecycle = _lifecycle;
        try
        {
            var permissions = await Task.Run(() =>
            {
                if (!File.Exists(LauncherPaths.NovaPermissionsFile)) return new List<NovaPermission>();
                return System.Text.Json.JsonSerializer.Deserialize<List<NovaPermission>>(File.ReadAllText(LauncherPaths.NovaPermissionsFile))
                    ?? throw new InvalidDataException();
            });
            if (!_active) return;
            if (lifecycle != _lifecycle) return;
            string Describe(string key) => "本机保存的许可：" + NovaPermissionStore.LevelText(permissions.FirstOrDefault(p => p.Key == key)?.Resolve() ?? NovaPermissionLevel.Off) + "（执行服务未接入）";
            Control<TextBlock>("ComputerPermissionText").Text = Describe(NovaPermissionStore.Computer);
            Control<TextBlock>("RecordingPermissionText").Text = Describe(NovaPermissionStore.Recording);
            Control<TextBlock>("GamePermissionText").Text = Describe(NovaPermissionStore.GameControl);
        }
        catch
        {
            if (!_active) return;
            Control<TextBlock>("ComputerPermissionText").Text = "本机许可文件读取失败，状态未知。";
            Control<TextBlock>("RecordingPermissionText").Text = "本机许可文件读取失败，状态未知。";
            Control<TextBlock>("GamePermissionText").Text = "本机许可文件读取失败，状态未知。";
        }
    }

    private void UpdateCheckin()
    {
        var session = _services.StarcloudId.Current;
        var signed = session is not null && session == _checkinSession && _signedToday;
        Control<Button>("CheckinPageBtn").IsEnabled = session is not null && !signed && !_checkinBusy;
        Control<Button>("CheckinPageBtn").Content = session is null ? "登录后签到" : signed ? "已签到" : "签到领 token";
        Control<Button>("CheckinRefreshBtn").IsEnabled = session is not null && !_checkinBusy;
        if (session is null) Control<TextBlock>("CheckinPageStatus").Text = "登录 Starcloud ID 后可每日签到领 token。";
        else if (session != _checkinSession) Control<TextBlock>("CheckinPageStatus").Text = "签到状态未知，可点击刷新状态。";
    }

    private async void CheckinRefresh_Click(object? sender, RoutedEventArgs e) => await CheckinAsync(false);
    private async void Checkin_Click(object? sender, RoutedEventArgs e) => await CheckinAsync(true);
    private async Task CheckinAsync(bool write)
    {
        var session = _services.StarcloudId.Current;
        if (_checkinBusy || session is null || _settings is null || _lifetime is null) return;
        var cancellation = _lifetime.Token;
        _checkinBusy = true; UpdateCheckin();
        try
        {
            var client = new NovaSettingsCheckinClient(CheckinHttp);
            var status = await client.RequestAsync(session, write, cancellation);
            if (cancellation.IsCancellationRequested || !_active || session != _services.StarcloudId.Current) return;
            _checkinSession = session; _signedToday = status.SignedToday;
            Control<TextBlock>("CheckinPageStatus").Text = status.Summary;
        }
        catch { if (_active && !cancellation.IsCancellationRequested) Control<TextBlock>("CheckinPageStatus").Text = "签到服务请求失败，状态未知。"; }
        finally { _checkinBusy = false; if (_active) UpdateCheckin(); }
    }
}
