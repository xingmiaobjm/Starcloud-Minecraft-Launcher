// 跨端声明式插件（.scplug）清单与校验：docs/plugin-spec.md 的 Windows 实现。
//
// 目标：同一份包在 Windows / HarmonyOS / Android 渲染同一面板。这里只做纯解析与
// 校验（平台/版本/权限/控件），安装与渲染分别在 PortablePluginStore 与 App 层。

using System.Text.Json;
using System.Text.RegularExpressions;

namespace Starcloud.Core.Plugins.Portable;

public enum PortableHostPlatform
{
    Windows,
    HarmonyOS,
    Android,
}

public static partial class PortablePluginSpec
{
    public const int SupportedSpecVersion = 1;
    public const int SupportedApiVersion = 1;

    public static string PlatformId(PortableHostPlatform platform) => platform switch
    {
        PortableHostPlatform.Windows => "windows",
        PortableHostPlatform.HarmonyOS => "harmonyos",
        _ => "android",
    };

    public static PortableHostPlatform CurrentPlatform =>
        OperatingSystem.IsWindows() ? PortableHostPlatform.Windows
        : OperatingSystem.IsAndroid() ? PortableHostPlatform.Android
        : PortableHostPlatform.Android; // 非 Windows 桌面壳按 Android 口径保守处理

    /// <summary>权限白名单（默认拒绝：未声明即不可用）</summary>
    public static readonly IReadOnlySet<string> Permissions = new HashSet<string>(StringComparer.Ordinal)
    {
        "ui.panel", "ui.toast", "link.open", "state.write", "clipboard.write",
    };

    public static readonly IReadOnlySet<string> Platforms = new HashSet<string>(StringComparer.Ordinal)
    {
        "windows", "harmonyos", "android",
    };

    public static readonly IReadOnlySet<string> WidgetTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "text", "button", "link", "switch",
    };

    public static readonly IReadOnlySet<string> ActionTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "toast", "copy", "openUrl", "setState",
    };

    [GeneratedRegex("^[a-z][a-z0-9._-]{0,63}$")]
    public static partial Regex IdPattern();

    [GeneratedRegex(@"^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$")]
    public static partial Regex SemverPattern();
}

public sealed class PortablePluginAction
{
    public string Type { get; init; } = "";
    public string? Message { get; init; }
    public string? Url { get; init; }
    public string? Key { get; init; }
    public bool Value { get; init; }

    /// <summary>动作执行所需的权限；未知动作为 null。</summary>
    public string? RequiredPermission => Type switch
    {
        "toast" => "ui.toast",
        "copy" => "clipboard.write",
        "openUrl" => "link.open",
        "setState" => "state.write",
        _ => null,
    };
}

public sealed class PortablePluginWidget
{
    public string Id { get; init; } = "";
    public string Type { get; init; } = "text";
    public string Text { get; init; } = "";
    public PortablePluginAction? Action { get; init; }
    public string? Url { get; init; }
    public string? Key { get; init; }
    public bool Default { get; init; }
}

public sealed class PortablePluginEntry
{
    public string Id { get; init; } = "";
    public string Type { get; init; } = "panel";
    public string Title { get; init; } = "";
    public IReadOnlyList<PortablePluginWidget> Widgets { get; init; } = [];
}

public sealed class PortablePluginManifest
{
    public int SpecVersion { get; init; }
    public int ApiVersion { get; init; }
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public string Author { get; init; } = "";
    public string Description { get; init; } = "";
    public string? Homepage { get; init; }
    public string? License { get; init; }
    public string? Icon { get; init; }
    public string? MinLauncherVersion { get; init; }
    public IReadOnlyList<string> Platforms { get; init; } = [];
    public IReadOnlyList<string> Permissions { get; init; } = [];

    /// <summary>跨端插件注册的领域 id（如 game.renderer / device.sync）。</summary>
    public IReadOnlyList<string> Domains { get; init; } = [];
    public IReadOnlyList<PortablePluginEntry> Entries { get; init; } = [];

    public bool HasPermission(string permission) => Permissions.Contains(permission, StringComparer.Ordinal);

    public static PortablePluginManifest Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new FormatException("manifest.json 必须是 JSON 对象");

        int IntProp(params string[] names) => ReadInt(root, names) ?? 0;
        string StrProp(params string[] names) => ReadString(root, names) ?? "";

        var entries = new List<PortablePluginEntry>();
        if (root.TryGetProperty("entries", out var entriesEl) && entriesEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var entryEl in entriesEl.EnumerateArray())
            {
                if (entryEl.ValueKind != JsonValueKind.Object) continue;
                var widgets = new List<PortablePluginWidget>();
                if (entryEl.TryGetProperty("widgets", out var widgetsEl) &&
                    widgetsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var widgetEl in widgetsEl.EnumerateArray())
                    {
                        if (widgetEl.ValueKind != JsonValueKind.Object) continue;
                        widgets.Add(ParseWidget(widgetEl));
                    }
                }
                entries.Add(new PortablePluginEntry
                {
                    Id = ReadString(entryEl, ["id"]) ?? "",
                    Type = ReadString(entryEl, ["type"]) ?? "panel",
                    Title = ReadString(entryEl, ["title"]) ?? "",
                    Widgets = widgets,
                });
            }
        }

        return new PortablePluginManifest
        {
            SpecVersion = IntProp("specVersion", "spec_version"),
            ApiVersion = IntProp("apiVersion", "api_version"),
            Id = StrProp("id"),
            Name = StrProp("name"),
            Version = StrProp("version"),
            Author = StrProp("author"),
            Description = StrProp("description"),
            Homepage = ReadString(root, ["homepage"]),
            License = ReadString(root, ["license"]),
            Icon = ReadString(root, ["icon"]),
            MinLauncherVersion = ReadString(root, ["minLauncherVersion", "min_launcher_version"]),
            Platforms = ReadStringArray(root, "platforms"),
            Permissions = ReadStringArray(root, "permissions"),
            Domains = ReadStringArray(root, "domains"),
            Entries = entries,
        };
    }

    private static PortablePluginWidget ParseWidget(JsonElement el)
    {
        var actionEl = el.TryGetProperty("action", out var a) ? a : default;
        PortablePluginAction? action = null;
        if (actionEl.ValueKind == JsonValueKind.String)
        {
            action = new PortablePluginAction
            {
                Type = actionEl.GetString() ?? "",
                Message = ReadString(el, ["message"]),
            };
        }
        else if (actionEl.ValueKind == JsonValueKind.Object)
        {
            action = new PortablePluginAction
            {
                Type = ReadString(actionEl, ["type"]) ?? "",
                Message = ReadString(actionEl, ["message"]),
                Url = ReadString(actionEl, ["url"]),
                Key = ReadString(actionEl, ["key"]),
                Value = actionEl.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.True,
            };
        }

        return new PortablePluginWidget
        {
            Id = ReadString(el, ["id"]) ?? "",
            Type = ReadString(el, ["type"]) ?? "text",
            Text = ReadString(el, ["text"]) ?? "",
            Action = action,
            Url = ReadString(el, ["url"]),
            Key = ReadString(el, ["key"]),
            Default = el.TryGetProperty("default", out var d) && d.ValueKind == JsonValueKind.True,
        };
    }

    private static string? ReadString(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (!obj.TryGetProperty(name, out var value)) continue;
            if (value.ValueKind == JsonValueKind.String) return value.GetString();
        }
        return null;
    }

    private static int? ReadInt(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (!obj.TryGetProperty(name, out var value)) continue;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n)) return n;
        }
        return null;
    }

    private static IReadOnlyList<string> ReadStringArray(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
            return [];
        var list = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } s)
                list.Add(s);
        }
        return list;
    }

    /// <summary>静态校验（与平台无关）+ 兼容性（平台/启动器版本）。</summary>
    public PortablePluginValidation Validate(PortableHostPlatform host, Version launcherVersion)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        if (SpecVersion != PortablePluginSpec.SupportedSpecVersion)
            errors.Add($"不支持的规范版本 specVersion={SpecVersion}（本启动器支持 1）");
        if (ApiVersion != PortablePluginSpec.SupportedApiVersion)
            errors.Add($"不支持的接口版本 apiVersion={ApiVersion}（本启动器支持 1）");
        if (!PortablePluginSpec.IdPattern().IsMatch(Id))
            errors.Add("id 非法：仅允许小写字母开头的 [a-z0-9._-]，最长 64");
        if (string.IsNullOrWhiteSpace(Name)) errors.Add("缺少 name");
        else if (Name.Length > 80) errors.Add("name 超过 80 字符");
        if (!PortablePluginSpec.SemverPattern().IsMatch(Version)) errors.Add($"version 必须是 semver：{Version}");
        if (string.IsNullOrWhiteSpace(Author)) errors.Add("缺少 author");
        if (Description.Length > 1000) errors.Add("description 超过 1000 字符");

        foreach (var p in Platforms)
        {
            if (!PortablePluginSpec.Platforms.Contains(p)) errors.Add($"未知平台：{p}");
        }
        foreach (var p in Permissions)
        {
            if (!PortablePluginSpec.Permissions.Contains(p)) errors.Add($"未知权限：{p}");
        }

        if (Entries.Count == 0) errors.Add("至少需要一个 entries 面板");
        var entryIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in Entries)
        {
            if (entry.Type != "panel") warnings.Add($"条目 {entry.Id} 的 type={entry.Type} 未实现，按 panel 渲染");
            if (entry.Id.Length > 0 && !entryIds.Add(entry.Id)) errors.Add($"entries 的 id 重复：{entry.Id}");
            var widgetIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var widget in entry.Widgets)
            {
                if (widget.Id.Length > 0 && !widgetIds.Add(widget.Id))
                    errors.Add($"widgets 的 id 重复：{entry.Id}/{widget.Id}");
                if (!PortablePluginSpec.WidgetTypes.Contains(widget.Type))
                    warnings.Add($"未知控件类型 {widget.Type}（按 text 渲染）");
                if (widget.Type == "link")
                {
                    if (!Uri.TryCreate(widget.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https")
                        errors.Add($"link 只允许 https：{entry.Id}/{widget.Id}");
                    if (!HasPermission("link.open"))
                        warnings.Add($"link 控件缺少 link.open 权限（将禁用）：{entry.Id}/{widget.Id}");
                }
                if (widget.Type == "switch")
                {
                    if (string.IsNullOrWhiteSpace(widget.Key))
                        warnings.Add($"switch 缺少 key（不会持久化）：{entry.Id}/{widget.Id}");
                    if (!HasPermission("state.write"))
                        warnings.Add($"switch 控件缺少 state.write 权限（将禁用）：{entry.Id}/{widget.Id}");
                }
                if (widget.Type == "button")
                {
                    if (widget.Action is null)
                    {
                        warnings.Add($"button 未声明 action（将禁用）：{entry.Id}/{widget.Id}");
                    }
                    else if (!PortablePluginSpec.ActionTypes.Contains(widget.Action.Type))
                    {
                        warnings.Add($"未知动作 {widget.Action.Type}（将禁用）：{entry.Id}/{widget.Id}");
                    }
                    else if (widget.Action.RequiredPermission is { } perm && !HasPermission(perm))
                    {
                        warnings.Add($"动作缺少 {perm} 权限（将禁用）：{entry.Id}/{widget.Id}");
                    }
                }
            }
        }
        if (!HasPermission("ui.panel")) errors.Add("缺少 ui.panel 权限，面板不会显示");

        var platformCompatible = Platforms.Count == 0 ||
                                 Platforms.Contains(PortablePluginSpec.PlatformId(host), StringComparer.Ordinal);
        var launcherCompatible = string.IsNullOrWhiteSpace(MinLauncherVersion) ||
                                 CompareSemver(launcherVersion, MinLauncherVersion) >= 0;
        return new PortablePluginValidation(errors.Count == 0, errors, warnings,
            platformCompatible, launcherCompatible);
    }

    public static int CompareSemver(Version launcher, string required)
    {
        var core = required.Split('-', '+')[0];
        var parts = core.Split('.');
        if (parts.Length < 3 ||
            !int.TryParse(parts[0], out var major) ||
            !int.TryParse(parts[1], out var minor) ||
            !int.TryParse(parts[2], out var patch))
        {
            return 1; // 无法解析的要求版本：不阻塞
        }
        var wanted = new Version(major, minor, patch);
        return launcher.CompareTo(wanted);
    }
}

public sealed record PortablePluginValidation(
    bool Ok,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    bool PlatformCompatible,
    bool LauncherCompatible)
{
    public bool Runnable => Ok && PlatformCompatible && LauncherCompatible;
}
