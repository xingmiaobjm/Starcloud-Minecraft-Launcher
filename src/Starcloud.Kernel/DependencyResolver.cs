// 内核 · 依赖解析：先出计划，再按计划激活。
//
// 规则（与计划文档一致）：
//   depends   → 必须是可用的具体插件，版本区间要满足；缺失/不符/被阻断 → 本插件 Unavailable
//   requires  → 能力契约（别名或类型全名）；0 个提供者 / 多个且未选择 → 拒绝；
//               选中/唯一提供者会作为依赖边先激活
//   optional  → 找不到或多义只记 warning，插件照常激活（用 TryGet 降级）
//   conflicts → 双向冲突，确定性地保留先出现者，后者 Unavailable
//   replaces  → 选中本插件时顶替目标（目标从计划剔除并记 warning）
//   循环      → 报环路径，环上全部 Unavailable
//   排序      → kind 次序 → 依赖深度（拓扑后序）→ 注册顺序 → id，保证同一输入同一计划

using System;
using System.Collections.Generic;

namespace Starcloud.Stellaria.Kernel;

public sealed record PlanIssue(string PluginId, string Reason);

public sealed record KernelPlan(
    IReadOnlyList<PluginRuntime> Order,
    IReadOnlyList<PlanIssue> Blocked,
    IReadOnlyList<PlanIssue> Warnings,
    IReadOnlyList<string> Replaced)
{
    public static KernelPlan Empty { get; } = new([], [], [], []);
}

internal static class DependencyResolver
{
    public static KernelPlan Resolve(
        IReadOnlyList<PluginRuntime> plugins,
        IReadOnlyDictionary<string, string> selection,
        IReadOnlyDictionary<string, Type> aliases)
    {
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < plugins.Count; i++) index[plugins[i].Descriptor.Id] = i;

        var blocked = new Dictionary<string, string>(StringComparer.Ordinal);
        var warnings = new List<PlanIssue>();
        var replaced = new List<string>();

        // 只考虑"可以激活"的插件；禁用/失败/不可用的不进入计划，也不影响别人。
        // 已激活的也纳入计划（幂等：重复 Plan 不应把正在跑的插件当成不存在）。
        var eligible = new List<PluginRuntime>();
        foreach (var plugin in plugins)
            if (plugin.State is PluginState.Registered or PluginState.Active) eligible.Add(plugin);

        var eligibleIds = new HashSet<string>(eligible.Select(p => p.Descriptor.Id), StringComparer.Ordinal);
        var edges = eligible.ToDictionary(p => p.Descriptor.Id,
            _ => new List<string>(), StringComparer.Ordinal);

        foreach (var plugin in eligible)
        {
            var descriptor = plugin.Descriptor;

            foreach (var (dependencyId, range) in descriptor.Depends)
            {
                if (!index.TryGetValue(dependencyId, out var depIndex))
                {
                    blocked[descriptor.Id] = $"缺少依赖 {dependencyId} {range}";
                    break;
                }
                var dependency = plugins[depIndex];
                if (!eligibleIds.Contains(dependencyId))
                {
                    blocked[descriptor.Id] = $"依赖 {dependencyId} 当前不可用";
                    break;
                }
                if (!PluginVersionRange.Satisfies(dependency.Descriptor.Version, range))
                {
                    blocked[descriptor.Id] =
                        $"依赖 {dependencyId} 版本 {dependency.Descriptor.Version} 不满足 {range}";
                    break;
                }
                AddEdge(edges, descriptor.Id, dependencyId);
            }

            if (blocked.ContainsKey(descriptor.Id)) continue;

            foreach (var (contract, range) in descriptor.Requires)
            {
                var (provider, error) = FindProvider(contract, range, eligible, selection, aliases);
                if (provider is null)
                {
                    blocked[descriptor.Id] = error ?? $"缺少能力 {contract} {range}";
                    break;
                }
                AddEdge(edges, descriptor.Id, provider.Descriptor.Id);
            }

            if (blocked.ContainsKey(descriptor.Id)) continue;

            foreach (var (contract, range) in descriptor.Optional)
            {
                var (provider, error) = FindProvider(contract, range, eligible, selection, aliases);
                if (provider is null)
                    warnings.Add(new PlanIssue(descriptor.Id,
                        $"可选能力 {contract} {range} 未启用：{error ?? "无提供者"}"));
                else
                    AddEdge(edges, descriptor.Id, provider.Descriptor.Id);
            }
        }

        var kept = new HashSet<string>(
            eligible.Where(p => !blocked.ContainsKey(p.Descriptor.Id)).Select(p => p.Descriptor.Id),
            StringComparer.Ordinal);

        // 冲突：注册更晚的一方退出（确定性）。
        foreach (var plugin in eligible)
        {
            var id = plugin.Descriptor.Id;
            if (!kept.Contains(id)) continue;
            foreach (var otherId in plugin.Descriptor.Conflicts)
            {
                if (otherId == id || !kept.Contains(otherId)) continue;
                // 注册更晚的一方退出（确定性）
                var loser = index[id] > index[otherId] ? id : otherId;
                kept.Remove(loser);
                blocked[loser] = $"与 {(index[id] > index[otherId] ? otherId : id)} 冲突";
            }
        }

        // replaces：kept 里声明 replaces 的插件顶替目标。
        foreach (var id in kept.ToArray())
        {
            var plugin = plugins[index[id]];
            foreach (var target in plugin.Descriptor.Replaces)
            {
                if (target == id || !kept.Contains(target)) continue;
                kept.Remove(target);
                replaced.Add(target);
                warnings.Add(new PlanIssue(target, $"被 {id} 顶替"));
            }
        }

        // 传播阻断：依赖了被剔除/阻断插件的插件也不可用。
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var id in kept.ToArray())
            {
                if (!edges.TryGetValue(id, out var targets)) continue;
                foreach (var target in targets)
                {
                    if (kept.Contains(target)) continue;
                    kept.Remove(id);
                    blocked[id] = $"依赖 {target} 不可用";
                    changed = true;
                    break;
                }
            }
        }

        // 循环检测（只在 kept 内）。
        var cycles = FindCycle(kept, edges);
        foreach (var id in cycles)
        {
            kept.Remove(id);
            blocked[id] = "存在循环依赖";
        }

        // 拓扑后序 + 确定性排序。
        var ordered = new List<PluginRuntime>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in kept
                     .OrderBy(x => KindOrder(plugins[index[x]].Descriptor.Kind))
                     .ThenBy(x => index[x])
                     .ThenBy(x => x, StringComparer.Ordinal))
        {
            Visit(id);
        }

        void Visit(string id)
        {
            if (!kept.Contains(id) || !visited.Add(id)) return;
            if (edges.TryGetValue(id, out var targets))
                foreach (var target in targets.OrderBy(x => index.TryGetValue(x, out var targetIndex) ? targetIndex : int.MaxValue))
                    Visit(target);
            ordered.Add(plugins[index[id]]);
        }

        return new KernelPlan(
            ordered,
            blocked.Select(kv => new PlanIssue(kv.Key, kv.Value))
                .OrderBy(issue => index.TryGetValue(issue.PluginId, out var issueIndex) ? issueIndex : int.MaxValue)
                .ToList(),
            warnings,
            replaced);
    }

    public static (PluginRuntime? Provider, string? Error) FindProvider(
        string contract,
        string range,
        IReadOnlyList<PluginRuntime> eligible,
        IReadOnlyDictionary<string, string> selection,
        IReadOnlyDictionary<string, Type> aliases)
    {
        var type = ResolveContract(contract, eligible, aliases);
        if (type is null) return (null, $"未知契约 {contract}");

        var candidates = eligible.Where(p => p.Descriptor.Provides.Contains(type)).ToList();
        if (candidates.Count == 0) return (null, $"没有插件提供 {contract}");

        if (selection.TryGetValue(contract, out var selectedId))
        {
            var selected = candidates.FirstOrDefault(p => p.Descriptor.Id == selectedId);
            if (selected is not null)
                return PluginVersionRange.Satisfies(selected.Descriptor.Version, range)
                    ? (selected, null)
                    : (null, $"{selectedId} 版本 {selected.Descriptor.Version} 不满足 {range}");
            return (null, $"选择的提供者 {selectedId} 不在可用列表");
        }

        if (candidates.Count > 1)
            return (null, $"{contract} 有多个提供者（{string.Join("/", candidates.Select(c => c.Descriptor.Id))}），请选择");

        var only = candidates[0];
        return PluginVersionRange.Satisfies(only.Descriptor.Version, range)
            ? (only, null)
            : (null, $"{only.Descriptor.Id} 版本 {only.Descriptor.Version} 不满足 {range}");
    }

    private static Type? ResolveContract(
        string contract,
        IReadOnlyList<PluginRuntime> eligible,
        IReadOnlyDictionary<string, Type> aliases)
    {
        if (aliases.TryGetValue(contract, out var aliased)) return aliased;
        foreach (var plugin in eligible)
            foreach (var type in plugin.Descriptor.Provides)
                if (string.Equals(type.FullName, contract, StringComparison.Ordinal)
                    || string.Equals(type.Name, contract, StringComparison.Ordinal))
                    return type;
        return null;
    }

    private static void AddEdge(Dictionary<string, List<string>> edges, string from, string to)
    {
        if (from == to) return;
        var list = edges[from];
        if (!list.Contains(to, StringComparer.Ordinal)) list.Add(to);
    }

    private static HashSet<string> FindCycle(HashSet<string> nodes, Dictionary<string, List<string>> edges)
    {
        var color = new Dictionary<string, int>(StringComparer.Ordinal);
        var stack = new List<string>();
        var cycle = new HashSet<string>(StringComparer.Ordinal);

        void Dfs(string node)
        {
            color[node] = 1;
            stack.Add(node);
            if (edges.TryGetValue(node, out var targets))
            {
                foreach (var next in targets)
                {
                    if (!nodes.Contains(next)) continue;
                    if (!color.TryGetValue(next, out var c)) { Dfs(next); continue; }
                    if (c == 1)
                    {
                        var at = stack.LastIndexOf(next);
                        if (at >= 0)
                            for (var i = at; i < stack.Count; i++) cycle.Add(stack[i]);
                    }
                }
            }
            stack.RemoveAt(stack.Count - 1);
            color[node] = 2;
        }

        foreach (var node in nodes)
            if (!color.ContainsKey(node)) Dfs(node);
        return cycle;
    }

    private static int KindOrder(PluginKind kind) => kind switch
    {
        PluginKind.Host => -1,
        PluginKind.Engine => 0,
        PluginKind.Feature => 1,
        PluginKind.Assistant => 2,
        PluginKind.Ui => 3,
        _ => 4,
    };
}
