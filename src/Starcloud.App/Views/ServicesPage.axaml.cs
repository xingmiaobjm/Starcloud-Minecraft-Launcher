using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Starcloud.App.Services;
using Starcloud.Stellaria.Kernel;
using Starcloud.Stellaria.Kernel.Plugins;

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
    public string Status
    {
        get => _status;
        private set
        {
            _status = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasStatus));
            // 选择结果统一走左上角 Toast，不在设置页里留一行会挤动布局的文本。
            if (!string.IsNullOrWhiteSpace(value))
                Starcloud.App.Views.Controls.Toast.Show(value);
        }
    }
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

        var handled = new HashSet<string>(StringComparer.Ordinal);
        void Select(string contract, string id)
        {
            kernel.SetProvider(contract, id);
            Status = $"已选择 {id}；新启动的插件将使用它。";
            _ = PersistSelectionAsync(contract, id);
        }

        // 领域优先：插件清单里的领域声明已映射成契约，提供者可能来自内置或外部插件。
        foreach (var domain in PluginDomains.All)
        {
            var contract = domain.Contract;
            var contractName = contract.FullName ?? contract.Name;
            var providers = kernel.Providers(contractName);
            if (providers.Count <= 1) continue;
            handled.Add(contractName);
            var current = kernel.SelectedProvider(contract)
                          ?? kernel.ProviderOf(contract)?.Descriptor.Id
                          ?? providers[0];
            Rows.Add(new ServicesRow(
                contractName,
                domain.OfficialSignatureOnly ? $"{domain.DisplayName}（仅限官方签名）" : domain.DisplayName,
                providers,
                current,
                Select));
        }

        // 其余多实现契约（宿主能力等）保持原有行为。
        var groups = kernel.Services.Snapshot
            .GroupBy(service => service.Contract)
            .Where(group => group.Select(s => s.ProviderId).Distinct().Count() > 1)
            .Where(group => !handled.Contains(group.Key.FullName ?? group.Key.Name))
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
                Select));
        }

        Status = Rows.Count == 0 ? "当前没有多实现领域。" : "";
        OnPropertyChanged(nameof(IsEmpty));
    }

    private async Task PersistSelectionAsync(string contract, string providerId)
    {
        try
        {
            await AppServices.Instance.SettingsStore.UpdateAsync(settings =>
            {
                settings.ProviderSelections ??= new Dictionary<string, string>(StringComparer.Ordinal);
                settings.ProviderSelections[contract] = providerId;
            });
            Status = $"已选择 {providerId}；已保存，重启后仍然生效。";
        }
        catch (Exception error)
        {
            Status = $"切换已生效，但保存失败：{error.Message}";
        }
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
        "IJavaRuntimeProvider" => "Java 运行时",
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
