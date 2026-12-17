// 内核 · 插件宿主：登记 → 依赖解析 → 按种类激活 → 可逆停用。
//
// 三条纪律（代码评审按这个卡）：
//   ① 内核里不许出现具体功能的名字（下载/Nova/版本…）——出现就是设计错误；
//   ② 激活顺序：引擎 → 功能 → 助手 → UI，依赖先于被依赖者，懒插件等第一次用到；
//   ③ 停用必须可逆：契约注销 + 贡献撤下 + 订阅断开，重启用不能重复注册（单测覆盖）。

using System.Diagnostics;
using System.Text.Json;

namespace Starcloud.Stellaria.Kernel;

public sealed class KernelOptions
{
    /// <summary>启动器数据根目录（%APPDATA%/starcloud-launcher）</summary>
    public required string DataRoot { get; init; }

    /// <summary>
    /// 宿主平台标识（windows-x64 / linux-arm64 / macos-arm64 / android-arm64 / harmonyos-arm64）。
    /// 插件用 <see cref="PluginDescriptor.Platforms"/> 声明适用范围，内核在登记时过滤；
    /// "*" 表示不做平台过滤（测试/未知宿主）。
    /// </summary>
    public string Platform { get; init; } = PluginPlatforms.Any;

    /// <summary>
    /// 日志出口（category, message）。内核本身不依赖任何宿主日志设施；
    /// 桌面传 LauncherLog.Write，安卓传自己的日志，测试留空即可。
    /// </summary>
    public Action<string, string>? Log { get; init; }

    /// <summary>
    /// 能力契约的提供者选择：契约名（别名或类型全名）→ 插件 id。
    /// 不选时，唯一提供者自动生效；多个提供者且没选择 → 硬依赖判定为多义并拒绝。
    /// </summary>
    public IReadOnlyDictionary<string, string> ProviderSelection { get; init; }
        = new Dictionary<string, string>();

    /// <summary>能力契约别名：PluginDescriptor.Requires/Optional 里写的短名 → 契约类型。</summary>
    public IReadOnlyDictionary<string, Type> ContractAliases { get; init; }
        = new Dictionary<string, Type>();

    /// <summary>
    /// 信任裁决表：哪些能力需要官方签名才能用。默认表按 <c>host.*</c> / <c>launcher.*</c> 前缀判定。
    /// </summary>
    public PluginTrustPolicy TrustPolicy { get; init; } = PluginTrustPolicy.Default;

    /// <summary>
    /// 宿主是否允许官方签名插件获得「宿主信任」级能力。
    /// 默认关闭：桌面 / Bridge / 安卓各自显式开启，避免"装个包就拿到宿主权限"。
    /// </summary>
    public bool AllowTrustedHostPlugins { get; init; }

    /// <summary>
    /// 需要宿主信任才能注册 / 取用的契约类型（文件系统、进程、外壳……）。
    /// 由宿主声明，内核不认得具体功能类型——内核只负责"这一类要不要签名"。
    /// </summary>
    public IReadOnlySet<Type> TrustedContracts { get; init; } =
        new HashSet<Type>();

    /// <summary>
    /// 仅限官方签名插件提供的领域契约。未通过验签的插件登记时会被内核
    /// 从 <see cref="PluginDescriptor.Provides"/> 中剔除，因此不可能成为这些领域的提供者。
    /// </summary>
    public IReadOnlySet<Type> OfficialOnlyContracts { get; init; } =
        new HashSet<Type>();
}

/// <summary>
/// 内核日志出口。默认丢弃；宿主通过 <see cref="KernelOptions.Log"/> 注入。
/// 用静态是为了让 <see cref="PluginContext"/> 的 logger 不必层层传参；
/// 它只影响日志，不影响行为，多内核实例并行时最后一个构造的生效。
/// </summary>
public static class KernelLog
{
    private static Action<string, string> _sink = static (_, _) => { };

    public static void SetSink(Action<string, string>? sink) =>
        _sink = sink ?? (static (_, _) => { });

    public static void Write(string category, string message) => _sink(category, message);
}

public interface IKernel
{
    IEventBus Events { get; }
    IServiceRegistry Services { get; }
    IContributionRegistry Contributions { get; }
    IReadOnlyList<PluginRuntime> Plugins { get; }

    /// <summary>当前宿主平台标识（见 <see cref="KernelOptions.Platform"/>）。</summary>
    string Platform { get; }

    /// <summary>登记一个内置插件（外部插件由沙箱宿主另行登记）</summary>
    void Register(PluginDescriptor descriptor, Func<IPluginContext, IPlugin> factory);

    /// <summary>注销一个插件（卸载外部插件时用；必须先停用）。</summary>
    void Unregister(string pluginId);

    /// <summary>按契约取实现；提供者还没激活就先激活它（懒加载的关键）</summary>
    T Get<T>() where T : class;

    /// <summary>异步取契约：UI 线程使用它，避免同步等待插件激活。</summary>
    Task<T> GetAsync<T>(CancellationToken ct = default) where T : class;

    /// <summary>按契约尝试取；提供者未激活时返回 null，不触发懒激活。</summary>
    bool TryGet<T>(out T? service) where T : class;

    /// <summary>异步尝试取契约；需要时可触发懒激活。</summary>
    Task<T?> TryGetAsync<T>(bool activateIfNeeded = true, CancellationToken ct = default) where T : class;

    IReadOnlyList<T> GetAll<T>() where T : class;
    Task<IReadOnlyList<T>> GetAllAsync<T>(bool activateIfNeeded = true, CancellationToken ct = default) where T : class;

    /// <summary>按契约类型找"谁的 Provides 里有它"（诊断/插件页用）</summary>
    PluginRuntime? ProviderOf(Type contract);

    /// <summary>算出下一次启动的激活计划（含阻断原因/提示/被顶替者）。</summary>
    KernelPlan Plan();

    /// <summary>选择能力契约的提供者；null = 恢复"唯一提供者"自动模式。</summary>
    void SetProvider(string contract, string? pluginId);

    /// <summary>某个能力契约当前可选的提供者（诊断/设置页用）。</summary>
    IReadOnlyList<string> Providers(string contract);

    /// <summary>用户显式选择的提供者 id；null = 自动（唯一提供者 / 最后注册者）。</summary>
    string? SelectedProvider(Type contract);

    Task StartAsync(CancellationToken ct = default);
    Task StopAsync(CancellationToken ct = default);
    Task<bool> ActivateAsync(string pluginId, CancellationToken ct = default);
    Task DeactivateAsync(string pluginId, CancellationToken ct = default);

    /// <summary>插件状态变化（插件页/诊断订阅它刷新）</summary>
    event Action<PluginRuntime>? PluginChanged;
}

public sealed class KernelHost : IKernel
{
    private readonly object _gate = new();
    private readonly List<PluginRuntime> _plugins = [];
    private readonly Dictionary<string, Func<IPluginContext, IPlugin>> _factories = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IPlugin> _instances = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PluginContext> _contexts = new(StringComparer.Ordinal);
    private readonly ServiceRegistry _services;
    private readonly ContributionRegistry _contributions = new();
    private readonly KernelOptions _options;
    private readonly Dictionary<string, string> _providers;
    private readonly IReadOnlyDictionary<string, Type> _aliases;
    // AsyncLocal 而不是单个字符串：插件 A 在 Initialize 里懒激活 B 时，
    // B 的 provider 归属必须只在 B 的异步流里生效，返回 A 后恢复成 A。
    private readonly AsyncLocal<string?> _activating = new();

    public KernelHost(KernelOptions options)
    {
        _options = options;
        _providers = new Dictionary<string, string>(options.ProviderSelection, StringComparer.Ordinal);
        _aliases = options.ContractAliases;
        KernelLog.SetSink(options.Log);
        _services = new ServiceRegistry(() => _activating.Value ?? "");
        Events = new EventBus(message => KernelLog.Write("kernel", message));
    }

    public IEventBus Events { get; }
    public string Platform => _options.Platform;
    public IServiceRegistry Services => _services;
    public IContributionRegistry Contributions => _contributions;

    /// <summary>需要宿主信任（官方签名）才能注册 / 取用的契约类型</summary>
    internal IReadOnlySet<Type> TrustedContracts => _options.TrustedContracts;

    public IReadOnlyList<PluginRuntime> Plugins
    {
        get
        {
            lock (_gate) return [.. _plugins];
        }
    }

    public event Action<PluginRuntime>? PluginChanged;

    public void Register(PluginDescriptor descriptor, Func<IPluginContext, IPlugin> factory)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(factory);
        lock (_gate)
        {
            if (_plugins.Any(p => p.Descriptor.Id == descriptor.Id))
                throw new KernelException($"插件 id 重复：{descriptor.Id}");
            if (!PluginPlatforms.Matches(descriptor.Platforms, Platform))
                throw new KernelException(
                    $"插件 {descriptor.Id} 不支持当前平台 {Platform}" +
                    $"（声明：{PluginPlatforms.Describe(descriptor.Platforms)}）");
            if (!ApiCompatible(descriptor.ApiVersion))
                throw new KernelException(
                    $"插件 {descriptor.Id} 的 apiVersion {descriptor.ApiVersion} " +
                    $"与内核 {KernelVersion.ApiVersion} 不兼容");

            // 门控：官方限定领域不对未验签插件开放。这里直接剔除对应契约，
            // 而不是只靠 UI 文案——ProviderOf / Plan / Get 都看不到它。
            var effective = descriptor;
            if (descriptor.Trust != PluginTrust.Verified && _options.OfficialOnlyContracts.Count > 0)
            {
                var blocked = descriptor.Provides.Where(_options.OfficialOnlyContracts.Contains).ToArray();
                if (blocked.Length > 0)
                {
                    effective = descriptor with
                    {
                        Provides = [.. descriptor.Provides.Except(blocked)],
                    };
                    KernelLog.Write("kernel",
                        $"插件 {descriptor.Id} 未通过官方签名，已剔除官方限定领域契约：" +
                        string.Join(" / ", blocked.Select(t => t.Name)));
                }
            }

            _plugins.Add(new PluginRuntime(effective));
            _factories[descriptor.Id] = factory;
        }
    }

    public void Unregister(string pluginId)
    {
        PluginRuntime? runtime;
        lock (_gate)
        {
            runtime = _plugins.FirstOrDefault(p => p.Descriptor.Id == pluginId);
            if (runtime is null) return;
            if (runtime.State is PluginState.Active or PluginState.Activating)
                throw new KernelException($"插件 {pluginId} 正在运行，必须先停用再注销。");
            _plugins.Remove(runtime);
            _factories.Remove(pluginId);
            _instances.Remove(pluginId);
            _contexts.Remove(pluginId);
        }
        _contributions.RemoveByPlugin(pluginId);
        _services.RemoveByProvider(pluginId);
        KernelLog.Write("kernel", $"插件已注销：{runtime.Descriptor.Name}（{pluginId}）");
        PluginChanged?.Invoke(runtime);
    }

    /// <summary>停用并标记禁用（不可用）；重新启用走 <see cref="Enable"/> + 激活。</summary>
    public async Task DisableAsync(string pluginId, CancellationToken ct = default)
    {
        await DeactivateAsync(pluginId, ct).ConfigureAwait(false);
        if (Find(pluginId) is not { } runtime) return;
        runtime.State = PluginState.Disabled;
        runtime.Error = null;
        KernelLog.Write("kernel", $"插件已禁用：{runtime.Descriptor.Name}（{runtime.Descriptor.Id}）");
        PluginChanged?.Invoke(runtime);
    }

    /// <summary>把已禁用/失败的插件改回"待激活"（不走激活）。</summary>
    public void Enable(string pluginId)
    {
        if (Find(pluginId) is not { } runtime) return;
        if (runtime.State is not (PluginState.Disabled or PluginState.Failed or PluginState.Stopped or PluginState.Unavailable)) return;
        runtime.State = PluginState.Registered;
        runtime.Error = null;
        PluginChanged?.Invoke(runtime);
    }

    [Obsolete("用 DisableAsync；同步版本仅为兼容旧调用")]
    public void Disable(string pluginId) => DisableAsync(pluginId).GetAwaiter().GetResult();

    // ── 激活 / 停用 ──

    /// <summary>算出"下一次启动会激活谁、谁被阻断、为什么"（确定性计划）。</summary>
    public KernelPlan Plan()
    {
        lock (_gate) return DependencyResolver.Resolve([.. _plugins], _providers, _aliases);
    }

    /// <summary>选择能力契约的提供者；pluginId = null 表示恢复"唯一提供者"自动模式。</summary>
    public void SetProvider(string contract, string? pluginId)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(pluginId)) _providers.Remove(contract);
            else _providers[contract] = pluginId;
        }
    }

    /// <summary>某个能力契约当前可选的提供者（诊断/设置页用）。</summary>
    public IReadOnlyList<string> Providers(string contract)
    {
        lock (_gate)
        {
            var type = ResolveContractType(contract);
            if (type is null) return [];
            return [.. _plugins.Where(p => p.Descriptor.Provides.Contains(type)).Select(p => p.Descriptor.Id)];
        }
    }

    public string? SelectedProvider(Type contract) => SelectedProviderId(contract);

    public async Task StartAsync(CancellationToken ct = default)
    {
        var plan = Plan();
        foreach (var issue in plan.Blocked)
            KernelLog.Write("kernel", $"插件不可用：{issue.PluginId}：{issue.Reason}");
        foreach (var issue in plan.Warnings)
            KernelLog.Write("kernel", $"插件提示：{issue.PluginId}：{issue.Reason}");

        foreach (var runtime in plan.Order)
        {
            if (runtime.Descriptor.Activation != PluginActivation.Eager) continue;
            ct.ThrowIfCancellationRequested();
            await ActivateAsync(runtime.Descriptor.Id, ct);
        }

        foreach (var issue in plan.Blocked)
        {
            if (Find(issue.PluginId) is not { State: PluginState.Registered } runtime) continue;
            runtime.State = PluginState.Unavailable;
            runtime.Error = issue.Reason;
            PluginChanged?.Invoke(runtime);
        }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        // 依赖拓扑倒序：依赖者先停，被依赖者后停。注册顺序不能保证这一点。
        var active = Plugins.Where(p => p.State == PluginState.Active).ToList();
        var depth = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var runtime in active)
            _ = DependencyDepth(runtime, depth, []);
        foreach (var runtime in active
                     .OrderByDescending(p => depth.GetValueOrDefault(p.Descriptor.Id))
                     .ThenByDescending(p => _plugins.IndexOf(p)))
            await DeactivateAsync(runtime.Descriptor.Id, ct);
    }

    public async Task<bool> ActivateAsync(string pluginId, CancellationToken ct = default)
    {
        var runtime = Find(pluginId);
        if (runtime is null) throw new KernelException($"没有登记插件 {pluginId}");
        if (runtime.State is PluginState.Active) return true;
        if (runtime.State is PluginState.Disabled or PluginState.Failed or PluginState.Unavailable) return false;
        if (runtime.Descriptor.Trust == PluginTrust.Invalid)
        {
            Fail(runtime, "签名与内容不一致，内核拒绝加载该插件");
            return false;
        }
        // 循环依赖保护：状态必须在**递归激活依赖之前**置为 Activating，
        // 否则 A→B→A 的依赖会让 ActivateAsync 无限递归到栈溢出（单测抓到过）
        if (runtime.State is PluginState.Activating) return false;

        runtime.State = PluginState.Activating;
        PluginChanged?.Invoke(runtime);

        // 依赖先激活（拓扑递归）
        foreach (var dependency in runtime.Descriptor.Depends.Keys)
        {
            if (Find(dependency) is not { } dep)
            {
                Fail(runtime, $"缺少依赖插件 {dependency}");
                return false;
            }
            if (dep.State is PluginState.Failed or PluginState.Disabled or PluginState.Unavailable)
            {
                Fail(runtime, $"依赖插件 {dependency} 不可用");
                return false;
            }
            if (!VersionSatisfies(dep.Descriptor.Version, runtime.Descriptor.Depends[dependency]))
            {
                Fail(runtime, $"依赖插件 {dependency} 版本不满足 {runtime.Descriptor.Depends[dependency]}（当前 {dep.Descriptor.Version}）");
                return false;
            }
            if (dep.State is not PluginState.Active && !await ActivateAsync(dependency, ct))
            {
                Fail(runtime, $"依赖插件 {dependency} 激活失败");
                return false;
            }
        }

        // 能力契约：硬依赖必须找到（且只有一个/已被选择）提供者并先激活。
        foreach (var (contract, range) in runtime.Descriptor.Requires)
        {
            var (provider, error) = DependencyResolver.FindProvider(
                contract, range, SelectableProviders(), _providers, _aliases);
            if (provider is null)
            {
                Fail(runtime, error ?? $"缺少能力 {contract} {range}");
                return false;
            }
            if (provider.State is not PluginState.Active && !await ActivateAsync(provider.Descriptor.Id, ct))
            {
                Fail(runtime, $"能力提供者 {provider.Descriptor.Id} 激活失败");
                return false;
            }
        }

        // 可选能力：有就顺手激活，找不到就降级。
        foreach (var (contract, range) in runtime.Descriptor.Optional)
        {
            var (provider, _) = DependencyResolver.FindProvider(
                contract, range, SelectableProviders(), _providers, _aliases);
            if (provider is { State: PluginState.Registered })
                await ActivateAsync(provider.Descriptor.Id, ct).ConfigureAwait(false);
        }

        var stopwatch = Stopwatch.StartNew();
        var context = new PluginContext(this, runtime.Descriptor, _options);
        var previousProvider = _activating.Value;
        lock (_gate) _contexts[pluginId] = context;
        _activating.Value = pluginId;
        try
        {
            var plugin = _factories[pluginId](context);
            _instances[pluginId] = plugin;
            await plugin.InitializeAsync(context, ct);
            runtime.State = PluginState.Active;
            runtime.Error = null;
            runtime.ActivationMs = stopwatch.Elapsed.TotalMilliseconds;
            KernelLog.Write("kernel", $"插件已激活：{runtime.Descriptor.Name}（{runtime.Descriptor.Id}，{runtime.ActivationMs:F0}ms）");
            Events.Publish(new PluginActivated(runtime.Descriptor.Id));
            return true;
        }
        catch (Exception ex)
        {
            // 失败激活不能留 ghost service/contribution/subscription：
            // 这些注册没有 Active 插件可停用，正常 Deactivate 路径也进不来。
            try
            {
                if (_instances.TryGetValue(pluginId, out var created))
                {
                    context.BeginShutdown();
                    await created.ShutdownAsync(CancellationToken.None);
                }
            }
            catch { /* 清理失败不掩盖原始激活错误 */ }
            _contributions.RemoveByPlugin(pluginId);
            _services.RemoveByProvider(pluginId);
            lock (_gate)
            {
                _instances.Remove(pluginId);
                _contexts.Remove(pluginId);
            }
            Fail(runtime, ex.Message);
            return false;
        }
        finally
        {
            _activating.Value = previousProvider;
            PluginChanged?.Invoke(runtime);
        }
    }

    public async Task DeactivateAsync(string pluginId, CancellationToken ct = default)
    {
        var runtime = Find(pluginId);
        if (runtime is null || runtime.State is not PluginState.Active) return;
        var context = _contexts[pluginId];
        try
        {
            if (_instances.TryGetValue(pluginId, out var plugin))
            {
                context.BeginShutdown();
                await plugin.ShutdownAsync(ct);
            }
        }
        catch (Exception ex)
        {
            KernelLog.Write("kernel", $"插件停用出错：{runtime.Descriptor.Name}：{ex.Message}");
        }
        finally
        {
            // 顺序很重要：先撤贡献，再注销契约，最后断订阅
            _contributions.RemoveByPlugin(pluginId);
            _services.RemoveByProvider(pluginId);
            _instances.Remove(pluginId);
            _contexts.Remove(pluginId);
            runtime.State = PluginState.Stopped;
            KernelLog.Write("kernel", $"插件已停用：{runtime.Descriptor.Name}");
            Events.Publish(new PluginDeactivated(pluginId));
            PluginChanged?.Invoke(runtime);
        }
    }

    // ── 契约解析（懒激活）──

    public T Get<T>() where T : class
    {
        // 1) 用户在「服务与后端」里显式选了提供者：只认它（运行期切换立即生效）。
        var selected = SelectedProviderId(typeof(T));
        if (selected is not null)
        {
            if (_services.ResolveFrom<T>(selected) is { } picked) return picked;
            var runtime = Find(selected);
            if (runtime is { State: PluginState.Registered })
                ActivateAsync(selected).GetAwaiter().GetResult();
            if (_services.ResolveFrom<T>(selected) is { } activated) return activated;
            throw new KernelException(
                $"契约 {typeof(T).Name} 的提供者 {selected} 未提供实现" +
                (runtime is null ? "（插件未登记）" : $"（状态：{runtime.State}）"));
        }

        // 2) 未选择：按注册表优先级取；没有就先懒激活唯一提供者。
        if (_services.TryGet<T>(out var service)) return service;
        if (ProviderOf(typeof(T)) is { State: PluginState.Registered } provider)
        {
            ActivateAsync(provider.Descriptor.Id).GetAwaiter().GetResult();   // 懒激活：第一次要用才起
            if (_services.TryGet<T>(out service)) return service;
        }
        throw new KernelException($"没有插件提供契约 {typeof(T).Name}" +
            (ProviderOf(typeof(T)) is { } p ? $"（{p.Descriptor.Id} 状态：{p.State}）" : ""));
    }

    public async Task<T> GetAsync<T>(CancellationToken ct = default) where T : class
    {
        var selected = SelectedProviderId(typeof(T));
        if (selected is not null)
        {
            if (_services.ResolveFrom<T>(selected) is { } picked) return picked;
            var runtime = Find(selected);
            if (runtime is { State: PluginState.Registered })
                await ActivateAsync(selected, ct).ConfigureAwait(false);
            if (_services.ResolveFrom<T>(selected) is { } activated) return activated;
            throw new KernelException(
                $"契约 {typeof(T).Name} 的提供者 {selected} 未提供实现" +
                (runtime is null ? "（插件未登记）" : $"（状态：{runtime.State}）"));
        }

        if (_services.TryGet<T>(out var service)) return service;
        if (ProviderOf(typeof(T)) is { State: PluginState.Registered } provider)
        {
            await ActivateAsync(provider.Descriptor.Id, ct).ConfigureAwait(false);
            if (_services.TryGet<T>(out service)) return service;
        }
        throw new KernelException($"没有插件提供契约 {typeof(T).Name}" +
            (ProviderOf(typeof(T)) is { } p ? $"（{p.Descriptor.Id} 状态：{p.State}）" : ""));
    }

    public bool TryGet<T>(out T? service) where T : class
    {
        var selected = SelectedProviderId(typeof(T));
        if (selected is not null)
        {
            service = _services.ResolveFrom<T>(selected);
            return service is not null;
        }
        return _services.TryGet(out service);
    }

    public async Task<T?> TryGetAsync<T>(bool activateIfNeeded = true,
        CancellationToken ct = default) where T : class
    {
        var selected = SelectedProviderId(typeof(T));
        if (selected is not null)
        {
            if (_services.ResolveFrom<T>(selected) is { } picked) return picked;
            if (!activateIfNeeded) return null;
            var runtime = Find(selected);
            if (runtime is { State: PluginState.Registered })
                await ActivateAsync(selected, ct).ConfigureAwait(false);
            return _services.ResolveFrom<T>(selected);
        }

        if (_services.TryGet<T>(out var service)) return service;
        if (!activateIfNeeded) return null;
        if (ProviderOf(typeof(T)) is { State: PluginState.Registered } provider)
        {
            await ActivateAsync(provider.Descriptor.Id, ct).ConfigureAwait(false);
            if (_services.TryGet<T>(out service)) return service;
        }
        return null;
    }

    public IReadOnlyList<T> GetAll<T>() where T : class => _services.GetAll<T>();

    public async Task<IReadOnlyList<T>> GetAllAsync<T>(bool activateIfNeeded = true,
        CancellationToken ct = default) where T : class
    {
        if (activateIfNeeded)
        {
            List<PluginRuntime> providers;
            lock (_gate)
                providers = [.. _plugins.Where(p =>
                    p.State == PluginState.Registered && p.Descriptor.Provides.Contains(typeof(T)))];
            foreach (var provider in providers)
                await ActivateAsync(provider.Descriptor.Id, ct).ConfigureAwait(false);
        }
        return _services.GetAll<T>();
    }

    public PluginRuntime? ProviderOf(Type contract)
    {
        // 显式选择优先：设置页切了提供者，诊断/懒激活都要看它。
        if (SelectedProviderId(contract) is { } selected)
            return Find(selected);

        // 已注册服务时，和服务注册表"当前会赢"的实现保持一致；
        // 还没注册（懒激活前）则退回"最后登记的那个提供者"。
        if (_services.Resolve(contract) is { } winner)
        {
            lock (_gate)
                return _plugins.FirstOrDefault(p => p.Descriptor.Id == winner.ProviderId);
        }
        lock (_gate)
            return _plugins.LastOrDefault(p =>
                p.State == PluginState.Registered && p.Descriptor.Provides.Contains(contract));
    }

    /// <summary>
    /// 某契约的显式提供者选择（插件 id）。
    /// 键支持三种写法：契约别名（host.fs）、契约类型全名、插件页传入的 FullName。
    /// </summary>
    internal string? SelectedProviderId(Type contract)
    {
        lock (_gate)
        {
            if (contract.FullName is { Length: > 0 } fullName &&
                _providers.TryGetValue(fullName, out var byFullName))
                return byFullName;

            foreach (var (alias, type) in _aliases)
            {
                if (type == contract && _providers.TryGetValue(alias, out var byAlias))
                    return byAlias;
            }
        }
        return null;
    }

    private IReadOnlyList<PluginRuntime> SelectableProviders()
    {
        lock (_gate)
            return [.. _plugins.Where(p => p.State is PluginState.Registered or PluginState.Active)];
    }

    private Type? ResolveContractType(string contract)
    {
        if (_aliases.TryGetValue(contract, out var aliased)) return aliased;
        lock (_gate)
            foreach (var plugin in _plugins)
                foreach (var type in plugin.Descriptor.Provides)
                    if (string.Equals(type.FullName, contract, StringComparison.Ordinal)
                        || string.Equals(type.Name, contract, StringComparison.Ordinal))
                        return type;
        return null;
    }

    /// <summary>插件 apiVersion 与内核兼容：同 major，minor 不高于内核。</summary>
    /// <summary>
    /// 插件 API 版本是否被内核接受。
    /// 显式清单（1.0 / 2.0）按 <see cref="KernelVersion.SupportedApiVersions"/> 判定；
    /// 主机内置插件用 <see cref="KernelVersion.ApiVersion"/>。
    /// </summary>
    private static bool ApiCompatible(string? apiVersion)
    {
        if (string.IsNullOrWhiteSpace(apiVersion)) return true;
        if (KernelVersion.SupportedApiVersions.Contains(apiVersion, StringComparer.Ordinal)) return true;
        if (!Version.TryParse(apiVersion, out var wanted)
            || !Version.TryParse(KernelVersion.ApiVersion, out var host))
            return false;
        return wanted.Major == host.Major && wanted.Minor <= host.Minor;
    }

    private int DependencyDepth(PluginRuntime runtime, Dictionary<string, int> memo, HashSet<string> visiting)
    {
        if (memo.TryGetValue(runtime.Descriptor.Id, out var known)) return known;
        if (!visiting.Add(runtime.Descriptor.Id)) return 0;
        var depth = 0;
        foreach (var dependency in runtime.Descriptor.Depends.Keys)
            if (Find(dependency) is { } dep)
                depth = Math.Max(depth, 1 + DependencyDepth(dep, memo, visiting));
        visiting.Remove(runtime.Descriptor.Id);
        memo[runtime.Descriptor.Id] = depth;
        return depth;
    }

    // ── 内部 ──

    private PluginRuntime? Find(string id)
    {
        lock (_gate) return _plugins.FirstOrDefault(p => p.Descriptor.Id == id);
    }

    private List<PluginRuntime> Snapshot(PluginKind kind, PluginActivation activation)
    {
        lock (_gate)
            return [.. _plugins.Where(p => p.Descriptor.Kind == kind && p.Descriptor.Activation == activation)];
    }

    /// <summary>最小依赖版本校验：支持 *、精确版本、^major、&gt;=/&gt;/&lt;=/&lt;。</summary>
    private static bool VersionSatisfies(string actual, string requested)
    {
        var want = requested.Trim();
        if (want.Length == 0 || want == "*") return true;
        if (!Version.TryParse(actual, out var have)) return false;
        if (want[0] == '^')
        {
            if (!Version.TryParse(want[1..], out var min)) return false;
            return have >= min && (min.Major == 0 || have.Major == min.Major);
        }
        foreach (var (prefix, compare) in new (string, Func<int, bool>)[]
                 {
                     (">=", c => c >= 0), (">", c => c > 0),
                     ("<=", c => c <= 0), ("<", c => c < 0),
                 })
        {
            if (!want.StartsWith(prefix, StringComparison.Ordinal)) continue;
            if (!Version.TryParse(want[prefix.Length..].Trim(), out var bound)) return false;
            return compare(have.CompareTo(bound));
        }
        return Version.TryParse(want, out var exact) && have == exact;
    }

    private void Fail(PluginRuntime runtime, string message)
    {
        runtime.State = PluginState.Failed;
        runtime.Error = message;
        KernelLog.Write("kernel", $"插件激活失败：{runtime.Descriptor.Name}（{runtime.Descriptor.Id}）：{message}");
        PluginChanged?.Invoke(runtime);
    }
}

/// <summary>插件激活完成</summary>
public sealed record PluginActivated(string PluginId);

/// <summary>插件已停用</summary>
public sealed record PluginDeactivated(string PluginId);

/// <summary>插件自己的配置分区：plugin-config/&lt;id&gt;.json，改一次存一次</summary>
internal sealed class PluginSettingsFile : ISettingsScope
{
    private readonly string _path;
    private readonly Dictionary<string, string> _values;
    private readonly object _gate = new();

    public PluginSettingsFile(string path)
    {
        _path = path;
        _values = Load(path);
    }

    private static Dictionary<string, string> Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new Dictionary<string, string>(StringComparer.Ordinal);
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new(StringComparer.Ordinal);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);   // 坏配置按空处理
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            lock (_gate) File.WriteAllText(_path, JsonSerializer.Serialize(_values, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            KernelLog.Write("kernel", $"插件配置写入失败：{ex.Message}");
        }
    }

    public string Get(string key, string fallback = "")
    {
        lock (_gate) return _values.TryGetValue(key, out var value) ? value : fallback;
    }

    public int GetInt(string key, int fallback = 0) =>
        int.TryParse(Get(key), out var value) ? value : fallback;

    public bool GetBool(string key, bool fallback = false) =>
        bool.TryParse(Get(key), out var value) ? value : fallback;

    public void Set(string key, string value)
    {
        lock (_gate) _values[key] = value;
        Save();
    }

    public void Set(string key, int value) => Set(key, value.ToString());
    public void Set(string key, bool value) => Set(key, value ? "true" : "false");

    public IReadOnlyDictionary<string, string> All
    {
        get
        {
            lock (_gate) return new Dictionary<string, string>(_values, StringComparer.Ordinal);
        }
    }
}

/// <summary>插件上下文实现（内核内部用）</summary>
internal sealed class PluginContext : IPluginContext, IPluginLogger, IPluginPaths
{
    private readonly KernelHost _kernel;
    private readonly KernelOptions _options;
    private readonly List<IDisposable> _subscriptions = [];
    private readonly PluginSettingsFile _settings;
    private bool _shuttingDown;

    public PluginContext(KernelHost kernel, PluginDescriptor descriptor, KernelOptions options)
    {
        _kernel = kernel;
        _options = options;
        Descriptor = descriptor;
        _settings = new PluginSettingsFile(Path.Combine(options.DataRoot, "plugin-config", $"{descriptor.Id}.json"));
        // 权限来自裁决：签名状态 + 声明的权限 + 宿主信任开关，
        // 「随包分发」本身不带来任何额外权限。
        Grant = new PluginGrant
        {
            Trust = descriptor.Trust,
            Declared = descriptor.Permissions,
            Policy = options.TrustPolicy,
            AllowTrustedHost = descriptor.Trust == PluginTrust.Verified && options.AllowTrustedHostPlugins,
        };
        // 已签名插件拥有最高执行权限（不必逐项声明）；其它插件用裁决后的集合。
        Permissions = Grant.IsTrustedHost ? ["*"] : Grant.Resolve();
        // 门控视图：未签名插件拿不到宿主信任级契约，也不能挂 UI 贡献 / 订阅事件。
        Services = new GatedServiceRegistry(kernel.Services, Grant, kernel.TrustedContracts);
        Events = new GatedEventBus(kernel.Events, Grant);
        Contributions = new GatedContributionRegistry(kernel.Contributions, Grant, descriptor.Id);
    }

    public PluginDescriptor Descriptor { get; }

    /// <summary>本次激活的权限裁决结果（诊断页展示用）</summary>
    public PluginGrant Grant { get; }
    public IKernel Kernel => _kernel;
    public IServiceRegistry Services { get; }
    public IEventBus Events { get; }
    public IContributionRegistry Contributions { get; }
    public ISettingsScope Settings => _settings;
    public IPluginLogger Log => this;
    public IPluginPaths Paths => this;
    public IReadOnlyCollection<string> Permissions { get; }

    public string Data => Ensure(Path.Combine(_options.DataRoot, "plugin-data", Descriptor.Id));
    public string Cache => Ensure(Path.Combine(_options.DataRoot, "plugin-cache", Descriptor.Id));

    public IDisposable Subscribe<TEvent>(Action<TEvent> handler) where TEvent : notnull
    {
        // 走门控视图（Events 已在构造时换成受限总线），权限不足会在这里被拒。
        var subscription = Events.Subscribe(handler);
        Track(subscription);
        return subscription;
    }

    private static string Ensure(string path)
    {
        Directory.CreateDirectory(path);
        return path;
    }

    internal void BeginShutdown()
    {
        _shuttingDown = true;
        foreach (var subscription in _subscriptions) subscription.Dispose();
        _subscriptions.Clear();
    }

    /// <summary>上下文代管的订阅（停用时自动断，插件忘了注销也不会泄漏）</summary>
    internal void Track(IDisposable subscription)
    {
        if (_shuttingDown) subscription.Dispose();
        else _subscriptions.Add(subscription);
    }

    public void Info(string message) => KernelLog.Write("plugin", $"[{Descriptor.Id}] {message}");
    public void Warn(string message) => KernelLog.Write("plugin", $"[{Descriptor.Id}] 警告：{message}");
    public void Error(string message, Exception? ex = null) =>
        KernelLog.Write("plugin", $"[{Descriptor.Id}] 错误：{message}{(ex is null ? "" : $"（{ex.Message}）")}");
}
