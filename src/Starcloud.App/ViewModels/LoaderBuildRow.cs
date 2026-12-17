using System.IO;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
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

    private static readonly Dictionary<string, IImage?> IconCache = new();

    /// <summary>构建行前面的加载器标志；同一加载器只解码一次。</summary>
    public IImage? Icon
    {
        get
        {
            if (IconCache.TryGetValue(Kind, out var cached)) return cached;
            var icon = LoadIcon(Kind);
            IconCache[Kind] = icon;
            return icon;
        }
    }

    private static IImage? LoadIcon(string kind)
    {
        var file = kind switch
        {
            "legacyfabric" => "fabric",           // 没有专属图标，沿用 Fabric 标志
            "forge" or "neoforge" or "fabric" or "quilt" => kind,
            _ => "anvil",
        };
        try
        {
            using var stream = AssetLoader.Open(new Uri($"avares://Starcloud.App/Assets/MC-Icons/{file}.png"));
            return new Bitmap(stream);
        }
        catch (IOException)
        {
            // 资源缺失时退回「无图标」，不影响构建列表本身可用。
            return null;
        }
    }

    private bool _selected;
    public bool Selected
    {
        get => _selected;
        set => SetProperty(ref _selected, value);
    }
}
