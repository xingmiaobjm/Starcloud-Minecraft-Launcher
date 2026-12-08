using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Threading;
using Starcloud.App.ViewModels;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Core.Services;

namespace Starcloud.App.Services;

public enum NovaState { Idle, Thinking, HasPlan, Offline }

/// <summary>Shared conversation; all observable changes run on Avalonia's UI thread.</summary>
public sealed class NovaRuntime : INotifyPropertyChanged
{
    public static NovaRuntime Instance { get; } = new(AppServices.Instance);
    private readonly AppServices? _services;
    private readonly Func<LauncherSettings> _settings;
    private readonly ObservableCollection<NovaChatMessageViewModel> _messages = [];
    private readonly List<NovaChatTurn> _history = [];
    private readonly Dictionary<NovaChatMessageViewModel, (string Root, string? Instance)> _planContexts = [];
    private readonly object _gate = new();
    private Task? _initialization;
    private NovaService? _nova;
    private NovaActionLog? _actionLog;
    private StarcloudIdService? _starcloudId;
    private NovaToolRegistry? _tools;
    private Func<StarcloudIdService, NovaService>? _novaFactory;
    private CancellationTokenSource? _request;
    private int _busy;
    private bool _isBusy;
    private string _providerText = "正在读取模型配置…", _errorText = "";

    public NovaRuntime() : this(AppServices.Instance) { }
    public NovaRuntime(AppServices services)
    {
        _services = services; _settings = () => services.Settings;
        Messages = new ReadOnlyObservableCollection<NovaChatMessageViewModel>(_messages);
    }
    /// <summary>Reuse an existing Core graph, including its transport, in another host or test.</summary>
    public NovaRuntime(NovaService nova, Func<LauncherSettings> settings, NovaActionLog actionLog)
    {
        _nova = nova; _settings = settings; _actionLog = actionLog; _initialization = Task.CompletedTask;
        Messages = new ReadOnlyObservableCollection<NovaChatMessageViewModel>(_messages);
    }
    public ReadOnlyObservableCollection<NovaChatMessageViewModel> Messages { get; }
    public bool IsBusy => _isBusy;
    public bool IsEmpty => Messages.Count == 0;
    public bool HasError => ErrorText.Length > 0;
    public string ErrorText => _errorText;
    public string ProviderText => _providerText;
    public string? CurrentInstance { get; private set; }
    public NovaState State { get; private set; } = NovaState.Offline;
    public string StateText => State switch
    { NovaState.Thinking => "正在处理…", NovaState.HasPlan => "等待确认", NovaState.Idle => "待命", _ => "本地模式" };
    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<NovaState>? StateChanged;
    public event Action<NovaChatMessageViewModel>? MessageUpdated;
    public event Action<string>? InputRequested;
    public event Action? LogChanged;

    public async Task InitializeAsync()
    {
        Task initialization;
        lock (_gate) initialization = _initialization ??= InitializeCoreAsync();
        try { await initialization.ConfigureAwait(false); await OnUiAsync(RefreshState); }
        catch (Exception ex)
        {
            lock (_gate) if (ReferenceEquals(_initialization, initialization)) _initialization = null;
            await OnUiAsync(() => SetError("Nova 初始化失败：" + SafeError(ex)));
            throw;
        }
    }
    private async Task InitializeCoreAsync()
    {
        await _services!.Runtime.EnsureInitializedAsync().ConfigureAwait(false);
        await Task.Run(() =>
        {
            var s = _services;
            var permissions = new NovaPermissionStore(); // Read existing grants, never upgrade them.
            _actionLog = new NovaActionLog();
            _starcloudId = s.StarcloudId;
            var mods = new ModrinthService(s.Download, s.ResourceCache);
            var diagnostics = new GameDiagnosticsService(s.Installer, s.Manifest);
            var conflicts = new ModConflictService();
            var saves = new SaveService();
            var translation = s.SearchTranslation;
            var library = new ContentLibraryService(s.Download, mods, s.Manifest, _settings);
            // The full write/system host is not ported. Register read tools only.
            // Local Core capabilities can still propose explicitly confirmed NovaPlans.
            _tools = new NovaToolRegistry(new NovaToolContext
            {
                Manifest = s.Manifest, Installer = s.Installer, Mods = mods, Library = library, Settings = _settings,
                LoaderDetector = s.Kernel.Get<ILoaderDetector>(),
                Diagnostics = diagnostics, Conflicts = conflicts, Saves = saves, Java = s.Java,
                Crash = new CrashAnalysisService(s.Installer), Translation = translation,
                Permissions = permissions, Store = s.Accounts, Accounts = s.LaunchAccount, Preflight = s.Preflight,
            }, readOnlyOnly: true);
            _novaFactory = identity => new NovaService(mods, diagnostics, conflicts, permissions, _actionLog,
                new NovaMomentsService(), new NovaInviteService(s.Installer, s.Manifest, s.Java, s.Launcher, s.Download,
                    detector: s.Kernel.Get<ILoaderDetector>()),
                saves, _tools, identity, translation, new NovaLlmGateway(_settings));
            _nova = _novaFactory(_starcloudId);
        }).ConfigureAwait(false);
    }
    /// <summary>Reject blank/concurrent input. History excludes the current input to avoid duplication.</summary>
    public async Task<bool> SendAsync(string input, bool fullLog = false, CancellationToken ct = default)
    {
        input = input.Trim();
        if (input.Length == 0 || Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return false;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_gate) _request = request;
        NovaChatMessageViewModel? reply = null;
        try
        {
            await OnUiAsync(() =>
            {
                SetBusy(true); SetError(""); Add(new NovaChatMessageViewModel("user", input));
                reply = new NovaChatMessageViewModel("assistant", "") { IsPending = true }; Add(reply);
            });
            await InitializeAsync().WaitAsync(request.Token).ConfigureAwait(false);
            request.Token.ThrowIfCancellationRequested();
            // Login/logout updates the same session service used by account UI and chat.
            if (_services is not null) await OnUiAsync(RefreshState);
            _nova!.SetCurrentInstance(CurrentInstance ?? _settings().LastVersion);
            var context = (_settings().DotMinecraft, CurrentInstance ?? _settings().LastVersion);
            NovaPlan? plan = null;
            var stream = _nova.ChatStreamAsync(input, _settings(), _history.ToArray(), request.Token, fullLog: fullLog,
                onFullReply: result => plan = result.Plan,
                onToolStarted: name =>
                {
                    var label = _tools?.Find(name)?.DisplayName ?? name;
                    Dispatcher.UIThread.Post(() => { reply!.ToolStatus = "正在" + label + "…"; reply.IsPending = false; });
                });
            await foreach (var delta in stream.ConfigureAwait(false))
            {
                request.Token.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(delta)) continue;
                await OnUiAsync(() =>
                {
                    reply!.Content += delta; reply.IsPending = false; reply.ToolStatus = ""; MessageUpdated?.Invoke(reply);
                });
            }
            request.Token.ThrowIfCancellationRequested();
            await OnUiAsync(() =>
            {
                if (reply!.Content.Length > 0) Remember(input, reply.Content);
                if (plan is not null)
                {
                    var proposal = new NovaChatMessageViewModel("assistant", "", plan);
                    _planContexts.Add(proposal, context); Add(proposal);
                }
                else if (reply.Content.Length == 0) reply.Notice = "模型没有返回正文，请检查模型配置后重试。";
            });
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        { await OnUiAsync(() => { if (reply is not null) reply.Notice = "已停止生成；以上保留已收到的内容。"; }); }
        catch (Exception ex)
        {
            await OnUiAsync(() =>
            {
                var error = "请求失败：" + SafeError(ex);
                if (reply is not null) reply.Notice = error; SetError(error);
            });
        }
        finally
        {
            lock (_gate) _request = null;
            await OnUiAsync(() =>
            {
                if (reply is not null) { reply.IsPending = false; reply.ToolStatus = ""; MessageUpdated?.Invoke(reply); }
                Interlocked.Exchange(ref _busy, 0); SetBusy(false);
            });
        }
        return true;
    }
    public void CancelCurrent() { lock (_gate) _request?.Cancel(); }
    /// <summary>Only an explicit UI confirmation executes a plan from this conversation.</summary>
    public async Task ConfirmPlanAsync(NovaChatMessageViewModel message, CancellationToken ct = default)
    {
        if (!Messages.Contains(message) || message.Plan is not { } plan || message.PlanState != "pending"
            || Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_gate) _request = request;
        try
        {
            await OnUiAsync(() => { SetBusy(true); SetError(""); });
            var settings = _settings();
            if (!_planContexts.TryGetValue(message, out var context)
                || context.Root != settings.DotMinecraft || context.Instance != (CurrentInstance ?? settings.LastVersion))
            { await OnUiAsync(() => message.PlanState = "expired"); return; }
            await OnUiAsync(() => message.PlanState = "running");
            var result = await Task.Run(() => _actionLog!.ExecuteConfirmedAsync(plan, request.Token), request.Token).ConfigureAwait(false);
            await OnUiAsync(() =>
            { message.ResultText = result; message.PlanState = "done"; Remember($"用户已确认执行「{plan.Title}」。", result); });
        }
        catch (OperationCanceledException)
        {
            await OnUiAsync(() =>
            { message.PlanState = "cancelled"; message.Notice = "已请求停止；已完成的步骤不会自动撤销，请检查执行结果。"; });
        }
        catch (Exception ex)
        { await OnUiAsync(() => { message.ResultText = SafeError(ex); message.PlanState = "failed"; }); }
        finally
        {
            lock (_gate) _request = null;
            await OnUiAsync(() =>
            { Interlocked.Exchange(ref _busy, 0); SetBusy(false); LogChanged?.Invoke(); MessageUpdated?.Invoke(message); });
        }
    }
    public void CancelPlan(NovaChatMessageViewModel message)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (IsBusy || !Messages.Contains(message) || message.Plan is not { } plan || message.PlanState != "pending") return;
        _actionLog!.LogCancelled(plan); message.PlanState = "cancelled"; _planContexts.Remove(message);
        LogChanged?.Invoke(); RefreshState();
    }
    public void ClearConversation()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (IsBusy) return;
        foreach (var message in Messages.Where(m => m.IsPlanPending)) CancelPlan(message);
        _messages.Clear(); _history.Clear(); _planContexts.Clear(); Changed(nameof(IsEmpty)); SetError(""); RefreshState();
    }
    public void RequestInput(string text) => Dispatcher.UIThread.Post(() => InputRequested?.Invoke(text));
    public void SetCurrentInstance(string? instance) => Dispatcher.UIThread.Post(() =>
    { CurrentInstance = instance; _nova?.SetCurrentInstance(instance); Changed(nameof(CurrentInstance)); });
    private void Remember(string input, string output)
    {
        _history.Add(new NovaChatTurn("user", input)); _history.Add(new NovaChatTurn("assistant", output));
        if (_history.Count > 20) _history.RemoveRange(0, _history.Count - 20);
    }
    private void Add(NovaChatMessageViewModel message)
    { message.RuntimeBusy = IsBusy; _messages.Add(message); Changed(nameof(IsEmpty)); }
    private void SetBusy(bool value)
    {
        _isBusy = value; foreach (var message in Messages) message.RuntimeBusy = value;
        Changed(nameof(IsBusy)); RefreshState();
    }
    private void RefreshState()
    {
        var settings = _settings(); var profile = settings.ReadyLlmProfile();
        var cloud = NovaGatewayClient.CanUse(settings, _starcloudId?.Current);
        _providerText = profile is not null ? $"模型：{profile.Model}" : cloud ? "Starcloud 云端网关"
            : "本地功能可用；模型对话需要在设置中接入模型或登录 Starcloud ID。";
        Changed(nameof(ProviderText));
        var next = IsBusy ? NovaState.Thinking : Messages.Any(m => m.IsPlanPending) ? NovaState.HasPlan
            : profile is not null || cloud ? NovaState.Idle : NovaState.Offline;
        if (State == next) return;
        State = next; Changed(nameof(State)); Changed(nameof(StateText)); StateChanged?.Invoke(next);
    }
    private void SetError(string text) { _errorText = text; Changed(nameof(ErrorText)); Changed(nameof(HasError)); }
    private string SafeError(Exception error)
    {
        var text = error.Message;
        var keys = _settings().NovaLlmProfiles.Select(p => p.ApiKey).Append(_starcloudId?.Current?.ApiKey);
        foreach (var key in keys.Where(k => !string.IsNullOrWhiteSpace(k))) text = text.Replace(key!, "[凭据已隐藏]", StringComparison.Ordinal);
        return text;
    }
    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    private static async Task OnUiAsync(Action action)
    { if (Dispatcher.UIThread.CheckAccess()) action(); else await Dispatcher.UIThread.InvokeAsync(action); }
}

