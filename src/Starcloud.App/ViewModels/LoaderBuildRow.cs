using CommunityToolkit.Mvvm.ComponentModel;

namespace Starcloud.App.ViewModels;

/// <summary>下载详情页里的一条加载器构建；选中状态原地通知，列表不重建。</summary>
public sealed class LoaderBuildRow : ObservableObject
{
    public LoaderBuildRow(string kind, string version, string sub, bool selected = false)
    {
        Kind = kind;
        Version = version;
        Sub = sub;
        _selected = selected;
    }

    public string Kind { get; }
    public string Version { get; }
    public string Sub { get; }

    private bool _selected;
    public bool Selected
    {
        get => _selected;
        set => SetProperty(ref _selected, value);
    }
}
