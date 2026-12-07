// 插件测试辅助：构造带 integrity.json 的 2.0 插件目录。
//
// 2.0 插件在**加载路径**就要过整包完整性校验（PluginHost.Start → PluginIntegrity.Evaluate），
// 所以测试目录里必须有与内容一致的 integrity.json，否则一律拒绝加载。

using Starcloud.Core.Plugins;

namespace Starcloud.Core.Tests;

/// <summary>测试用插件目录构造器</summary>
internal static class PluginTestPackage
{
    /// <summary>
    /// 为目录生成 integrity.json（无签名 → 第三方未验证，仍可加载）。
    /// </summary>
    /// <param name="dir">插件目录</param>
    /// <param name="id">清单 id</param>
    /// <param name="version">清单版本</param>
    public static void WriteIntegrity(string dir, string id, string version)
    {
        var integrity = PluginIntegrity.Compute(dir, id, version);
        File.WriteAllText(Path.Combine(dir, PluginIntegrity.FileName),
            System.Text.Json.JsonSerializer.Serialize(integrity, PluginIntegrity.JsonOpts));
    }

    /// <summary>
    /// 写一份 manifest.json 并同步生成 integrity.json（2.0 插件可直接加载）。
    /// </summary>
    public static void WriteManifest(string dir, PluginManifest manifest)
    {
        File.WriteAllText(Path.Combine(dir, "manifest.json"),
            System.Text.Json.JsonSerializer.Serialize(manifest, PluginManifest.JsonOpts));
        WriteIntegrity(dir, manifest.Id, manifest.Version);
    }
}
