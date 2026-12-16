using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Starcloud.Core.Plugins.Portable;
using Starcloud.Core.Services;

namespace Starcloud.App.Views;

/// <summary>插件页「跨端插件」区：.scplug 的安装 / 列表 / 兼容性 / 声明式面板 / 动作。</summary>
public sealed class PortablePluginsModel : ObservableObject
{
    private readonly PortablePluginStore _store;
    private readonly Func<string, Task> _copy;
    private readonly Func<string, Task<bool>> _openUrl;

    public ObservableCollection<PortablePluginRow> Plugins { get; } = [];

    public PortablePluginsModel(PortablePluginStore store,
        Func<string, Task> copy, Func<string, Task<bool>> openUrl)
    {
        _store = store;
        _copy = copy;
        _openUrl = openUrl;
    }

    private string _status = "";
    public string Status
    {
        get => _status;
        private set
        {
            if (!SetProperty(ref _status, value)) return;
            OnPropertyChanged(nameof(HasStatus));
            // 提示统一走框架层 Toast，不再在页面里占一条横幅。
            if (value.Length > 0) Starcloud.App.Ui.Controls.Toast.Show(value);
        }
    }
    public bool HasStatus => Status.Length > 0;

    private string _error = "";
    public string Error
    {
        get => _error;
        private set
        {
            if (!SetProperty(ref _error, value)) return;
            OnPropertyChanged(nameof(HasError));
            if (value.Length > 0) Starcloud.App.Ui.Controls.Toast.Show(value, Starcloud.App.Ui.Controls.ToastKind.Error);
        }
    }
    public bool HasError => Error.Length > 0;

    public bool IsEmpty => Plugins.Count == 0;

    public void Notify(string text) => Status = text;

    public void Reload()
    {
        Plugins.Clear();
        foreach (var installed in _store.List())
        {
            Plugins.Add(BuildRow(installed));
        }
        OnPropertyChanged(nameof(IsEmpty));
    }

    private PortablePluginRow BuildRow(PortableInstalledPlugin installed)
    {
        var row = new PortablePluginRow(installed, this);
        foreach (var entry in installed.Manifest.Entries)
        {
            var entryRow = new PortableEntryRow { Title = entry.Title.Length > 0 ? entry.Title : entry.Id };
            foreach (var widget in entry.Widgets)
            {
                entryRow.Widgets.Add(BuildWidget(installed, entry, widget));
            }
            row.Entries.Add(entryRow);
        }
        return row;
    }

    private PortableWidgetRow BuildWidget(PortableInstalledPlugin installed,
        PortablePluginEntry entry, PortablePluginWidget widget)
    {
        var kind = widget.Type is "button" or "link" or "switch" ? widget.Type : "text";
        var row = new PortableWidgetRow
        {
            PluginId = installed.Manifest.Id,
            Kind = kind,
            Text = widget.Text,
            Url = widget.Url,
            Key = widget.Key,
            Action = widget.Action,
        };
        var canRun = installed.Enabled && installed.Validation.Runnable;
        if (kind == "button")
        {
            var action = widget.Action;
            var known = action is not null && PortablePluginSpec.ActionTypes.Contains(action.Type);
            var permitted = action?.RequiredPermission is null || installed.Manifest.HasPermission(action.RequiredPermission);
            row.Enabled = canRun && known && permitted;
            row.Hint = !canRun ? "插件当前不可运行"
                : action is null ? "未声明动作"
                : !known ? $"未知动作：{action.Type}"
                : !permitted ? $"缺少权限：{action.RequiredPermission}"
                : "";
        }
        else if (kind == "link")
        {
            var okUrl = Uri.TryCreate(widget.Url, UriKind.Absolute, out var uri) && uri.Scheme == "https";
            var permitted = installed.Manifest.HasPermission("link.open");
            row.Enabled = canRun && okUrl && permitted;
            row.Hint = !canRun ? "插件当前不可运行"
                : !okUrl ? "链接只允许 https"
                : !permitted ? "缺少权限：link.open"
                : "";
        }
        else if (kind == "switch")
        {
            var permitted = installed.Manifest.HasPermission("state.write");
            var hasKey = !string.IsNullOrWhiteSpace(widget.Key);
            row.Value = hasKey ? _store.GetState(installed.Manifest.Id, widget.Key!, widget.Default) : widget.Default;
            row.Enabled = canRun && permitted && hasKey;
            row.Hint = !canRun ? "插件当前不可运行"
                : !permitted ? "缺少权限：state.write"
                : !hasKey ? "缺少 key（不会持久化）"
                : "";
            row.OnToggle = value =>
            {
                if (hasKey) _store.SetState(installed.Manifest.Id, widget.Key!, value);
            };
        }
        return row;
    }

    public async Task InstallAsync(string path)
    {
        try
        {
            var installed = _store.InstallFromFile(path);
            Reload();
            Status = $"已安装 {installed.Manifest.Name} v{installed.Manifest.Version}";
            Error = "";
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
        await Task.CompletedTask;
    }

    public void Uninstall(PortablePluginRow row)
    {
        try
        {
            _store.Uninstall(row.Manifest.Id);
            Reload();
            Status = $"已卸载 {row.Manifest.Name}";
            Error = "";
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
    }

    public void SetEnabled(PortablePluginRow row, bool enabled)
    {
        _store.SetEnabled(row.Manifest.Id, enabled);
        Status = $"{row.Manifest.Name} 已{(enabled ? "启用" : "停用")}";
        // Row 的 Enabled setter 在 ToggleSwitch 绑定回调里执行；异步重建列表避免重入。
        Dispatcher.UIThread.Post(Reload);
    }

    public async Task InvokeAsync(PortableWidgetRow row)
    {
        if (!row.Enabled || row.Action is null) return;
        var action = row.Action;
        switch (action.Type)
        {
            case "toast":
                Status = action.Message ?? row.Text;
                break;
            case "copy":
                await _copy(action.Message ?? row.Text);
                Status = "已复制";
                break;
            case "openUrl":
                if (await _openUrl(action.Url ?? row.Url ?? "")) Status = "已在浏览器打开";
                else Error = "无法打开链接";
                break;
            case "setState":
                if (!string.IsNullOrWhiteSpace(action.Key))
                {
                    _store.SetState(row.PluginId, action.Key!, action.Value);
                    Status = $"已写入状态 {action.Key}={action.Value}";
                }
                break;
        }
    }

    public async Task OpenLinkAsync(PortableWidgetRow row)
    {
        if (!row.Enabled || string.IsNullOrWhiteSpace(row.Url)) return;
        if (await _openUrl(row.Url!)) Status = "已在浏览器打开";
        else Error = "无法打开链接";
    }
}

public sealed class PortablePluginRow : ObservableObject
{
    private readonly PortablePluginsModel _owner;
    private bool _suppress;

    public PortablePluginRow(PortableInstalledPlugin installed, PortablePluginsModel owner)
    {
        _owner = owner;
        Installed = installed;
        _suppress = true;
        Enabled = installed.Enabled;
        _suppress = false;
    }

    public PortableInstalledPlugin Installed { get; }
    public PortablePluginManifest Manifest => Installed.Manifest;
    public PortablePluginValidation Validation => Installed.Validation;

    public string Title => $"{Manifest.Name} v{Manifest.Version}";
    public string Subtitle => string.IsNullOrWhiteSpace(Manifest.Description)
        ? $"by {Manifest.Author}"
        : $"by {Manifest.Author} · {Manifest.Description}";
    public string CompatibilityText => Validation.Runnable
        ? (Validation.Warnings.Count > 0 ? "可用（有提示）" : "当前平台可用")
        : !Validation.PlatformCompatible ? "不兼容当前平台"
        : !Validation.LauncherCompatible ? $"需要启动器 ≥ {Manifest.MinLauncherVersion}"
        : "清单无效";
    public bool Compatible => Validation.Runnable;
    public string PermissionText => Manifest.Permissions.Count == 0
        ? "权限：无"
        : "权限：" + string.Join("、", Manifest.Permissions);
    public string WarningText => Validation.Warnings.Count == 0
        ? ""
        : "提示：" + string.Join("；", Validation.Warnings);
    public bool HasWarning => Validation.Warnings.Count > 0;
    public string ErrorText => Validation.Errors.Count == 0
        ? ""
        : "错误：" + string.Join("；", Validation.Errors);
    public bool HasError => Validation.Errors.Count > 0;
    public ObservableCollection<PortableEntryRow> Entries { get; } = [];

    private bool _enabled;
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (!SetProperty(ref _enabled, value) || _suppress) return;
            _owner.SetEnabled(this, value);
        }
    }
}

public sealed class PortableEntryRow
{
    public string Title { get; init; } = "";
    public ObservableCollection<PortableWidgetRow> Widgets { get; } = [];
}

public sealed class PortableWidgetRow : ObservableObject
{
    public string Kind { get; init; } = "text";
    public string Text { get; init; } = "";
    public string? Url { get; init; }
    public string? Key { get; init; }
    public string? Hint { get; set; }
    public PortablePluginAction? Action { get; init; }
    public string PluginId { get; set; } = "";
    public Action<bool>? OnToggle { get; set; }

    public bool IsText => Kind == "text";
    public bool IsButton => Kind == "button";
    public bool IsLink => Kind == "link";
    public bool IsSwitch => Kind == "switch";
    public bool HasHint => !string.IsNullOrEmpty(Hint);

    private bool _enabled = true;
    public bool Enabled { get => _enabled; set => SetProperty(ref _enabled, value); }

    private bool _value;
    public bool Value
    {
        get => _value;
        set
        {
            if (!SetProperty(ref _value, value)) return;
            OnToggle?.Invoke(value);
        }
    }
}
