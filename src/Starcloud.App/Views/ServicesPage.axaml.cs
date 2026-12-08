using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Starcloud.App.Services;
using Starcloud.Stellaria.Kernel;

namespace Starcloud.App.Views;

/// <summary>一行服务：一个契约 + 它的提供者列表 + 当前选择。</summary>
public sealed class ServicesRow : INotifyPropertyChanged
{
    private string _selected = "";
    private readonly Action<string, string>? _select;

    public ServicesRow(string contractName, string title, IReadOnlyList<string> providers, string current,
        Action<string, string>? select)
    {
        ContractName = contractName;
        Title = title;
        Providers = providers;
        _selected = current;
        _select = select;
    }

    public string ContractName { get; }
    public string Title { get; }
    public IReadOnlyList<string> Providers { get; }
    public bool CanSelect => Providers.Count > 1;
    public string CurrentText => $"当前：{_selected}";

    public string SelectedProvider
    {
        get => _selected;
        set
        {
            if (string.IsNullOrWhiteSpace(value) || value == _selected) return;
            _selected = value;
            _select?.Invoke(ContractName, value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(CurrentText));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class ServicesPageModel : INotifyPropertyChanged
{
    private string _status = "";
    public ObservableCollection<ServicesRow> Rows { get; } = [];
    public bool IsEmpty => Rows.Count == 0;
    public string Status { get => _status; private set { _status = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasStatus)); } }
    public bool HasStatus => !string.IsNullOrWhiteSpace(Status);

    public void Reload(IKernel? kernel)
    {
        Rows.Clear();
        if (kernel is null)
        {
            Status = "内核尚未就绪。";
            OnPropertyChanged(nameof(IsEmpty));
            return;
        }

        var groups = kernel.Services.Snapshot
            .GroupBy(service => service.Contract)
            .Where(group => group.Select(s => s.ProviderId).Distinct().Count() > 1)
            .OrderBy(group => group.Key.Name, StringComparer.Ordinal);

        foreach (var group in groups)
        {
            var providers = group.Select(s => s.ProviderId).Distinct().OrderBy(id => id, StringComparer.Ordinal).ToArray();
            var current = kernel.ProviderOf(group.Key)?.Descriptor.Id ?? providers[0];
            Rows.Add(new ServicesRow(
                group.Key.FullName ?? group.Key.Name,
                FriendlyName(group.Key),
                providers,
                current,
                (contract, id) =>
                {
                    kernel.SetProvider(contract, id);
                    Status = $"已选择 {id}；新启动的插件将使用它。";
                }));
        }

        Status = Rows.Count == 0 ? "当前没有多实现契约。" : "";
        OnPropertyChanged(nameof(IsEmpty));
    }

    private static string FriendlyName(Type contract) => contract.Name switch
    {
        "IHostFileSystem" => "宿主文件系统",
        "IHostProcess" => "宿主进程",
        "IHostShell" => "宿主外壳",
        "IGameLaunchBackend" => "游戏启动后端",
        "IDownloadEngine" => "下载引擎",
        "IVersionCatalog" => "版本清单",
        "ILoaderDetector" => "加载器识别",
        "IProjectionEngine" => "投影引擎",
        "IProjectionLibrary" => "投影库",
        "ISkinLibrary" => "皮肤来源",
        "ISaveSync" => "存档同步",
        _ => contract.Name,
    };

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public partial class ServicesPage : UserControl
{
    private readonly ServicesPageModel _model = new();

    public ServicesPage()
    {
        AvaloniaXamlLoader.Load(this);
        DataContext = _model;
        AttachedToVisualTree += (_, _) => _model.Reload(AppServices.Instance.Kernel);
    }
}
