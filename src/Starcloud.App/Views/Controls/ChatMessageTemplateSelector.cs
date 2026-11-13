using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Starcloud.App.ViewModels;

namespace Starcloud.App.Views.Controls;

/// <summary>Avalonia data template selection for Nova's shared message rows.</summary>
public sealed class ChatMessageTemplateSelector : IDataTemplate
{
    public IDataTemplate? MineTemplate { get; set; }
    public IDataTemplate? TheirsTemplate { get; set; }
    public IDataTemplate? SeparatorTemplate { get; set; }
    public bool Match(object? data) => data is NovaChatMessageViewModel;
    public Control? Build(object? data)
    {
        var template = data switch
        {
            NovaChatMessageViewModel { IsSeparator: true } => SeparatorTemplate,
            NovaChatMessageViewModel { IsMine: true } => MineTemplate,
            _ => TheirsTemplate,
        };
        return template?.Build(data);
    }
}

