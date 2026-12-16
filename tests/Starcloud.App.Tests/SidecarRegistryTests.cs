// 边车登记表与清单校验回归：contributes.sidecar 的声明校验 → plugins 目录扫描 → 命令解析。

using System.Text.Json;
using Starcloud.Core.Plugins;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class SidecarRegistryTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "sc-sidecar-registry-tests", Guid.NewGuid().ToString("N"));

    public SidecarRegistryTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void 清单_sidecar声明校验权限协议与包内路径()
    {
        PluginManifest Make(
            string id = "mock.sidecar",
            string name = "测试边车",
            string command = "core/hmcl-core.jar",
            string protocol = "starcloud.launch.v1",
            string[]? permissions = null) => new()
        {
            Id = "com.example.sidecar",
            Name = "边车",
            Version = "1.0.0",
            ApiVersion = "2.0",
            Author = "tests",
            Engines = new PluginEngines { Starcloud = ">=0.1.0" },
            Permissions = permissions ?? ["game:launch"],
            Contributes = new PluginContributes
            {
                Sidecar = new PluginSidecarRef
                {
                    Id = id,
                    Name = name,
                    Command = command,
                    Protocol = protocol,
                },
            },
        };

        Assert.Empty(Make().Validate("1.0.0"));

        Assert.Contains(Make(permissions: []).Validate("1.0.0"), e => e.Contains("launcher:game_launch"));
        Assert.Contains(Make(protocol: "starcloud.launch.v2").Validate("1.0.0"), e => e.Contains("protocol"));
        Assert.Contains(Make(command: "../outside.exe").Validate("1.0.0"), e => e.Contains("command"));
        Assert.Contains(Make(id: "Bad Id").Validate("1.0.0"), e => e.Contains("sidecar.id"));
        Assert.Contains(Make(name: "").Validate("1.0.0"), e => e.Contains("name"));
    }

    [Fact]
    public void 扫描识别有效声明并解析jar启动命令()
    {
        var dir = PluginDir("unpacked", "com.example.hmcl");
        var jar = Path.Combine(dir, "core", "hmcl-core.jar");
        Directory.CreateDirectory(Path.GetDirectoryName(jar)!);
        File.WriteAllText(jar, "not-a-real-jar");
        File.WriteAllText(Path.Combine(dir, "manifest.json"), ManifestJson("com.example.hmcl",
            new
            {
                id = "hmcl",
                name = "HMCL 核心",
                command = "core/hmcl-core.jar",
                args = new[] { "-jar", "--port", "0" },
                protocol = "starcloud.launch.v1",
            }));
        SetPluginEnabled("com.example.hmcl", true);

        var registry = SidecarRegistry.Scan(Path.Combine(_root, "plugins"));

        var entry = Assert.Single(registry.Entries);
        Assert.Equal("hmcl", entry.Id);
        Assert.Equal("HMCL 核心", entry.Name);
        Assert.Equal("com.example.hmcl", entry.PluginId);
        Assert.True(entry.RequiresJava);
        Assert.Equal(jar, entry.CommandPath);
        Assert.NotNull(registry.Find("HMCL")); // id 忽略大小写

        var (executable, args) = SidecarRegistry.ResolveCommand(entry, "/jdk17/bin/java");
        Assert.Equal("/jdk17/bin/java", executable);
        // manifest 里与 jar 配套的 -jar 不重复传
        Assert.Equal(new[] { "-jar", jar, "--port", "0" }, args);
    }

    [Fact]
    public void 扫描识别非jar边车并直接执行()
    {
        var dir = PluginDir("portable", "com.example.exe");
        var exe = Path.Combine(dir, "bin", "sidecar.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.WriteAllText(exe, "stub");
        File.WriteAllText(Path.Combine(dir, "manifest.json"), ManifestJson("com.example.exe",
            new
            {
                id = "exe.sidecar",
                name = "可执行边车",
                command = "bin/sidecar.exe",
                args = new[] { "--flag" },
                protocol = "starcloud.launch.v1",
            }));

        var registry = SidecarRegistry.Scan(Path.Combine(_root, "plugins"));

        var entry = Assert.Single(registry.Entries);
        Assert.False(entry.RequiresJava);
        var (executable, args) = SidecarRegistry.ResolveCommand(entry, null);
        Assert.Equal(exe, executable);
        Assert.Equal(new[] { "--flag" }, args);
    }

    [Fact]
    public void 扫描跳过非法声明与重复id且不中断其他插件()
    {
        var okDir = PluginDir("unpacked", "com.example.ok");
        File.WriteAllText(Path.Combine(okDir, "sidecar.exe"), "stub");
        File.WriteAllText(Path.Combine(okDir, "manifest.json"), ManifestJson("com.example.ok",
            new { id = "ok", name = "正常", command = "sidecar.exe", protocol = "starcloud.launch.v1" }));
        SetPluginEnabled("com.example.ok", true);

        var badProto = PluginDir("unpacked", "com.example.badproto");
        File.WriteAllText(Path.Combine(badProto, "sidecar.exe"), "stub");
        File.WriteAllText(Path.Combine(badProto, "manifest.json"), ManifestJson("com.example.badproto",
            new { id = "badproto", name = "坏协议", command = "sidecar.exe", protocol = "starcloud.launch.v2" }));
        SetPluginEnabled("com.example.badproto", true);

        var missing = PluginDir("unpacked", "com.example.missing");
        File.WriteAllText(Path.Combine(missing, "manifest.json"), ManifestJson("com.example.missing",
            new { id = "missing", name = "缺文件", command = "nope.exe", protocol = "starcloud.launch.v1" }));
        SetPluginEnabled("com.example.missing", true);

        var escape = PluginDir("unpacked", "com.example.escape");
        File.WriteAllText(Path.Combine(_root, "plugins", "outside.exe"), "stub");
        File.WriteAllText(Path.Combine(escape, "manifest.json"), ManifestJson("com.example.escape",
            new { id = "escape", name = "越界", command = "../../outside.exe", protocol = "starcloud.launch.v1" }));
        SetPluginEnabled("com.example.escape", true);

        var dup = PluginDir("portable", "com.example.dup");
        File.WriteAllText(Path.Combine(dup, "sidecar.exe"), "stub");
        File.WriteAllText(Path.Combine(dup, "manifest.json"), ManifestJson("com.example.dup",
            new { id = "ok", name = "重复", command = "sidecar.exe", protocol = "starcloud.launch.v1" }));

        var broken = PluginDir("unpacked", "com.example.broken");
        File.WriteAllText(Path.Combine(broken, "manifest.json"), "{ not json");

        var logs = new List<string>();
        var registry = SidecarRegistry.Scan(Path.Combine(_root, "plugins"), (category, message) =>
            logs.Add($"{category}:{message}"));

        var entry = Assert.Single(registry.Entries);
        Assert.Equal("ok", entry.Id);
        Assert.Equal("com.example.ok", entry.PluginId);
        Assert.Contains(logs, l => l.Contains("badproto"));
        Assert.Contains(logs, l => l.Contains("com.example.missing"));
        Assert.Contains(logs, l => l.Contains("com.example.escape"));
        Assert.Contains(logs, l => l.Contains("重复"));
    }

    [Fact]
    public void 停用或卸载插件后不再提供边车()
    {
        var dir = PluginDir("unpacked", "com.example.disabled");
        File.WriteAllText(Path.Combine(dir, "sidecar.exe"), "stub");
        File.WriteAllText(Path.Combine(dir, "manifest.json"), ManifestJson("com.example.disabled",
            new { id = "disabled", name = "可停用边车", command = "sidecar.exe", protocol = "starcloud.launch.v1" }));

        // unpacked 插件默认停用，未在 plugin-state.json 中启用时不可用。
        Assert.Empty(SidecarRegistry.Scan(Path.Combine(_root, "plugins")).Entries);

        SetPluginEnabled("com.example.disabled", true);
        Assert.Single(SidecarRegistry.Scan(Path.Combine(_root, "plugins")).Entries);

        SetPluginEnabled("com.example.disabled", false);
        var logs = new List<string>();
        Assert.Empty(SidecarRegistry.Scan(Path.Combine(_root, "plugins"), (c, m) => logs.Add($"{c}:{m}")).Entries);
        Assert.Contains(logs, l => l.Contains("com.example.disabled") && l.Contains("已停用"));

        SetPluginEnabled("com.example.disabled", true);
        Directory.Delete(dir, recursive: true);
        Assert.Empty(SidecarRegistry.Scan(Path.Combine(_root, "plugins")).Entries);
    }

    [Fact]
    public void jar边车缺少Java时解析启动命令失败()
    {
        var dir = PluginDir("unpacked", "com.example.jar");
        var jar = Path.Combine(dir, "core.jar");
        File.WriteAllText(jar, "stub");
        var descriptor = new SidecarBackendDescriptor(
            "jar", "Jar 边车", "com.example.jar", "边车", "core.jar", [], "starcloud.launch.v1", dir, jar);

        Assert.Throws<InvalidOperationException>(() => SidecarRegistry.ResolveCommand(descriptor, null));
    }

    // ── 工具 ──

    private string PluginDir(string layer, string pluginId)
    {
        var dir = Path.Combine(_root, "plugins", layer, pluginId);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private void SetPluginEnabled(string pluginId, bool enabled)
    {
        var path = Path.Combine(_root, "plugins", "plugin-state.json");
        var plugins = new Dictionary<string, object>();
        if (File.Exists(path))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("plugins", out var existing) && existing.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in existing.EnumerateObject())
                {
                    var wasEnabled = property.Value.ValueKind == JsonValueKind.Object &&
                        property.Value.TryGetProperty("enabled", out var e) && e.ValueKind == JsonValueKind.True;
                    plugins[property.Name] = new { enabled = wasEnabled, version = "1.0.0" };
                }
            }
        }
        plugins[pluginId] = new { enabled, version = "1.0.0" };
        File.WriteAllText(path, JsonSerializer.Serialize(new { plugins }));
    }

    private static string ManifestJson(string pluginId, object sidecar) => JsonSerializer.Serialize(new
    {
        id = pluginId,
        name = "边车插件 " + pluginId,
        version = "1.0.0",
        apiVersion = "2.0",
        author = "tests",
        engines = new { starcloud = ">=0.1.0" },
        permissions = new[] { "game:launch" },
        contributes = new { sidecar },
    });
}
