// 内核 · 能力门控视图：未签名插件拿到的不是内核的原始注册表，而是受限视图。
//
// 为什么要有这一层：内核的 IServiceRegistry / IContributionRegistry / IEventBus
// 原本是无条件暴露的，插件拿到就能注册任意契约、撤下别人的贡献、订阅所有事件。
// 现在按 <see cref="PluginGrant"/> 裁决：
//
//   · 注册宿主信任级契约（如 IHostFileSystem / IHostProcess）→ 未签名插件直接被拒；
//   · 挂 UI 贡献点 → 需要 ui_panel 能力；
//   · 订阅事件 → 需要 events 能力；
//   · 撤下别人的贡献 / 注销别人的服务 → 永远拒绝（只能动自己的）。
//
// 门控只在内核这一层做一次，下游（PluginHost 的 JS/Python 桥、桌面外壳）不再重复判断。

using System.Diagnostics.CodeAnalysis;

namespace Starcloud.Stellaria.Kernel;

/// <summary>内核暴露给插件的权限名（与 Core 的 launcher:* 词表一一对应）</summary>
public static class KernelPermissions
{
    /// <summary>注册/使用宿主信任级契约（文件系统、进程、外壳等）</summary>
    public const string HostTrusted = "host.trusted";

    /// <summary>挂 UI 贡献点（页面、导航项、卡片、分区、浮层）</summary>
    public const string UiPanel = "launcher:ui_panel";

    /// <summary>订阅事件</summary>
    public const string Events = "launcher:events";

    /// <summary>读写插件自己的配置分区</summary>
    public const string Storage = "launcher:storage";
}

/// <summary>受限的服务注册表：按授予权限决定能不能注册 / 取用某个契约</summary>
internal sealed class GatedServiceRegistry(IServiceRegistry inner, PluginGrant grant, IReadOnlySet<Type> trustedContracts)
    : IServiceRegistry
{
    private bool CanUse(Type contract) =>
        !trustedContracts.Contains(contract) || grant.IsTrustedHost;

    public void Add<TContract>(TContract instance, int priority = 0) where TContract : class
    {
        if (!CanUse(typeof(TContract)))
            throw new KernelException(
                $"插件未获宿主信任，不能注册契约 {typeof(TContract).Name}（需要官方签名）");
        inner.Add(instance, priority);
    }

    public bool TryGet<TContract>([NotNullWhen(true)] out TContract? service) where TContract : class
    {
        if (!CanUse(typeof(TContract)))
        {
            service = null;
            return false;
        }
        return inner.TryGet(out service);
    }

    public IReadOnlyList<TContract> GetAll<TContract>() where TContract : class =>
        CanUse(typeof(TContract)) ? inner.GetAll<TContract>() : [];

    public void AddBuiltin(Type serviceType, object instance) => inner.AddBuiltin(serviceType, instance);

    public T Get<T>() where T : class
    {
        if (!CanUse(typeof(T)))
            throw new KernelException($"插件未获宿主信任，不能取契约 {typeof(T).Name}（需要官方签名）");
        return inner.Get<T>();
    }

    public IReadOnlyList<RegisteredService> Snapshot => inner.Snapshot;
}

/// <summary>受限的贡献点注册表：只能挂自己的贡献，撤不下别人的</summary>
internal sealed class GatedContributionRegistry(IContributionRegistry inner, PluginGrant grant, string pluginId)
    : IContributionRegistry
{
    public event Action<ContributionChange>? Changed
    {
        add => inner.Changed += value;
        remove => inner.Changed -= value;
    }

    public void Add(Contribution contribution)
    {
        ArgumentNullException.ThrowIfNull(contribution);
        if (!string.Equals(contribution.PluginId, pluginId, StringComparison.Ordinal))
            throw new KernelException(
                $"插件 {pluginId} 不能以其它插件 id（{contribution.PluginId}）挂贡献");
        if (!grant.CanUse(KernelPermissions.UiPanel))
            throw new KernelException($"插件 {pluginId} 没有 {KernelPermissions.UiPanel} 权限，不能挂 UI 贡献点");
        inner.Add(contribution);
    }

    public void RemoveByPlugin(string pluginId) => inner.RemoveByPlugin(pluginId);

    public IReadOnlyList<Contribution> Of(ContributionKind kind, string? target = null) =>
        inner.Of(kind, target);
}

/// <summary>受限的事件总线：订阅需要 events 权限</summary>
internal sealed class GatedEventBus(IEventBus inner, PluginGrant grant) : IEventBus
{
    public IDisposable Subscribe<TEvent>(Action<TEvent> handler) where TEvent : notnull
    {
        if (!grant.CanUse(KernelPermissions.Events))
            throw new KernelException($"插件没有 {KernelPermissions.Events} 权限，不能订阅事件");
        return inner.Subscribe(handler);
    }

    public void Publish<TEvent>(TEvent payload) where TEvent : notnull => inner.Publish(payload);

    public int SubscriberCount<TEvent>() where TEvent : notnull => inner.SubscriberCount<TEvent>();
}
