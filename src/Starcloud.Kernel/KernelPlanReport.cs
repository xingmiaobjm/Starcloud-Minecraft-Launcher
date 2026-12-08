// 内核 · 计划报告：把依赖解析结果变成一段可读文本（插件页/诊断/日志共用）。

using System.Text;

namespace Starcloud.Stellaria.Kernel;

public static class KernelPlanReport
{
    public static string ToText(KernelPlan plan)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"激活顺序（{plan.Order.Count}）：");
        for (var i = 0; i < plan.Order.Count; i++)
        {
            var descriptor = plan.Order[i].Descriptor;
            builder.AppendLine($"  {i + 1}. {descriptor.Id} {descriptor.Version} [{descriptor.Kind}]");
        }

        if (plan.Blocked.Count > 0)
        {
            builder.AppendLine("阻断：");
            foreach (var issue in plan.Blocked)
                builder.AppendLine($"  - {issue.PluginId}: {issue.Reason}");
        }

        if (plan.Warnings.Count > 0)
        {
            builder.AppendLine("提示：");
            foreach (var issue in plan.Warnings)
                builder.AppendLine($"  - {issue.PluginId}: {issue.Reason}");
        }

        if (plan.Replaced.Count > 0)
            builder.AppendLine("被顶替：" + string.Join(", ", plan.Replaced));

        // 信任状态：诊断页要能一眼看出"谁拿到了最高执行权限、谁只是第三方未验证"。
        var trusted = plan.Order
            .Select(p => p.Descriptor)
            .Where(d => d.Trust == PluginTrust.Verified)
            .Select(d => d.Id)
            .ToList();
        builder.AppendLine(trusted.Count > 0
            ? "最高执行权限（官方签名）：" + string.Join(", ", trusted)
            : "最高执行权限（官方签名）：无（所有插件按第三方未验证处理）");

        return builder.ToString();
    }
}
