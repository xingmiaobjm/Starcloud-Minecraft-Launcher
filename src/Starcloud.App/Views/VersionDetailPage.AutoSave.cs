using Starcloud.App.Services;
using Starcloud.App.Services.Contracts;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Starcloud.Core.Services;
using global::Stellaria.Controls.Controls;

namespace Starcloud.App.Views;

public partial class VersionDetailPage
{
    private readonly SemaphoreSlim _autoSaveGate = new(1, 1);
    private CancellationTokenSource? _autoSaveSession, _autoSaveDelay;
    private VersionDetailProfileEdit? _autoSaveBaseline;
    private bool _autoSaveInitialized, _autoSaveNeedsRefresh;
    private int _autoSaveGeneration;
    private long _autoSaveRevision;

    /// <summary>Call once after XAML has loaded. No timer runs while idle.</summary>
    public void InitializeAutoSave()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_autoSaveInitialized) return;
        _autoSaveInitialized = true;
        // 环境变量区已改为动态行（EnvironmentPanel + Env_TextChanged 自带 QueueAutoSave），不再有 EnvironmentInput。
        foreach (var name in new[] { "CategoryInput", "NoteInput", "ServerInput", "GameDirectoryInput",
                     "PreCommandInput", "PostCommandInput", "JvmArgumentsInput", "GameArgumentsInput" })
            Named<TextBox>(name).PropertyChanged += AutoSaveInputChanged;
        foreach (var name in new[] { "IsolationInput", "MemoryModeInput", "JavaModeInput", "WindowModeInput", "FullscreenInput", "LanguageInput" })
            Named<Control>(name).PropertyChanged += AutoSaveInputChanged;
        foreach (var name in new[] { "WidthInput", "HeightInput" })
            Named<NumberBox>(name).PropertyChanged += AutoSaveInputChanged;
        Named<Slider>("MaximumMemorySlider").PropertyChanged += AutoSaveInputChanged;
        Named<ComboBox>("JavaCandidates").SelectionChanged += (_, e) =>
        {
            if (!_updatingJava && ReferenceEquals(e.Source, Named<ComboBox>("JavaCandidates"))) QueueAutoSave();
        };
        DetachedFromVisualTree += (_, _) => CancelAutoSave();
    }

    private void AutoSaveInputChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if ((sender is TextBox && e.Property == TextBox.TextProperty) ||
            (e.Property.Name == "SelectedIndex" && sender is Control { Name: "IsolationInput" or "MemoryModeInput" or "JavaModeInput" or "WindowModeInput" or "FullscreenInput" or "LanguageInput" }) ||
            (sender is NumberBox && e.Property == NumberBox.ValueProperty) ||
            (sender is Slider && e.Property == Slider.ValueProperty))
            QueueAutoSave();
    }

    /// <summary>
    /// Call before changing _generation/_item or populating controls. This is an
    /// invalidation hook, not a substitute for awaiting FlushAutoSaveAsync first.
    /// </summary>
    public void BeginAutoSaveLoad() => CancelAutoSave();

    /// <summary>Call only after a successful load, after _loading becomes false.</summary>
    public void CompleteAutoSaveLoad()
    {
        Dispatcher.UIThread.VerifyAccess();
        CancelAutoSave();
        if (!_ready || _loading || _item is null || _profile is null) return;
        _autoSaveGeneration = _generation;
        _autoSaveBaseline = ReadEdit();
        _autoSaveSession = new CancellationTokenSource();
    }

    /// <summary>Forced detach/abandon: cancel delays and writes still waiting for the disk gate.</summary>
    public void CancelAutoSave()
    {
        Dispatcher.UIThread.VerifyAccess();
        CancelAutoSaveDelay();
        _autoSaveSession?.Cancel();
        _autoSaveSession?.Dispose();
        _autoSaveSession = null;
        _autoSaveBaseline = null;
        _autoSaveNeedsRefresh = false;
    }

    private void CancelAutoSaveDelay()
    {
        // The delay task owns disposal; do not dispose a token source still in use by Task.Delay.
        var delay = _autoSaveDelay;
        _autoSaveDelay = null;
        delay?.Cancel();
    }

    /// <summary>Call after updating a non-control backing field (for example _javaOverride).</summary>
    public void QueueAutoSave()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!AutoSaveIsCurrent || _loading || !_ready) return;
        ++_autoSaveRevision; // Do not discard edits arriving while a write is awaiting disk I/O.
        CancelAutoSaveDelay();
        // Capture the edit at the deadline, after other handlers have updated backing fields
        // such as _memoryEdited/_javaOverride. Property notification ordering must not lose it.
        var delay = new CancellationTokenSource();
        _autoSaveDelay = delay;
        _ = AutoSaveAfterDelayAsync(delay);
    }

    private async Task AutoSaveAfterDelayAsync(CancellationTokenSource delay)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500), delay.Token);
            if (!ReferenceEquals(_autoSaveDelay, delay)) return;
            _autoSaveDelay = null;
            await PersistAutoSaveAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (AutoSaveIsCurrent) Named<TextBlock>("StatusText").Text = $"自动保存失败：{error.Message}";
        }
        finally
        {
            if (ReferenceEquals(_autoSaveDelay, delay)) _autoSaveDelay = null;
            delay.Dispose();
        }
    }

    private bool AutoSaveIsCurrent => _autoSaveSession is { IsCancellationRequested: false } &&
        _autoSaveGeneration == _generation && _item is not null;

    /// <summary>
    /// Must be awaited BEFORE navigation, switching versions, closing, launching or manual save.
    /// False means retain the page (validation/busy/I/O failure). A successful flush does not
    /// invalidate the session: call BeginAutoSaveLoad/CancelAutoSave only when leaving is committed.
    /// </summary>
    public async Task<bool> FlushAutoSaveAsync()
    {
        Dispatcher.UIThread.VerifyAccess();
        CancelAutoSaveDelay();
        if (!AutoSaveIsCurrent) return !_loading && (!_loadedSuccessfully || _item is null);
        var session = _autoSaveSession;
        if (!await PersistAutoSaveAsync())
        {
            if (ReferenceEquals(session, _autoSaveSession)) CancelAutoSaveDelay();
            return false;
        }
        if (!ReferenceEquals(session, _autoSaveSession) || !AutoSaveIsCurrent) return false;
        // Autosaves update the local header only. Refresh the shared list once at an explicit
        // boundary, not once per keystroke/burst, and never reload the editor from a snapshot.
        if (_autoSaveNeedsRefresh)
        {
            _autoSaveNeedsRefresh = false;
            try { await LauncherUi.State.RefreshAsync(); }
            catch (Exception error)
            {
                if (ReferenceEquals(session, _autoSaveSession) && AutoSaveIsCurrent)
                    Named<TextBlock>("StatusText").Text = $"已保存；列表刷新失败：{error.Message}";
            }
        }
        // Refresh yields to input too: drain and validate edits made during that await.
        var saved = ReferenceEquals(session, _autoSaveSession) && await PersistAutoSaveAsync();
        if (ReferenceEquals(session, _autoSaveSession)) CancelAutoSaveDelay();
        return saved;
    }

    private async Task<bool> PersistAutoSaveAsync()
    {
        if (!AutoSaveIsCurrent || _loading) return false;
        var session = _autoSaveSession!;
        var token = session.Token;
        try
        {
            await _autoSaveGate.WaitAsync(token);
        }
        catch (OperationCanceledException) { return false; }
        try
        {
            while (ReferenceEquals(session, _autoSaveSession) && AutoSaveIsCurrent)
            {
                if (_loading || _saving)
                {
                    Named<TextBlock>("StatusText").Text = "有活动操作，请完成后重试保存。";
                    return false;
                }
                var item = _item!;
                var revision = _autoSaveRevision;
                var edit = ReadEdit();
                // Validate even when equal to the initial snapshot: invalid loaded data must
                // not be allowed to leave merely because no dirty event was observed.
                edit.ApplyTo(new VersionProfile());
                if (edit == _autoSaveBaseline) { CancelAutoSaveDelay(); return true; }
                if (_working)
                {
                    Named<TextBlock>("StatusText").Text = "有活动操作，请完成后重试保存。";
                    return false;
                }
                await _services.VersionManagement.UpdateProfileAsync(item, profile =>
                {
                    // This callback runs INSIDE AppServices' disk gate. Checking only before
                    // awaiting UpdateVersionProfileAsync would let queued stale pages write.
                    token.ThrowIfCancellationRequested();
                    edit.ApplyTo(profile);
                });
                if (!ReferenceEquals(session, _autoSaveSession) || !AutoSaveIsCurrent) return false;
                _autoSaveBaseline = edit;
                _autoSaveNeedsRefresh = true;
                // Patch only editor-owned fields; do not restore the UI from a stale profile.
                edit.ApplyTo(_profile!);
                _settings = _services.Settings;
                var root = InstanceLayout.GameRoot(item.RootDirectory, item.Id, InstanceLayout.IsIsolated(_profile!, _settings), _profile!);
                if (!PlatformInfo.PathComparer.Equals(root, _gameRoot))
                {
                    CancelContent();
                    _gameRoot = root;
                    Named<StackPanel>("ContentRows").Children.Clear();
                    Named<TextBlock>("ContentHint").Text = "隔离设置已保存，请刷新内容列表。";
                }
                UpdateHeader(_profile!);
                Named<TextBlock>("GameRootText").Text = _gameRoot;
                UpdateModes();
                Named<TextBlock>("StatusText").Text = "版本设置已自动保存";
                if (revision == _autoSaveRevision && ReadEdit() == edit)
                {
                    CancelAutoSaveDelay();
                    return true;
                }
                // Serialize the next snapshot, including edits made while awaiting the first.
            }
            return false;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        catch (Exception error)
        {
            if (ReferenceEquals(session, _autoSaveSession) && AutoSaveIsCurrent)
                Named<TextBlock>("StatusText").Text = $"保存失败：{error.Message}";
            return false; // Keep the dirty snapshot; an explicit flush or new edit can retry.
        }
        finally { _autoSaveGate.Release(); }
    }
}
