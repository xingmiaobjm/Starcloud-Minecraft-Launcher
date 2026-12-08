using Starcloud.Stellaria.Kernel;
using Xunit;

namespace Starcloud.Core.Tests;

public class KernelPlanReportTests
{
    [Fact]
    public void 报告包含顺序与阻断原因()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sc-plan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var kernel = new KernelHost(new KernelOptions { DataRoot = dir, Platform = "windows-x64" });
            kernel.Register(new PluginDescriptor { Id = "p.ok", Name = "好", Kind = PluginKind.Engine },
                _ => new Noop());
            kernel.Register(new PluginDescriptor
            {
                Id = "p.bad",
                Name = "坏",
                Depends = new Dictionary<string, string> { ["p.missing"] = "^1.0" },
            }, _ => new Noop());

            var text = KernelPlanReport.ToText(kernel.Plan());
            Assert.Contains("p.ok", text);
            Assert.DoesNotContain("p.bad 1.0.0", text);
            Assert.Contains("p.bad", text);
            Assert.Contains("缺少依赖 p.missing", text);
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class Noop : PluginBase { }
}
