// macOS + LWJGL 2 兼容：注入 CGLDisable 垫片（native/macos/lwjgl2_surface_fix.c）。
// macOS 26 的 OpenGL-on-Metal（QEMU 虚拟 GPU）上，LWJGL 2.9.2 创建窗口时调用的
// CGLDisable(kCGLCESurfaceBackingSize) 会让默认帧缓冲变为 GL_FRAMEBUFFER_UNDEFINED(0x8219)，
// 导致 Minecraft 1.12.2 抛 "glCheckFramebufferStatus returned unknown status:33305"。
// 垫片把该调用变为空操作，默认帧缓冲保持 COMPLETE。

using System.Text.RegularExpressions;

namespace Starcloud.Core.Services;

public static class MacLwjgl2Compat
{
    public const string DylibFileName = "libstarcloud_lwjgl2_fix.dylib";
    private const string ResourceName = "Starcloud.Core.Resources.macos." + DylibFileName;
    private const string DyldInsertLibraries = "DYLD_INSERT_LIBRARIES";

    /// <summary>版本是否使用 LWJGL 2（1.13 之前；快照等无法解析的命名按现代 LWJGL 3 处理）。</summary>
    public static bool IsLwjgl2Version(string? versionId)
    {
        if (string.IsNullOrWhiteSpace(versionId)) return false;
        var m = Regex.Match(versionId, @"^1\.(\d+)");
        return m.Success && int.TryParse(m.Groups[1].Value, out var minor) && minor < 13;
    }

    /// <summary>把内置垫片释放到数据目录（按内容校验，升级后自动覆盖），返回绝对路径。</summary>
    public static string EnsureDylib(string? dataDir = null)
    {
        var dir = Path.Combine(dataDir ?? LauncherPaths.DataDir, "compat");
        var path = Path.Combine(dir, DylibFileName);
        using var stream = typeof(MacLwjgl2Compat).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"缺少内置兼容库资源：{ResourceName}");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var bytes = buffer.ToArray();
        if (File.Exists(path))
        {
            try
            {
                if (File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) return path;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        Directory.CreateDirectory(dir);
        var tmp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, overwrite: true);
        return path;
    }

    /// <summary>合并环境变量：保留已有 DYLD_INSERT_LIBRARIES，把垫片放到最前（幂等）。</summary>
    public static IReadOnlyDictionary<string, string> MergeEnvironment(
        IReadOnlyDictionary<string, string>? env, string dylibPath)
    {
        var merged = env is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(env, StringComparer.Ordinal);
        var existing = merged.TryGetValue(DyldInsertLibraries, out var v) ? v : null;
        if (!string.IsNullOrEmpty(existing)
            && existing.Split(':', StringSplitOptions.RemoveEmptyEntries).Contains(dylibPath, StringComparer.Ordinal))
            return merged;
        merged[DyldInsertLibraries] = string.IsNullOrWhiteSpace(existing) ? dylibPath : dylibPath + ":" + existing;
        return merged;
    }

    /// <summary>macOS 上 LWJGL 2 版本生效：返回合并后的环境变量；其它平台/版本原样返回。</summary>
    public static IReadOnlyDictionary<string, string>? Apply(
        string versionId, IReadOnlyDictionary<string, string>? env)
    {
        if (!OperatingSystem.IsMacOS() || !IsLwjgl2Version(versionId)) return env;
        var path = EnsureDylib();
        LauncherLog.Debug("launch", $"macOS LWJGL2 兼容垫片：{path}");
        return MergeEnvironment(env, path);
    }
}
