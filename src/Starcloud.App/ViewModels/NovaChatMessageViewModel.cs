using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Layout;
using Starcloud.Core.Services;

namespace Starcloud.App.ViewModels;

/// <summary>A shared row. Provider text and request notices stay separate.</summary>
public sealed class NovaChatMessageViewModel : INotifyPropertyChanged
{
    private string _content, _notice = "", _toolStatus = "", _planState = "pending", _resultText = "";
    private bool _isPending, _runtimeBusy;
    public NovaChatMessageViewModel(string role, string content, NovaPlan? plan = null)
    { Role = role; _content = content; Plan = plan; TimeText = DateTime.Now.ToString("HH:mm"); }
    public string Role { get; }
    public bool IsMine => Role == "user";
    public bool IsSeparator => Role == "separator";
    public string Speaker => IsMine ? "你" : "Nova";
    public HorizontalAlignment Align => IsMine ? HorizontalAlignment.Right : HorizontalAlignment.Left;
    public string TimeText { get; }
    public NovaPlan? Plan { get; }
    public bool HasPlan => Plan is not null;
    public bool HasContent => !string.IsNullOrEmpty(Content);
    public bool HasNotice => !string.IsNullOrEmpty(Notice);
    public bool HasToolStatus => !string.IsNullOrEmpty(ToolStatus);
    public bool CanConfirm => IsPlanPending && !_runtimeBusy;
    public bool IsPlanPending => HasPlan && PlanState == "pending";
    public bool IsPlanRunning => HasPlan && PlanState == "running";
    public string PlanStateText => PlanState switch
    {
        "pending" => "确认后才会执行以上操作。", "running" => "正在执行…",
        "done" => "已完成：" + ResultText, "cancelled" => "已取消",
        "expired" => "实例或游戏目录已改变，请重新提出请求。", _ => "执行失败：" + ResultText,
    };
    public string Content { get => _content; internal set { if (Set(ref _content, value)) Changed(nameof(HasContent)); } }
    public string Notice { get => _notice; internal set { if (Set(ref _notice, value)) Changed(nameof(HasNotice)); } }
    public string ToolStatus { get => _toolStatus; internal set { if (Set(ref _toolStatus, value)) Changed(nameof(HasToolStatus)); } }
    public bool IsPending { get => _isPending; internal set => Set(ref _isPending, value); }
    public string PlanState
    {
        get => _planState;
        internal set
        {
            if (!Set(ref _planState, value)) return;
            Changed(nameof(CanConfirm)); Changed(nameof(IsPlanPending));
            Changed(nameof(IsPlanRunning)); Changed(nameof(PlanStateText));
        }
    }
    public string ResultText { get => _resultText; internal set { if (Set(ref _resultText, value)) Changed(nameof(PlanStateText)); } }
    internal bool RuntimeBusy { set { _runtimeBusy = value; Changed(nameof(CanConfirm)); } }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    private bool Set<T>(ref T field, T value, [CallerMemberName] string property = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value; Changed(property); return true;
    }
}

