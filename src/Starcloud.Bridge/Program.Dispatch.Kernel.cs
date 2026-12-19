
namespace Starcloud.Bridge;

public static partial class Program
{
    private static async Task<object?> DispatchKernelAsync(TextWriter stdout, string method, JsonElement p)
    {
        switch (method)
        {
            case "kernel.plan":
                return new
                {
                    text = _kernel is null
                        ? "内核未初始化"
                        : KernelPlanReport.ToText(_kernel.Plan()),
                };

            case "kernel.providers":
            {
                var contract = p.TryGetProperty("contract", out var contractElement) &&
                               contractElement.ValueKind == JsonValueKind.String
                    ? contractElement.GetString() ?? ""
                    : "";
                return new
                {
                    contract,
                    providers = _kernel?.Providers(contract) ?? Array.Empty<string>(),
                };
            }

            default:
                throw new Exception($"未知方法：{method}");
        }
    }
}
