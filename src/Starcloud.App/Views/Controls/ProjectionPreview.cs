using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Starcloud.App.ViewModels;
using Starcloud.Core.Services;

namespace Starcloud.App.Views.Controls;

public sealed class ProjectionPreview : UserControl
{
    private readonly Grid _host = new();
    private readonly TextBlock _message = new()
    {
        Foreground = Brushes.LightGray,
        TextWrapping = TextWrapping.Wrap,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(24),
    };
    private readonly Button _retry = new()
    {
        Content = "重新加载预览",
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(16),
        IsVisible = false,
    };
    private NativeWebView? _web;
    private TaskCompletionSource _ready = NewCompletion();
    private ProjectionPreviewData? _data;
    private CancellationTokenSource? _sending;
    private bool _active;
    private bool _spaceMode;
    private bool _recovering;
    private int _generation;
    private long _requestSerial;
    private static bool _spaceHintShown;

    public event Action<bool>? SpaceModeChanged;
    public event Action<string>? StatusChanged;
    public bool IsSpaceMode => _spaceMode;

    public ProjectionPreview()
    {
        _host.Background = new SolidColorBrush(Color.Parse("#161616"));
        _host.Children.Add(_message);
        _host.Children.Add(_retry);
        Content = _host;
        _retry.Click += async (_, _) => await ReloadAsync();
        Unloaded += (_, _) => Suspend();
    }

    private static TaskCompletionSource NewCompletion() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task ShowAsync(ProjectionPreviewData data, CancellationToken cancellationToken = default)
    {
        _data = data;
        _active = true;
        await SendAsync(data, cancellationToken);
    }

    public async Task ResumeAsync()
    {
        _active = true;
        if (_data is { } data) await SendAsync(data, CancellationToken.None);
    }

    public void Suspend()
    {
        _active = false;
        _sending?.Cancel();
        SetSpaceMode(false);
        DestroyWebView();
    }

    public void Clear()
    {
        _data = null;
        _sending?.Cancel();
        SetSpaceMode(false);
        DestroyWebView();
        _message.Text = "正在读取投影…";
        _message.IsVisible = true;
        _retry.IsVisible = false;
    }

    public async Task ExitSpaceAsync()
    {
        SetSpaceMode(false);
        if (_web is { } web && _ready.Task.IsCompletedSuccessfully)
        {
            try { await PostAsync(web, "{\"type\":\"exitSpace\"}"); }
            catch (Exception error) { LauncherLog.Write("projection-preview", error.Message); }
        }
    }

    private NativeWebView CreateWebView()
    {
        if (_web is { } existing) return existing;
        var page = Path.Combine(AppContext.BaseDirectory, "Assets", "Lab", "projection-viewer.html");
        if (!File.Exists(page)) throw new FileNotFoundException("找不到投影预览页面。", page);
        _ready = NewCompletion();
        var pageUri = new UriBuilder(Uri.UriSchemeFile, string.Empty) { Path = Path.GetFullPath(page) }.Uri;
        var web = new NativeWebView { Background = _host.Background, Source = pageUri };
        web.EnvironmentRequested += ConfigureEnvironment;
        web.WebMessageReceived += ReceiveMessage;
        web.NavigationCompleted += NavigationCompleted;
        web.ProcessTerminated += ProcessTerminated;
        web.NewWindowRequested += (_, args) => args.Handled = true;
        _web = web;
        _host.Children.Insert(0, web);
        return web;
    }

    private static void ConfigureEnvironment(object? sender, WebViewEnvironmentRequestedEventArgs args)
    {
        args.EnableDevTools = false;
        if (args is WindowsWebView2EnvironmentRequestedEventArgs windows)
        {
            windows.UserDataFolder = Path.Combine(LauncherPaths.DataDir, "projection-webview");
            windows.AdditionalBrowserArguments = "--disable-backgrounding-occluded-windows --disable-renderer-backgrounding --disable-background-timer-throttling";
            if (int.TryParse(Environment.GetEnvironmentVariable("STARCLOUD_WEBVIEW_DEBUG_PORT"), out var port) && port is > 1023 and <= 65535)
                windows.AdditionalBrowserArguments += $" --remote-debugging-port={port}";
        }
    }

    private void NavigationCompleted(object? sender, WebViewNavigationCompletedEventArgs args)
    {
        if (!ReferenceEquals(sender, _web)) return;
        if (!args.IsSuccess)
            _ready.TrySetException(new InvalidOperationException("投影预览页面加载失败。"));
    }

    private void ReceiveMessage(object? sender, WebMessageReceivedEventArgs args)
    {
        if (!ReferenceEquals(sender, _web)) return;
        try
        {
            if (args.Body is not { } messageBody) return;
            using var document = JsonDocument.Parse(messageBody);
            var message = document.RootElement;
            if (message.ValueKind == JsonValueKind.String)
            {
                if (message.GetString() is not { } nestedBody) return;
                using var decoded = JsonDocument.Parse(nestedBody);
                HandleMessage(decoded.RootElement);
            }
            else HandleMessage(message);
        }
        catch (JsonException error) { LauncherLog.Write("projection-preview", error.Message); }
    }

    private void HandleMessage(JsonElement message)
    {
        if (!message.TryGetProperty("type", out var type)) return;
        switch (type.GetString())
        {
            case "ready":
                _ready.TrySetResult();
                _message.IsVisible = false;
                _retry.IsVisible = false;
                break;
            case "space":
                SetSpaceMode(message.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.True);
                break;
            case "hintShown":
                _spaceHintShown = true;
                break;
            case "error":
                SetSpaceMode(false);
                ShowError(message.TryGetProperty("text", out var text) ? text.GetString() ?? "预览渲染失败。" : "预览渲染失败。");
                break;
        }
    }

    private async Task SendAsync(ProjectionPreviewData data, CancellationToken cancellationToken)
    {
        _sending?.Cancel();
        var sending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _sending = sending;
        var generation = ++_generation;
        try
        {
            var web = CreateWebView();
            _message.Text = "正在加载 3D 预览…";
            _message.IsVisible = !_ready.Task.IsCompletedSuccessfully;
            await _ready.Task.WaitAsync(TimeSpan.FromSeconds(25), sending.Token);
            if (!_active || generation != _generation || !ReferenceEquals(web, _web)) return;
            await PostAsync(web, JsonSerializer.Serialize(new { type = "init", firstRun = !_spaceHintShown }));
            var requestId = Interlocked.Increment(ref _requestSerial).ToString(System.Globalization.CultureInfo.InvariantCulture);
            foreach (var message in data.Messages(requestId, sending.Token))
            {
                sending.Token.ThrowIfCancellationRequested();
                if (!_active || generation != _generation || !ReferenceEquals(web, _web)) return;
                await PostAsync(web, message).WaitAsync(sending.Token);
            }
        }
        catch (OperationCanceledException) when (sending.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (_active && generation == _generation) ShowError($"3D 预览不可用：{error.Message}");
        }
        finally
        {
            if (ReferenceEquals(_sending, sending)) _sending = null;
            sending.Dispose();
        }
    }

    private static Task<string?> PostAsync(NativeWebView web, string json)
    {
        var escaped = JsonSerializer.Serialize(json);
        return web.InvokeScript($"(()=>{{const message={escaped};window.dispatchEvent(new MessageEvent('message',{{data:JSON.parse(message)}}));}})();");
    }

    private void SetSpaceMode(bool on)
    {
        if (_spaceMode == on) return;
        _spaceMode = on;
        SpaceModeChanged?.Invoke(on);
    }

    private void ShowError(string text)
    {
        _message.Text = text;
        _message.IsVisible = true;
        _retry.IsVisible = true;
        StatusChanged?.Invoke(text);
        LauncherLog.Write("projection-preview", text);
    }

    private async void ProcessTerminated(object? sender, WebViewProcessTerminatedEventArgs args)
    {
        if (!ReferenceEquals(sender, _web) || !_active) return;
        LauncherLog.Write("projection-preview", $"渲染进程退出：{args.Reason}");
        if (_recovering) { ShowError("预览渲染进程已退出，请重新加载。"); return; }
        _recovering = true;
        try
        {
            await Dispatcher.UIThread.InvokeAsync(async () => await ReloadAsync());
        }
        finally { _recovering = false; }
    }

    private async Task ReloadAsync()
    {
        _sending?.Cancel();
        SetSpaceMode(false);
        DestroyWebView();
        if (_active && _data is { } data) await SendAsync(data, CancellationToken.None);
    }

    private void DestroyWebView()
    {
        _generation++;
        _ready.TrySetCanceled();
        if (_web is not { } web) return;
        web.EnvironmentRequested -= ConfigureEnvironment;
        web.WebMessageReceived -= ReceiveMessage;
        web.NavigationCompleted -= NavigationCompleted;
        web.ProcessTerminated -= ProcessTerminated;
        _web = null;
        _host.Children.Remove(web);
    }
}
