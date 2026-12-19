// 外壳级提示条（Toast）：所有页面与 ViewModel 的统一反馈出口。
//
// 提示条由主窗口外壳里的 ToastHost 承载（见 ToastHost.cs）：浮在页面之上、不参与页面布局，
// 也不像独立窗口那样脱离外壳，位置与样式在所有页面保持一致。
//
// 调用方只关心两件事：说什么、是正常信息还是错误信息。
// 用法：Toast.Show("已取消启动。"); Toast.Show("启动失败：…", ToastKind.Error);

using Avalonia.Threading;

namespace Starcloud.App.Views.Controls;

/// <summary>提示条类型：只区分正常信息与错误信息，只影响左侧色条。</summary>
public enum ToastKind
{
    Normal,
    Error,
}

/// <summary>外壳级提示条入口：把文案交给主窗口外壳里的 <see cref="ToastHost"/> 显示。</summary>
public static class Toast
{
    /// <summary>最近一条提交过的提示文案（诊断与回归测试断言用；提示消失后仍保留）。</summary>
    public static string? LastMessage { get; private set; }

    /// <summary>最近一条提示的类型。</summary>
    public static ToastKind LastKind { get; private set; }

    /// <summary>当前外壳里同时显示的提示条数量；外壳未挂载时为 0。</summary>
    public static int ActiveCount => Host?.ActiveCount ?? 0;

    internal static ToastHost? Host { get; private set; }

    /// <summary>在窗口外壳顶部左侧弹出一条提示；省略 <paramref name="kind"/> 为正常信息。</summary>
    /// <param name="duration">停留时长；省略时 3.2 秒。</param>
    public static void Show(string? message, ToastKind kind = ToastKind.Normal, TimeSpan? duration = null)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        // 调用方可能在后台线程（例如下载完成回调）：统一回到 UI 线程再交给外壳。
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => Show(message, kind, duration));
            return;
        }

        LastMessage = message;
        LastKind = kind;
        Host?.Push(message, kind, duration ?? TimeSpan.FromSeconds(3.2));
    }

    internal static void AttachHost(ToastHost host) => Host = host;

    internal static void DetachHost(ToastHost host)
    {
        if (ReferenceEquals(Host, host)) Host = null;
    }
}
