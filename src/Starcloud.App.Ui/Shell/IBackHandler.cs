namespace Starcloud.App.Ui.Shell;

/// <summary>页面级返回处理（详情/浮层）。MainShell 在回首页前先询问当前页。</summary>
public interface IBackHandler
{
    /// <summary>消费返回键返回 true；未处理返回 false。</summary>
    bool HandleBack();
}
