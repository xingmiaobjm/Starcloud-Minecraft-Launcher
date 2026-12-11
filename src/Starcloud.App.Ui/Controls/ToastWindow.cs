// 提示条的非模态宿主窗口。
//
// 为什么是独立窗口而不是页面内的浮层：提示要浮在主窗口之上，并且不能占任何页面布局、
// 不能因为页面滚动或切换而错位。非模态的关键是三条：不抢焦点（ShowActivated=false）、
// 点击穿透（WS_EX_TRANSPARENT）、不出现在任务栏与 Alt+Tab（WS_EX_TOOLWINDOW）。

using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Media;

namespace Starcloud.App.Ui.Controls;

/// <summary>无边框、透明、不可交互的提示窗口。生命周期由 <see cref="Toast"/> 管理。</summary>
public sealed class ToastWindow : Window
{
    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x00000020;
    private const long WsExToolWindow = 0x00000080;
    private const long WsExNoActivate = 0x08000000;

    private static readonly List<ToastWindow> LiveWindows = [];

    /// <summary>当前已打开的提示窗口（诊断与测试用）。</summary>
    public static IReadOnlyList<ToastWindow> Live => LiveWindows;

    public ToastWindow()
    {
        WindowDecorations = WindowDecorations.None;
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowInTaskbar = false;
        ShowActivated = false; // 非模态：弹出时不抢主窗口焦点
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        Focusable = false;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (!LiveWindows.Contains(this)) LiveWindows.Add(this);
        MakeClickThrough();
    }

    protected override void OnClosed(EventArgs e)
    {
        LiveWindows.Remove(this);
        base.OnClosed(e);
    }

    /// <summary>
    /// Windows 专用：让鼠标点击落到下面的窗口，并避免提示窗口获得焦点或进入 Alt+Tab。
    /// 其它平台退回普通窗口——仍是非模态的，只是会吃掉点击。
    /// </summary>
    private void MakeClickThrough()
    {
        if (!OperatingSystem.IsWindows()) return;
        if (TryGetPlatformHandle() is not { } handle) return;
        var style = GetWindowLongPtr(handle.Handle, GwlExStyle).ToInt64();
        SetWindowLongPtr(handle.Handle, GwlExStyle,
            (IntPtr)(style | WsExTransparent | WsExNoActivate | WsExToolWindow));
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);
}
