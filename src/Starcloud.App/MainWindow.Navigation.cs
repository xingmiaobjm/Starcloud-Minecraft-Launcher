using Avalonia.Controls;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Threading;
using Starcloud.App.Services;
using Starcloud.App.Shell;
using Starcloud.App.Views;

namespace Starcloud.App;

public partial class MainWindow
{
    private Task<bool>? _shellNavigation, _shellClose;
    private bool _shellClosePending, _allowGuardedClose;
    private object? _committedNavigation, _committedFooter;
    private int _shellInputLocks;
    private bool _shellHostWasEnabled;

    /// <summary>
    /// All shell entry points share this boundary. A rejected transition leaves the
    /// editor, selected route and expanded navigation pane intact.
    /// </summary>
    public Task<bool> NavigateToPageAsync(string pageName, string? context = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(pageName);
        var detailRoute = pageName.Equals("version-detail", StringComparison.OrdinalIgnoreCase) ||
                          pageName.Equals("VersionDetail", StringComparison.OrdinalIgnoreCase);
        var route = detailRoute ? null : _routes.FirstOrDefault(r => r.Id.Equals(pageName, StringComparison.OrdinalIgnoreCase));
        if (!detailRoute && route is null) throw new ArgumentException($"未知页面：{pageName}", nameof(pageName));

        RestoreCommittedSelection(); // SelectionChanged has already changed the sidebar selection.
        if (_windowLifetime.IsCancellationRequested || _shellClosePending || _shellNavigation is not null)
            return Task.FromResult(false);
        if (detailRoute && string.IsNullOrWhiteSpace(context))
        {
            AppServices.Instance.State.ReportError("未指定要打开的版本。");
            return Task.FromResult(false);
        }

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _shellNavigation = completion.Task;
        LockShellContent();
        // Run immediately: ordinary routes without a detail editor still commit
        // synchronously, preserving the existing public void navigation contract.
        _ = CompleteNavigationAsync(route, context, completion);
        return completion.Task;
    }

    private async Task CompleteNavigationAsync(ShellRoute? route, string? context, TaskCompletionSource<bool> completion)
    {
        var success = false;
        VersionDetailPage? stagedDetail = null;
        try
        {
            var oldDetail = _pageHost.Content as VersionDetailPage;
            var item = route is null
                ? AppServices.Instance.State.InstalledVersions.FirstOrDefault(v => v.Id == context)
                  ?? throw new InvalidOperationException($"未找到已安装版本 {context}。")
                : null;
            if (oldDetail is not null && !await oldDetail.FlushAutoSaveAsync()) return;
            if (_shellClosePending || _windowLifetime.IsCancellationRequested) return;

            Control target;
            if (item is not null)
            {
                if (oldDetail?.CurrentVersionId == item.Id)
                {
                    SetNavigationPaneOpen(false);
                    success = true;
                    return;
                }
                // OpenAsync can reject a load without throwing. Prepare a separate
                // editor so a failed load cannot replace the current draft or UI.
                stagedDetail = new VersionDetailPage();
                await stagedDetail.OpenAsync(item);
                if (stagedDetail.CurrentVersionId != item.Id)
                    throw new InvalidOperationException($"无法打开版本 {item.Id}，已保留当前页面。");
                if (_shellClosePending || _windowLifetime.IsCancellationRequested) return;
                // Also catch programmatic edits made while the new editor loaded.
                if (oldDetail is not null && !await oldDetail.FlushAutoSaveAsync()) return;
                target = stagedDetail;
            }
            else
            {
                if (!_pages.TryGetValue(route!.Id, out var page))
                    _pages[route.Id] = page = route.CreatePage();
                target = page;
            }
            if (_shellClosePending || _windowLifetime.IsCancellationRequested) return;

            if (route?.Id == "Logs" && context == "game") LogsPage.OpenGameSourceOnNextLoad = true;
            AnimatePageTransition(target, IsForwardNavigation(route?.Id));
            CurrentPage = route?.Id ?? "VersionDetail";
            if (route is not null)
            {
                _committedNavigation = _routes[..^2].Contains(route) ? route : null;
                _committedFooter = _routes[^2..].Contains(route) ? route : null;
                RestoreCommittedSelection();
            }
            if (!ReferenceEquals(oldDetail, target)) oldDetail?.CancelAutoSave();
            stagedDetail = null; // The visible page now owns its session.
            SetNavigationPaneOpen(false);
            success = true;
        }
        catch (Exception error)
        {
            AppServices.Instance.State.ReportError(error.Message);
        }
        finally
        {
            stagedDetail?.CancelAutoSave();
            RestoreCommittedSelection();
            UnlockShellContent();
            _shellNavigation = null;
            completion.TrySetResult(success);
        }
    }

    private void RestoreCommittedSelection()
    {
        var wasNavigating = _navigating;
        _navigating = true;
        try
        {
            _navigation.SelectedItem = _committedNavigation;
            _footer.SelectedItem = _committedFooter;
        }
        finally { _navigating = wasNavigating; }
    }

    private void LockShellContent()
    {
        if (_shellInputLocks++ != 0) return;
        _shellHostWasEnabled = _pageHost.IsEnabled;
        _pageHost.IsEnabled = false;
    }

    private void UnlockShellContent()
    {
        if (--_shellInputLocks == 0) _pageHost.IsEnabled = _shellHostWasEnabled;
    }

    private static async Task ObserveNavigationAsync(Task<bool> navigation)
    {
        try { await navigation; }
        catch (Exception error) { AppServices.Instance.State.ReportError(error.Message); }
    }


    /// <summary>
    /// 页面切换：同步提交内容，视觉上旧页快照先羽化离场、新页再从相反方向进场。
    /// 方向由侧栏顺序决定（目标在下 → 旧页向上离开，目标在上 → 旧页向下离开）。
    /// </summary>
    private void AnimatePageTransition(Control newContent, bool forward)
    {
        PageTransitionAnimator.Play(this, _pageHost, _pageHost.Content as Control, newContent, forward);
    }

    /// <summary>目标路由在侧栏中位于当前页之下 → 正向（向下）切换。</summary>
    private bool IsForwardNavigation(string? targetPage)
    {
        static int IndexOf(ShellRoute[] routes, string? id)
        {
            if (string.IsNullOrEmpty(id)) return -1;
            // 版本详情从版本页进入，沿用版本页的顺序位置。
            if (string.Equals(id, "VersionDetail", StringComparison.OrdinalIgnoreCase)) id = "Versions";
            for (var i = 0; i < routes.Length; i++)
            {
                if (string.Equals(routes[i].Id, id, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        var from = IndexOf(_routes, CurrentPage);
        var to = IndexOf(_routes, targetPage);
        return from < 0 || to < 0 || to > from;
    }    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_allowGuardedClose || (_pageHost.Content is not VersionDetailPage &&
                                  _shellNavigation is null && !_shellClosePending))
        {
            base.OnClosing(e);
            return;
        }
        e.Cancel = true;
        base.OnClosing(e);
        e.Cancel = true;
        _ = CloseWithFlushAsync();
    }

    /// <summary>Repeated close requests join one flush. False keeps the window editable.</summary>
    public Task<bool> CloseWithFlushAsync()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_windowLifetime.IsCancellationRequested) return Task.FromResult(true);
        if (_shellClose is not null) return _shellClose;
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _shellClose = completion.Task;
        _shellClosePending = true;
        LockShellContent();
        _ = CompleteCloseAsync(completion);
        return completion.Task;
    }

    private async Task CompleteCloseAsync(TaskCompletionSource<bool> completion)
    {
        var closed = false;
        try
        {
            // Let the initial native Closing event finish before re-entering Close.
            await Task.Yield();
            if (_shellNavigation is { } navigation) await navigation;
            var detail = _pageHost.Content as VersionDetailPage;
            if (detail is not null && !await detail.FlushAutoSaveAsync()) return;
            _allowGuardedClose = true;
            Close(); // Other Closing handlers can still veto this final attempt.
            closed = _windowLifetime.IsCancellationRequested;
            if (closed) detail?.CancelAutoSave();
        }
        catch (Exception error)
        {
            AppServices.Instance.State.ReportError(error.Message);
        }
        finally
        {
            _allowGuardedClose = false;
            _shellClosePending = false;
            _shellClose = null;
            UnlockShellContent();
            completion.TrySetResult(closed);
        }
    }
}



