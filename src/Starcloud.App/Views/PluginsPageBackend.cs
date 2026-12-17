using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Starcloud.Stellaria.Kernel;
using Starcloud.Stellaria.Kernel.Plugins;
using Starcloud.Core.Plugins;
using Starcloud.Core.Plugins.Adapters;
using Starcloud.Core.Plugins.Dotnet;
using Starcloud.Core.Plugins.Portable;

namespace Starcloud.App.Views;

/// <summary>Supplied by the application owner; this page never creates a second kernel or plugin host.</summary>
public sealed record PluginsPageRuntime(IKernel? Kernel, PluginHost? Host);

public static class PluginsPageRuntimeBinding
{
    public static PluginsPageRuntime? Current { get; private set; }
    public static event Action? Changed;
    public static void Bind(IKernel? kernel, PluginHost? host)
    { Current = new(kernel, host); Changed?.Invoke(); }
}

public sealed record PluginsPageKernelRow(string Id, string Name, string Version, string KindText, string Detail, string StateText)
{
    public static PluginsPageKernelRow FromRuntime(PluginRuntime runtime)
    {
        var d = runtime.Descriptor;
        var detail = d.Description ?? "";
        if (d.Provides.Length > 0) detail += $"　提供：{string.Join("、", d.Provides.Select(t => t.Name))}";
        var state = runtime.State switch
        {
            PluginState.Active => $"运行中 · {runtime.ActivationMs:F0}ms",
            PluginState.Activating => "激活中…", PluginState.Failed => $"失败：{runtime.Error}",
            PluginState.Disabled => "已禁用", PluginState.Stopped => "已停用",
            PluginState.Unavailable => $"依赖未满足：{runtime.Error}",
            _ => "待激活"
        };
        return new(d.Id, d.Name, d.Version, d.Kind switch
        {
            PluginKind.Host => "宿主", PluginKind.Engine => "引擎",
            PluginKind.Feature => "功能", PluginKind.Assistant => "助手", _ => "界面"
        }, detail.Trim(), state);
    }
}

public sealed record PluginsPageInstalled(PluginManifest Manifest, string Directory, string Fingerprint, bool Official,
    bool? ConfiguredEnabled, bool? Running, string? ValidationError, bool HostAvailable)
{
    public string Id => Manifest.Id;
    public string Name => Manifest.Name;
    public string Version => Manifest.Version;
    public string Description => Manifest.Description;
    public bool Enabled => Running ?? ConfiguredEnabled ?? false;
    public bool Unverified => !Official;
    public string ApiChip => $"API {Manifest.ApiVersion}";
    public bool ShowApiChip => Manifest.IsApi2;
    public bool CanToggle => HostAvailable && ConfiguredEnabled.HasValue && ValidationError is null && PluginEnvironment.CanRunApi(Manifest.ApiVersion);
    public bool CanUninstall => HostAvailable && ConfiguredEnabled.HasValue;
    public string Detail => $"作者 {Manifest.Author} · {(Manifest.IsApi2 ? "能力" : "权限")}：{DescribePermissions(Manifest)}";
    public string StateText => ValidationError ?? (Running switch
    { true => "运行中", false when ConfiguredEnabled == true => "已配置启用，当前未加载", false => "已停用", _ => ConfiguredEnabled == true ? "配置为启用；运行状态不可用" : "运行状态不可用" });
    public static string DescribePermissions(PluginManifest manifest)
    {
        var permissions = manifest.Permissions.Concat(manifest.OptionalPermissions).ToArray();
        if (permissions.Length == 0) return "无特殊权限";
        return string.Join(" · ", permissions.Select(raw => !manifest.IsApi2 || !PluginPermissions.TryParse(raw, out var capability, out _) ? raw
            : $"{raw}（{PluginPermissions.RiskOf(capability) switch { PluginRiskLevel.High => "高风险", PluginRiskLevel.Medium => "中风险", _ => "低风险" }}）"));
    }
}

/// <summary>
/// 插件页的统一行：官方内置 / .mclplug / .scplug 都落成这一种形状。
/// 行上只显示名称与描述，来源、可信状态、权限、领域等细节在页面里展开查看。
/// </summary>
public sealed record PluginsPageRow
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Version { get; init; }
    public string Description { get; init; } = "";
    public string KindText { get; init; } = "";
    public required string SourceText { get; init; }
    public required string StateText { get; init; }
    public required string TrustText { get; init; }
    public required string PermissionsText { get; init; }
    public required string DomainsText { get; init; }
    public bool Official { get; init; }
    public bool Trusted { get; init; }
    public bool NotTrusted => !Trusted;
    public bool IsBuiltin { get; init; }
    public bool Selected { get; init; }
    public bool CanToggle { get; init; }
    public bool CanUninstall { get; init; }
    public bool Enabled { get; init; }
    public bool? ConfiguredEnabled { get; init; }
    public string? Error { get; init; }
    public bool HasError => !string.IsNullOrWhiteSpace(Error);
    public bool HasSelection => Selected;
    public PluginsPageInstalled? Installed { get; init; }
    public ExternalPluginCandidate? Candidate { get; init; }
    public string AuthorText { get; init; } = "";
    public string ApiVersionText { get; init; } = "";
    public string DirectoryText { get; init; } = "";
    public string DependenciesText { get; init; } = "无";
    public string PlatformsText { get; init; } = "全平台";

    // 行上只呈现“需要用户做决定”的状态：内置插件随内核启动，不占用右侧空间。
    public bool ShowStatus => !IsBuiltin;
    public bool ShowToggle => CanToggle;
    public bool ShowMenu => CanUninstall;
    public string StateShortText => HasError ? "不可用"
        : StateText.StartsWith("运行中") ? "运行中"
        : StateText.StartsWith("激活中") ? "激活中"
        : StateText.StartsWith("失败") ? "激活失败"
        : StateText.StartsWith("依赖未满足") ? "依赖缺失"
        : StateText.StartsWith("已停用") || StateText.StartsWith("已禁用") ? "已停用"
        : ConfiguredEnabled == true ? "未加载" : "未启用";
    public bool StateOk => StateShortText == "运行中";
    public bool StateWarn => StateShortText is "未加载" or "激活中";
    public bool StateError => StateShortText is "不可用" or "激活失败" or "依赖缺失";
    public bool ShowVerifiedChip => !IsBuiltin && Official;
    public bool ShowUntrustedChip => !IsBuiltin && !Official;
    /// <summary>市场卡片按能力类型分组，和页面上的“已安装 / 内置”来源分组分开。</summary>
    public string MarketGroupTitle => KindText switch
    {
        "界面" or "助手" => "应用插件",
        "宿主" or "引擎" => "开发者工具",
        _ => "实用工具",
    };
    public string MarketStateText => IsBuiltin ? "内置" : StateShortText;
    /// <summary>开关表达“用户意图”（配置启用），运行失败时不会自己弹回关闭，避免误以为没保存。</summary>
    public bool ToggleChecked => ConfiguredEnabled ?? Enabled;

    /// <summary>分组标题：行上只留名称与描述，来源/版本/权限等细节收进展开区。</summary>
    public string GroupTitle => IsBuiltin ? "内置插件" : SourceText == "跨端包" ? "跨端插件包" : "第三方插件";
    public string DescriptionText => string.IsNullOrWhiteSpace(Description) ? "未提供描述" : Description;
    public string IconGlyph => IsBuiltin ? "\uEABC" : SourceText == "跨端包" ? "\uEC24" : "\uEA93";
    public string SourceVersionText => $"{SourceText} · {Version}";
    public string SelectionText => Selected ? "当前领域提供者" : "未设为领域提供者";
    public string ActivationText => IsBuiltin
        ? "随内核启动自动激活"
        : SourceText == "跨端包" ? "启用后由内核托管激活" : "启用后由内核登记并经插件宿主加载";
}

public sealed record PluginsPagePanel(string PluginId, string Title, PluginViewNode? Root, string? Error)
{
    public bool HasRoot => Root is not null;
    public bool HasError => !string.IsNullOrWhiteSpace(Error);
}

public sealed record PluginsPageSnapshot(IReadOnlyList<PluginsPageKernelRow> KernelRows, IReadOnlyList<PluginsPageInstalled> Plugins,
    IReadOnlyList<string> Warnings, bool ShowDisclaimer, string PlanText, IReadOnlyList<PluginsPagePanel> Panels,
    IReadOnlyList<PluginsPageRow>? Unified = null)
{
    public IReadOnlyList<PluginsPageRow> Rows => Unified ?? [];
}

/// <summary>Page-local management adapter over the preserved Core host and on-disk plugin format.</summary>
public sealed class PluginsPageBackend
{
    private readonly SemaphoreSlim _operations = new(1, 1);
    private readonly string _pluginsRoot, _unpackedRoot, _portableRoot, _stateFile, _launcherVersion;
    public PluginsPageRuntime? Runtime { get; }
    public bool HostAvailable => Runtime?.Host is not null;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public PluginsPageBackend(string dataRoot, string launcherVersion, PluginsPageRuntime? runtime = null)
    {
        _pluginsRoot = Path.GetFullPath(Path.Combine(dataRoot, "plugins"));
        _unpackedRoot = Path.Combine(_pluginsRoot, "unpacked");
        _portableRoot = Path.Combine(_pluginsRoot, "portable");
        _stateFile = Path.Combine(_pluginsRoot, "plugin-state.json");
        Runtime = runtime; _launcherVersion = runtime?.Host?.LauncherVersion ?? launcherVersion;
    }

    public PluginsPageSnapshot Scan()
    {
        var warnings = new List<string>();
        PluginStateFile? state = null;
        try { state = ReadState(); } catch (Exception ex) { warnings.Add($"插件状态文件无法读取，管理操作已禁用：{ex.Message}"); }

        // 外部插件（.mclplug / .netplug / .scplug）统一扫描；启动时这些描述已经登记进内核。
        var candidates = ExternalPluginCatalog.Scan(_pluginsRoot, _launcherVersion);
        var rows = new List<PluginsPageInstalled>();
        foreach (var candidate in candidates)
        {
            if (candidate.Origin is not (PluginOrigin.Mcplug or PluginOrigin.Dotnet)
                || candidate.CodeManifest is not { } manifest) continue;
            try
            {
                bool? configured = state is null ? null : (state.Plugins.GetValueOrDefault(candidate.Id)?.Enabled ?? false);
                rows.Add(new(manifest, candidate.Directory, PackageFingerprint(candidate.Directory, manifest),
                    candidate.OfficialSignature, configured, Runtime?.Host?.IsLoaded(candidate.Id),
                    candidate.ValidationError, HostAvailable));
            }
            catch (Exception ex) { warnings.Add($"{candidate.Id}：{ex.Message}"); }
        }

        var kernel = Runtime?.Kernel?.Plugins.OrderBy(p => p.Descriptor.Kind).ThenBy(p => p.Descriptor.Name, StringComparer.Ordinal)
            .Select(PluginsPageKernelRow.FromRuntime).ToArray() ?? [];

        // 一张表：内核里已登记的全部插件 + 扫描到但没能登记的插件（无效清单/平台不兼容）。
        var unified = BuildUnifiedRows(candidates, state);

        // 依赖计划（激活顺序 + 阻断原因 + 提示 + 被顶替）：内核解析结果直接展示，便于排查"为什么没跑"。
        var planText = Runtime?.Kernel is { } planKernel ? KernelPlanReport.ToText(planKernel.Plan()) : "";

        // 声明式面板：解析成视图模型交给页面渲染（HTML 面板仍由插件页/宿主处理）。
        var panels = new List<PluginsPagePanel>();
        if (Runtime?.Host is { } host)
        {
            foreach (var panel in host.Panels)
            {
                if (!panel.Declarative) continue;
                if (PluginViewParser.TryParseFile(panel.EntryPath, out var root, out var viewErrors))
                    panels.Add(new PluginsPagePanel(panel.PluginId, panel.Title, root, null));
                else
                    panels.Add(new PluginsPagePanel(panel.PluginId, panel.Title, null, string.Join("；", viewErrors)));
            }
        }

        return new(kernel, rows.OrderBy(p => p.Name, StringComparer.CurrentCulture).ToArray(),
            warnings, state?.PageTipShown != true, planText, panels, unified);
    }

    private IReadOnlyList<PluginsPageRow> BuildUnifiedRows(
        IReadOnlyList<ExternalPluginCandidate> candidates, PluginStateFile? state)
    {
        var unified = new List<PluginsPageRow>();
        var byId = new Dictionary<string, ExternalPluginCandidate>(StringComparer.Ordinal);
        foreach (var candidate in candidates) byId.TryAdd(candidate.Id, candidate);
        var runtimes = Runtime?.Kernel?.Plugins ?? [];
        foreach (var runtime in runtimes)
        {
            byId.TryGetValue(runtime.Descriptor.Id, out var candidate);
            if (candidate is not null) byId.Remove(candidate.Id);
            unified.Add(BuildRow(runtime, candidate, state));
        }
        foreach (var candidate in byId.Values) unified.Add(BuildUnregisteredRow(candidate, state));
        return unified
            .OrderBy(r => r.IsBuiltin ? 0 : 1)
            .ThenBy(r => r.SourceText, StringComparer.Ordinal)
            .ThenBy(r => r.Name, StringComparer.CurrentCulture)
            .ToArray();
    }

    private PluginsPageRow BuildRow(PluginRuntime runtime, ExternalPluginCandidate? candidate, PluginStateFile? state)
    {
        var d = runtime.Descriptor;
        var installed = candidate is { CodeManifest: { } manifest }
            ? new PluginsPageInstalled(manifest, candidate.Directory,
                PackageFingerprint(candidate.Directory, manifest),
                candidate.OfficialSignature,
                state is null ? null : (state.Plugins.GetValueOrDefault(candidate.Id)?.Enabled ?? false),
                Runtime?.Host?.IsLoaded(candidate.Id), candidate.ValidationError, HostAvailable)
            : null;
        var configured = candidate is null ? null : ConfiguredEnabled(candidate, state);
        return new PluginsPageRow
        {
            Id = d.Id,
            Name = d.Name,
            Version = d.Version,
            Description = d.Description ?? "",
            KindText = KindText(d.Kind),
            SourceText = SourceText(d),
            StateText = StateText(runtime),
            TrustText = TrustText(d.Trust, d.Origin),
            PermissionsText = PermissionsText(d),
            DomainsText = DomainsText(d),
            AuthorText = d.Author ?? "",
            ApiVersionText = d.ApiVersion,
            DirectoryText = candidate?.Directory ?? "",
            DependenciesText = DescribeMap(d.Depends),
            PlatformsText = DescribePlatforms(d.Platforms),
            Official = d.Trust == PluginTrust.Verified,
            Trusted = d.Trust == PluginTrust.Verified,
            IsBuiltin = d.Builtin,
            Selected = IsSelected(d),
            CanToggle = candidate is not null && !d.Builtin && HostAvailable && state is not null
                        && candidate.Runnable && ApiRunnable(candidate),
            CanUninstall = candidate is not null && !d.Builtin && HostAvailable,
            Enabled = runtime.State == PluginState.Active,
            ConfiguredEnabled = configured,
            Error = candidate?.ValidationError,
            Installed = installed,
            Candidate = candidate,
        };
    }

    private PluginsPageRow BuildUnregisteredRow(ExternalPluginCandidate candidate, PluginStateFile? state)
    {
        var d = candidate.Descriptor;
        var runnable = candidate.Runnable && ApiRunnable(candidate);
        return new PluginsPageRow
        {
            Id = candidate.Id,
            Name = candidate.Name,
            Version = candidate.Version,
            Description = d.Description ?? "",
            KindText = KindText(d.Kind),
            SourceText = SourceText(d),
            StateText = !runnable
                ? $"不可用：{candidate.ValidationError ?? (candidate.Trust == PluginTrust.Invalid ? "签名无效" : "平台或版本不兼容")}"
                : "未登记进内核",
            TrustText = TrustText(candidate.Trust, candidate.Origin),
            PermissionsText = PermissionsText(d),
            DomainsText = DomainsText(d),
            AuthorText = d.Author ?? "",
            ApiVersionText = d.ApiVersion,
            DirectoryText = candidate.Directory,
            DependenciesText = DescribeMap(d.Depends),
            PlatformsText = DescribePlatforms(d.Platforms),
            Official = candidate.OfficialSignature,
            Trusted = candidate.Trust == PluginTrust.Verified,
            IsBuiltin = false,
            Selected = false,
            CanToggle = false,
            CanUninstall = HostAvailable,
            Enabled = false,
            ConfiguredEnabled = ConfiguredEnabled(candidate, state),
            Error = candidate.ValidationError,
            Installed = candidate.CodeManifest is { } manifest
                ? new PluginsPageInstalled(manifest, candidate.Directory,
                    PackageFingerprint(candidate.Directory, manifest),
                    candidate.OfficialSignature,
                    state is null ? null : state.Plugins.GetValueOrDefault(candidate.Id)?.Enabled ?? false,
                    Runtime?.Host?.IsLoaded(candidate.Id), candidate.ValidationError, HostAvailable)
                : null,
            Candidate = candidate,
        };
    }

    private bool? ConfiguredEnabled(ExternalPluginCandidate candidate, PluginStateFile? state) =>
        candidate.Origin == PluginOrigin.Scplug
            ? PluginStateFiles.ReadEnabled(_pluginsRoot, candidate.Id) ?? true
            : state is null ? null : (state.Plugins.GetValueOrDefault(candidate.Id)?.Enabled ?? false);

    private bool ApiRunnable(ExternalPluginCandidate candidate) =>
        candidate.CodeManifest is null
        || PluginEnvironment.CanRunApi(candidate.CodeManifest.ApiVersion);

    private bool IsSelected(PluginDescriptor descriptor)
    {
        if (Runtime?.Kernel is not { } kernel) return false;
        foreach (var contract in descriptor.Provides)
        {
            if (kernel.SelectedProvider(contract) == descriptor.Id) return true;
            if (kernel.SelectedProvider(contract) is null &&
                kernel.ProviderOf(contract)?.Descriptor.Id == descriptor.Id) return true;
        }
        return false;
    }

    private static string SourceText(PluginDescriptor descriptor) => descriptor.Origin switch
    {
        PluginOrigin.Scplug => "跨端包",
        PluginOrigin.Mcplug => "第三方",
        PluginOrigin.Dotnet => "第三方（.NET）",
        _ => "官方内置",
    };

    private static string KindText(PluginKind kind) => kind switch
    {
        PluginKind.Host => "宿主",
        PluginKind.Engine => "引擎",
        PluginKind.Feature => "功能",
        PluginKind.Assistant => "助手",
        _ => "界面",
    };

    private static string StateText(PluginRuntime runtime) => runtime.State switch
    {
        PluginState.Active => $"运行中 · {runtime.ActivationMs:F0}ms",
        PluginState.Activating => "激活中…",
        PluginState.Failed => $"失败：{runtime.Error}",
        PluginState.Disabled => "已禁用",
        PluginState.Stopped => "已停用",
        PluginState.Unavailable => $"依赖未满足：{runtime.Error}",
        _ => "待激活",
    };

    private static string TrustText(PluginTrust trust, PluginOrigin origin) => trust switch
    {
        PluginTrust.Verified => "官方签名",
        PluginTrust.Invalid => "签名无效",
        _ when origin == PluginOrigin.Dotnet => "未签名（将执行本机代码）",
        _ => "未签名",
    };

    private static string PermissionsText(PluginDescriptor descriptor) => descriptor.Permissions.Length == 0
        ? "无特殊权限"
        : string.Join("、", descriptor.Permissions);

    private static string DomainsText(PluginDescriptor descriptor)
    {
        var names = new List<string>();
        foreach (var id in descriptor.Domains)
        {
            var name = PluginDomains.DisplayName(id);
            if (PluginDomains.IsOfficialSignatureOnly(id) && descriptor.Trust != PluginTrust.Verified)
                name += "（需官方签名）";
            names.Add(name);
        }
        foreach (var type in descriptor.Provides)
        {
            if (descriptor.Domains.Any(id => PluginDomains.ContractFor(id) == type)) continue;
            names.Add(PluginDomains.ForContract(type)?.DisplayName ?? type.Name);
        }
        return names.Count == 0 ? "—" : string.Join("、", names.Distinct(StringComparer.Ordinal));
    }

    private static string DescribeMap(IReadOnlyDictionary<string, string> map) => map.Count == 0
        ? "无"
        : string.Join("、", map.Select(pair => $"{pair.Key} {pair.Value}"));

    private static string DescribePlatforms(string[] platforms) =>
        platforms.Length == 0 || platforms.Contains(PluginPlatforms.Any, StringComparer.Ordinal)
            ? "全平台"
            : string.Join("、", platforms);

    /// <summary>
    /// 整包指纹：用于「确认后内容是否被改动」的 TOCTOU 校验。
    /// 2.0 优先用 integrity.json 声明的整包摘要（扫描阶段已验证其与文件一致）；
    /// 1.x 没有完整性清单，现场按目录计算整包摘要（不含 data/ 运行时数据）。
    /// </summary>
    private static string PackageFingerprint(string directory, PluginManifest manifest)
    {
        try
        {
            if (manifest.IsApi2)
            {
                var integrity = PluginIntegrity.ParseFile(
                    Path.Combine(directory, PluginIntegrity.FileName));
                if (integrity is not null &&
                    string.Equals(integrity.Id, manifest.Id, StringComparison.Ordinal) &&
                    string.Equals(integrity.Version, manifest.Version, StringComparison.Ordinal) &&
                    integrity.Package.Length > 0)
                    return integrity.Package;
            }
            return PluginIntegrity.Compute(directory, manifest.Id, manifest.Version).Package;
        }
        catch
        {
            return "";
        }
    }

    public async Task<bool> SetEnabledAsync(PluginsPageInstalled expected, bool enabled, Func<Task<bool>> confirmThirdParty, CancellationToken ct = default)
    {
        var host = Runtime?.Host ?? throw new InvalidOperationException("应用尚未提供共享插件宿主，无法启停插件。");
        var accepted = false;
        if (enabled)
        {
            var state = ReadState();
            var previous = state.Plugins.GetValueOrDefault(expected.Id);
            accepted = previous?.DisclaimerAccepted == true && previous.Version == expected.Version;
            if (!expected.Official && !accepted)
            { if (!await confirmThirdParty()) return false; accepted = true; }
        }
        await _operations.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var plugin = RequireUnchanged(expected);
                var state = ReadState();
                if (enabled)
                {
                    if (plugin.ValidationError is not null) throw new InvalidDataException(plugin.ValidationError);
                    if (!plugin.Official && !accepted) throw new InvalidOperationException("第三方插件尚未确认。");
                    var all = Scan().Plugins;
                    var resolution = PluginDependencyResolver.Resolve(all.Select(p => p.Manifest), id => id == plugin.Id || host.IsLoaded(id));
                    var blocker = PluginDependencyResolver.BlockReason(resolution, plugin.Id);
                    if (blocker is not null) throw new InvalidOperationException(blocker);
                    // Also reject a conflict declared only by an already-running plugin.
                    var conflict = all.Where(p => host.IsLoaded(p.Id)).Select(p => PluginDependencyResolver.BlockReason(resolution, p.Id)).FirstOrDefault(x => x is not null);
                    if (conflict is not null) throw new InvalidOperationException(conflict);
                    var error = host.Start(plugin.Manifest, plugin.Directory);
                    if (error is not null) throw new InvalidOperationException(error.Message);
                    if (!host.IsLoaded(plugin.Id)) throw new InvalidOperationException("插件宿主没有加载该插件。");
                }
                else { host.Stop(plugin.Id); if (host.IsLoaded(plugin.Id)) throw new InvalidOperationException("插件仍在运行。"); }
                var entry = state.Plugins.GetValueOrDefault(plugin.Id) ?? new PluginEntryState();
                entry.Enabled = enabled; entry.Version = plugin.Version;
                if (enabled && accepted) entry.DisclaimerAccepted = true;
                state.Plugins[plugin.Id] = entry;
                try { SaveState(state); } catch { if (enabled) host.Stop(plugin.Id); throw; }
                return true;
            }, ct);
        }
        finally { _operations.Release(); }
    }

    public async Task<bool> UninstallAsync(PluginsPageInstalled expected, Func<Task<bool>> confirm, CancellationToken ct = default)
    {
        var host = Runtime?.Host ?? throw new InvalidOperationException("应用尚未提供共享插件宿主，无法确认插件已停止。");
        if (!await confirm()) return false;
        await _operations.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var plugin = RequireUnchanged(expected);
                var state = ReadState();
                host.Stop(plugin.Id);
                if (host.IsLoaded(plugin.Id)) throw new InvalidOperationException("插件仍在运行，未删除文件。");
                EnsureTreeHasNoLinks(plugin.Directory);
                var quarantine = Path.Combine(_pluginsRoot, ".removing-" + Guid.NewGuid().ToString("N"));
                System.IO.Directory.Move(plugin.Directory, quarantine);
                state.Plugins.Remove(plugin.Id);
                try { SaveState(state); }
                catch { System.IO.Directory.Move(quarantine, plugin.Directory); throw; }
                try { System.IO.Directory.Delete(quarantine, true); }
                catch (Exception ex) { throw new IOException($"插件已停止并移出安装列表，但文件清理失败：{quarantine}", ex); }
                return true;
            }, ct);
        }
        finally { _operations.Release(); }
    }

    /// <summary>
    /// 统一启停：官方内置不可启停；外部插件（.mclplug / .scplug）都经内核激活 / 停用，
    /// 状态只写 plugin-state.json，不再维护第二套持久化。
    /// </summary>
    public async Task<bool> SetEnabledAsync(PluginsPageRow expected, bool enabled,
        Func<Task<bool>> confirmThirdParty, CancellationToken ct = default)
    {
        if (expected.Installed is not null && Runtime?.Kernel is null)
            return await SetEnabledAsync(expected.Installed, enabled, confirmThirdParty, ct);
        var kernel = Runtime?.Kernel ?? throw new InvalidOperationException("内核尚未就绪，无法启停插件。");
        var host = Runtime?.Host ?? throw new InvalidOperationException("应用尚未提供共享插件宿主，无法启停插件。");
        var candidate = expected.Candidate ?? throw new InvalidOperationException("该插件不是可管理的外部插件。");

        var accepted = false;
        if (enabled)
        {
            var state = ReadState();
            var previous = state.Plugins.GetValueOrDefault(candidate.Id);
            accepted = previous?.DisclaimerAccepted == true && previous.Version == candidate.Version;
            if (!candidate.OfficialSignature && !accepted)
            { if (!await confirmThirdParty()) return false; accepted = true; }
        }
        await _operations.WaitAsync(ct);
        try
        {
            return await Task.Run(async () =>
            {
                ct.ThrowIfCancellationRequested();
                var state = ReadState();
                if (enabled)
                {
                    if (candidate.ValidationError is not null) throw new InvalidDataException(candidate.ValidationError);
                    if (!candidate.Runnable) throw new InvalidOperationException("插件不可运行（签名或清单无效）。");
                    if (!candidate.OfficialSignature && !accepted) throw new InvalidOperationException("第三方插件尚未确认。");

                    if (!ExternalPluginCatalog.TryRegister(kernel, host, candidate))
                        throw new InvalidOperationException("插件无法登记进内核（平台或 API 版本不兼容）。");
                    if (!await kernel.ActivateAsync(candidate.Id, ct))
                    {
                        var runtime = kernel.Plugins.FirstOrDefault(p => p.Descriptor.Id == candidate.Id);
                        throw new InvalidOperationException(runtime?.Error ?? "插件激活失败。");
                    }
                    if (candidate.Origin == PluginOrigin.Mcplug && !host.IsLoaded(candidate.Id))
                        throw new InvalidOperationException("插件宿主没有加载该插件。");
                }
                else
                {
                    await kernel.DeactivateAsync(candidate.Id, ct);
                }

                var entry = state.Plugins.GetValueOrDefault(candidate.Id) ?? new PluginEntryState();
                entry.Enabled = enabled; entry.Version = candidate.Version;
                if (enabled && accepted) entry.DisclaimerAccepted = true;
                state.Plugins[candidate.Id] = entry;
                try { SaveState(state); }
                catch { if (enabled) await kernel.DeactivateAsync(candidate.Id, CancellationToken.None); throw; }
                return true;
            }, ct);
        }
        finally { _operations.Release(); }
    }

    /// <summary>统一卸载：先停用（经内核），再删除文件与状态。</summary>
    public async Task<bool> UninstallAsync(PluginsPageRow expected, Func<Task<bool>> confirm,
        CancellationToken ct = default)
    {
        if (expected.Installed is not null && Runtime?.Kernel is null)
            return await UninstallAsync(expected.Installed, confirm, ct);
        var candidate = expected.Candidate ?? throw new InvalidOperationException("该插件不是可管理的外部插件。");
        if (!await confirm()) return false;
        await _operations.WaitAsync(ct);
        try
        {
            return await Task.Run(async () =>
            {
                ct.ThrowIfCancellationRequested();
                var kernel = Runtime?.Kernel;
                var host = Runtime?.Host;
                if (kernel is not null)
                {
                    await kernel.DeactivateAsync(candidate.Id, ct);
                    if (host?.IsLoaded(candidate.Id) == true) throw new InvalidOperationException("插件仍在运行，未删除文件。");
                    kernel.Unregister(candidate.Id);
                }
                EnsureTreeHasNoLinks(candidate.Directory);
                var quarantine = Path.Combine(_pluginsRoot, ".removing-" + Guid.NewGuid().ToString("N"));
                System.IO.Directory.Move(candidate.Directory, quarantine);
                var state = ReadState();
                state.Plugins.Remove(candidate.Id);
                try { SaveState(state); }
                catch { System.IO.Directory.Move(quarantine, candidate.Directory); throw; }
                try { System.IO.Directory.Delete(quarantine, true); }
                catch (Exception ex) { throw new IOException($"插件已停用并移出安装列表，但文件清理失败：{quarantine}", ex); }
                return true;
            }, ct);
        }
        finally { _operations.Release(); }
    }

    public async Task<string> InstallAsync(string packagePath, CancellationToken ct = default)
    {
        if (IsPortablePackage(packagePath)) return await InstallPortableAsync(packagePath, ct);
        await _operations.WaitAsync(ct);
        string? staging = null;
        try
        {
            return await Task.Run(() =>
            {
                var state = ReadState();
                EnsureNoLink(_pluginsRoot); EnsureNoLink(_unpackedRoot);
                System.IO.Directory.CreateDirectory(_pluginsRoot);
                staging = Path.Combine(_pluginsRoot, ".install-" + Guid.NewGuid().ToString("N"));
                System.IO.Directory.CreateDirectory(staging);
                using (var zip = ZipFile.OpenRead(packagePath))
                    foreach (var item in zip.Entries)
                    {
                        ct.ThrowIfCancellationRequested();
                        var relative = item.FullName.Replace('\\', '/');
                        if (relative.Split('/').Contains("..") || Path.IsPathRooted(relative) || (item.ExternalAttributes >> 16 & 0xf000) == 0xa000)
                            throw new InvalidDataException($"插件包含非法路径：{item.FullName}");
                        var destination = Path.GetFullPath(Path.Combine(staging, relative));
                        if (!destination.StartsWith(staging + Path.DirectorySeparatorChar, PathComparison)) throw new InvalidDataException("插件包路径越界。");
                        if (item.Name.Length == 0) { System.IO.Directory.CreateDirectory(destination); continue; }
                        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(destination)!); item.ExtractToFile(destination);
                    }
                var manifestPath = Path.Combine(staging, "manifest.json");
                var manifest = PluginManifest.ParseFile(manifestPath) ?? throw new InvalidDataException("插件包缺少有效的根目录 manifest.json。");
                var errors = manifest.Validate(_launcherVersion);
                if (errors.Count > 0) throw new InvalidDataException(string.Join("；", errors));
                // .netplug：入口程序集必须真实存在于包内，安装时就拒绝残包。
                if (DotnetPluginPackage.IsDotnet(manifest) &&
                    !DotnetPluginPackage.TryOpen(staging, manifest, out _, out var entryError))
                    throw new InvalidDataException(entryError ?? "dotnet 插件包缺少入口程序集。");
                if (manifest.IsApi2)
                {
                    var integrity = PluginIntegrity.ParseFile(Path.Combine(staging, PluginIntegrity.FileName)) ?? throw new InvalidDataException("2.0 插件缺少 integrity.json。");
                    if (integrity.Id != manifest.Id || integrity.Version != manifest.Version) throw new InvalidDataException("插件完整性清单的 id/version 不一致。");
                    var mismatches = integrity.VerifyFiles(staging);
                    if (mismatches.Count > 0) throw new InvalidDataException(string.Join("；", mismatches));
                    if (integrity.Verify(out var reason) == PluginTrustState.Invalid) throw new InvalidDataException(reason);
                }
                var target = PluginDirectory(manifest.Id);
                if (System.IO.Directory.Exists(target) || File.Exists(target)) throw new IOException("该插件已经安装，请先卸载旧版本。");
                ct.ThrowIfCancellationRequested();
                System.IO.Directory.CreateDirectory(_unpackedRoot);
                var packs = Path.Combine(_pluginsRoot, "packs"); EnsureNoLink(packs); System.IO.Directory.CreateDirectory(packs);
                var packExtension = DotnetPluginPackage.IsDotnet(manifest)
                    ? DotnetPluginPackage.Extension
                    : ".mclplug";
                File.Copy(packagePath, Path.Combine(packs, manifest.Id + "-" + Guid.NewGuid().ToString("N") + packExtension));
                System.IO.Directory.Move(staging, target);
                state.Plugins[manifest.Id] = new PluginEntryState { Version = manifest.Version };
                try { SaveState(state); } catch { System.IO.Directory.Move(target, staging); throw; }
                staging = null;
                RegisterExternal(manifest.Id);
                return manifest.Name;
            }, ct);
        }
        finally
        {
            try { if (staging is not null && System.IO.Directory.Exists(staging)) System.IO.Directory.Delete(staging, true); }
            finally { _operations.Release(); }
        }
    }

    public async Task MarkDisclaimerShownAsync()
    {
        await _operations.WaitAsync();
        try { await Task.Run(() => { var state = ReadState(); state.PageTipShown = true; SaveState(state); }); }
        finally { _operations.Release(); }
    }

    private async Task<string> InstallPortableAsync(string packagePath, CancellationToken ct)
    {
        await _operations.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var dataRoot = Path.GetDirectoryName(_pluginsRoot)!;
                var version = Version.TryParse(_launcherVersion, out var parsed) ? parsed : new Version(0, 4, 0);
                var store = new PortablePluginStore(PortableHostPlatform.Windows, version,
                    _portableRoot, Path.Combine(dataRoot, "plugin-data"));
                var installed = store.InstallFromFile(packagePath);

                // 统一状态：安装后默认停用，等待用户确认（与 .mclplug 一致）。
                var state = ReadState();
                state.Plugins[installed.Manifest.Id] = new PluginEntryState
                {
                    Enabled = false,
                    Version = installed.Manifest.Version,
                };
                SaveState(state);
                RegisterExternal(installed.Manifest.Id);
                return installed.Manifest.Name;
            }, ct);
        }
        finally { _operations.Release(); }
    }

    private void RegisterExternal(string pluginId)
    {
        if (Runtime?.Kernel is not { } kernel || Runtime.Host is not { } host) return;
        var candidate = ExternalPluginCatalog.Scan(_pluginsRoot, _launcherVersion)
            .FirstOrDefault(c => string.Equals(c.Id, pluginId, StringComparison.Ordinal));
        if (candidate is not null) ExternalPluginCatalog.TryRegister(kernel, host, candidate);
    }

    private static bool IsPortablePackage(string packagePath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(packagePath);
            var entry = zip.Entries.FirstOrDefault(e =>
            {
                var name = e.FullName.Replace('\\', '/').TrimStart('/');
                return name == "manifest.json" || name.EndsWith("/manifest.json", StringComparison.Ordinal);
            });
            if (entry is null) return false;
            using var stream = entry.Open();
            using var doc = JsonDocument.Parse(stream);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   (doc.RootElement.TryGetProperty("specVersion", out _) || doc.RootElement.TryGetProperty("entries", out _));
        }
        catch
        {
            return false;
        }
    }

    private PluginsPageInstalled RequireUnchanged(PluginsPageInstalled expected)
    {
        var path = PluginDirectory(expected.Id);
        EnsureTreeHasNoLinks(path);
        var current = Scan().Plugins.SingleOrDefault(p => p.Id == expected.Id) ?? throw new IOException("插件已被删除或无法读取，请刷新列表。");
        if (current.Fingerprint != expected.Fingerprint || !string.Equals(current.Directory, path, PathComparison))
            throw new IOException("插件内容已更改，请刷新并重新确认。");
        return current;
    }
    private string PluginDirectory(string id)
    {
        if (!PluginManifest.IsValidPluginId(id)) throw new InvalidDataException("无效的插件 id。");
        EnsureNoLink(_pluginsRoot); EnsureNoLink(_unpackedRoot);
        return Path.GetFullPath(Path.Combine(_unpackedRoot, id));
    }
    private PluginStateFile ReadState()
    {
        EnsureNoLink(_pluginsRoot); EnsureNoLink(_stateFile);
        if (!File.Exists(_stateFile)) return new();
        var state = JsonSerializer.Deserialize<PluginStateFile>(File.ReadAllText(_stateFile), JsonOptions) ?? throw new InvalidDataException("plugin-state.json 为空");
        if (state.Plugins is null) throw new InvalidDataException("plugin-state.json 的 plugins 字段为空");
        return state;
    }
    private void SaveState(PluginStateFile state)
    {
        EnsureNoLink(_pluginsRoot); EnsureNoLink(_stateFile);
        System.IO.Directory.CreateDirectory(_pluginsRoot);
        var temporary = _stateFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, JsonSerializer.Serialize(state, JsonOptions)); File.Move(temporary, _stateFile, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private static bool IsOfficial(PluginManifest manifest, string directory, string path)
    {
        if (!manifest.IsApi2) return manifest.VerifyOfficialSignature(path);
        var integrity = PluginIntegrity.ParseFile(Path.Combine(directory, PluginIntegrity.FileName));
        return integrity is not null && integrity.Id == manifest.Id && integrity.Version == manifest.Version
            && integrity.VerifyFiles(directory).Count == 0 && integrity.Verify(out _) == PluginTrustState.Verified;
    }
    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static void EnsureNoLink(string path)
    { if ((File.Exists(path) || System.IO.Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException($"不支持符号链接路径：{path}"); }
    private static void EnsureTreeHasNoLinks(string directory)
    {
        EnsureNoLink(directory);
        foreach (var path in System.IO.Directory.EnumerateFileSystemEntries(directory))
        { EnsureNoLink(path); if (System.IO.Directory.Exists(path)) EnsureTreeHasNoLinks(path); }
    }
    private sealed class PluginStateFile
    {
        [JsonPropertyName("plugins")] public Dictionary<string, PluginEntryState> Plugins { get; set; } = new(StringComparer.Ordinal);
        [JsonPropertyName("pageTipShown")] public bool PageTipShown { get; set; }
        [JsonExtensionData] public Dictionary<string, JsonElement>? Other { get; set; }
    }
    private sealed class PluginEntryState
    {
        [JsonPropertyName("enabled")] public bool Enabled { get; set; }
        [JsonPropertyName("disclaimerAccepted")] public bool DisclaimerAccepted { get; set; }
        [JsonPropertyName("version")] public string Version { get; set; } = "";
        [JsonExtensionData] public Dictionary<string, JsonElement>? Other { get; set; }
    }
}
