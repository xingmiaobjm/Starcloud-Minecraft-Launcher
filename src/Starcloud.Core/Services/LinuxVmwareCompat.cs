// Linux + VMware SVGA3D 兼容：让 26.x（SDL3 / RenderPearl）游戏走 Mesa 软件渲染。
//
// 真实故障（2026-12-16 Ubuntu GNOME + VMware SVGA3D + Minecraft 26.4）：
// 游戏能创建窗口并渲染主菜单全景背景，但标题/按钮等 GUI 层完全不显示；
// 同一份游戏文件改用 Mesa llvmpipe（LIBGL_ALWAYS_SOFTWARE=1）后主菜单完整显示。
// 原因是 SVGA3D OpenGL 驱动与 26.x RenderPearl 的 GUI 渲染路径不兼容，因此只对
// Linux + VMware 显卡 + 26.x 版本注入 LIBGL_ALWAYS_SOFTWARE=1，旧版本（1.x）不受影响。
// 用户显式设置了 LIBGL_ALWAYS_SOFTWARE 时尊重用户配置。

using System.Text.RegularExpressions;

namespace Starcloud.Core.Services;

public static class LinuxVmwareCompat
{
    public const string SoftwareGlVariable = "LIBGL_ALWAYS_SOFTWARE";

    /// <summary>26.x 及之后的年份版本号使用 SDL3 + RenderPearl（如 26.4、26w01a）。</summary>
    public static bool IsSdl3Version(string? versionId)
    {
        if (string.IsNullOrWhiteSpace(versionId)) return false;
        var m = Regex.Match(versionId, @"^(\d+)[.w]");
        return m.Success && int.TryParse(m.Groups[1].Value, out var major) && major >= 26;
    }

    /// <summary>当前 Linux 主机是否为 VMware 虚拟显卡（PCI vendor 0x15ad）。</summary>
    public static bool DetectVmwareGpu()
    {
        try
        {
            const string drm = "/sys/class/drm";
            if (Directory.Exists(drm))
            {
                foreach (var card in Directory.EnumerateDirectories(drm, "card*"))
                {
                    var vendorFile = Path.Combine(card, "device", "vendor");
                    if (!File.Exists(vendorFile)) continue;
                    var vendor = File.ReadAllText(vendorFile).Trim();
                    if (vendor.Equals("0x15ad", StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
        }
        catch { /* 读不到 sysfs 时继续看 DMI */ }

        try
        {
            var sysVendor = File.ReadAllText("/sys/class/dmi/id/sys_vendor");
            if (sysVendor.Contains("VMware", StringComparison.OrdinalIgnoreCase)) return true;
        }
        catch { /* 非 Linux 或无法读取：按非 VMware 处理 */ }
        return false;
    }

    public static bool ShouldForceSoftware(
        string? versionId,
        IReadOnlyDictionary<string, string>? env,
        bool isLinux,
        bool isVmware)
    {
        if (!isLinux || !isVmware || !IsSdl3Version(versionId)) return false;
        return !(env is not null
                 && env.TryGetValue(SoftwareGlVariable, out var value)
                 && !string.IsNullOrWhiteSpace(value));
    }

    /// <summary>按当前平台/环境生效：返回合并后的环境变量；无需处理时原样返回。</summary>
    public static IReadOnlyDictionary<string, string>? Apply(
        string? versionId, IReadOnlyDictionary<string, string>? env)
    {
        var result = Apply(versionId, env, OperatingSystem.IsLinux(), DetectVmwareGpu());
        if (!ReferenceEquals(result, env))
            LauncherLog.Debug("launch",
                $"VMware SVGA3D 兼容：{versionId} 使用 Mesa 软件渲染（LIBGL_ALWAYS_SOFTWARE=1）");
        return result;
    }

    /// <summary>可测试重载：显式传入平台与显卡环境。</summary>
    public static IReadOnlyDictionary<string, string>? Apply(
        string? versionId, IReadOnlyDictionary<string, string>? env, bool isLinux, bool isVmware)
    {
        if (!ShouldForceSoftware(versionId, env, isLinux, isVmware)) return env;
        var merged = env is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(env, StringComparer.Ordinal);
        merged[SoftwareGlVariable] = "1";
        return merged;
    }
}
