// 跨端声明式插件测试：清单校验、平台/版本兼容、安装包安全、状态与卸载。
using System.IO.Compression;
using System.Text;
using Starcloud.Core.Plugins.Portable;
using Xunit;

namespace Starcloud.Core.Tests;

public class PortablePluginTests
{
    private static string Manifest(
        string id = "com.example.hello",
        string version = "1.0.0",
        string platforms = """["windows","harmonyos","android"]""",
        string permissions = """["ui.panel","ui.toast","link.open","state.write"]""",
        string minLauncher = "0.1.0",
        string widgets = """
        [
          {"id":"t","type":"text","text":"hi"},
          {"id":"b","type":"button","text":"hi","action":{"type":"toast","message":"hi"}},
          {"id":"l","type":"link","text":"site","url":"https://example.com"},
          {"id":"s","type":"switch","text":"on","key":"enabled","default":false}
        ]
        """)
    {
        return $$"""
        {
          "specVersion": 1,
          "apiVersion": 1,
          "id": "{{id}}",
          "name": "Hello",
          "version": "{{version}}",
          "author": "Test",
          "platforms": {{platforms}},
          "permissions": {{permissions}},
          "minLauncherVersion": "{{minLauncher}}",
          "entries": [ { "id": "main", "type": "panel", "title": "Hello", "widgets": {{widgets}} } ]
        }
        """;
    }

    private static byte[] Zip(params (string Name, string Content)[] files)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                var entry = zip.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(content);
            }
        }
        return ms.ToArray();
    }

    private static PortablePluginStore Store(string root) =>
        new(PortableHostPlatform.Windows, new Version(0, 4, 0),
            Path.Combine(root, "plugins"), Path.Combine(root, "data"));

    [Fact]
    public void 合法清单通过校验且三端可运行()
    {
        var m = PortablePluginManifest.Parse(Manifest());
        var v = m.Validate(PortableHostPlatform.HarmonyOS, new Version(0, 4, 0));
        Assert.True(v.Ok);
        Assert.True(v.Runnable);
        Assert.Empty(v.Errors);
        Assert.Equal(4, m.Entries[0].Widgets.Count);
        Assert.Equal("toast", m.Entries[0].Widgets[1].Action!.Type);
    }

    [Theory]
    [InlineData("Bad_Id")]
    [InlineData("-bad")]
    [InlineData("9bad")]
    [InlineData("has space")]
    public void 非法id被拒绝(string id)
    {
        var m = PortablePluginManifest.Parse(Manifest(id: id));
        var v = m.Validate(PortableHostPlatform.Windows, new Version(1, 0, 0));
        Assert.Contains(v.Errors, e => e.Contains("id"));
    }

    [Fact]
    public void 版本必须是semver()
    {
        var v = PortablePluginManifest.Parse(Manifest(version: "1.0"))
            .Validate(PortableHostPlatform.Windows, new Version(1, 0, 0));
        Assert.Contains(v.Errors, e => e.Contains("semver"));
    }

    [Fact]
    public void 平台不匹配时可安装但不可运行()
    {
        var m = PortablePluginManifest.Parse(Manifest(platforms: """["harmonyos","android"]"""));
        var v = m.Validate(PortableHostPlatform.Windows, new Version(1, 0, 0));
        Assert.True(v.Ok);
        Assert.False(v.PlatformCompatible);
        Assert.False(v.Runnable);
    }

    [Fact]
    public void 启动器版本不足时不可运行()
    {
        var v = PortablePluginManifest.Parse(Manifest(minLauncher: "9.0.0"))
            .Validate(PortableHostPlatform.Windows, new Version(0, 4, 0));
        Assert.True(v.Ok);
        Assert.False(v.LauncherCompatible);
        Assert.False(v.Runnable);
    }

    [Fact]
    public void 缺少ui_panel权限是错误()
    {
        var v = PortablePluginManifest.Parse(Manifest(permissions: """["ui.toast"]"""))
            .Validate(PortableHostPlatform.Windows, new Version(1, 0, 0));
        Assert.Contains(v.Errors, e => e.Contains("ui.panel"));
    }

    [Fact]
    public void link只允许https且缺权限给警告()
    {
        var m = PortablePluginManifest.Parse(Manifest(
            permissions: """["ui.panel"]""",
            widgets: """[{"id":"l","type":"link","text":"x","url":"http://example.com"}]"""));
        var v = m.Validate(PortableHostPlatform.Windows, new Version(1, 0, 0));
        Assert.Contains(v.Errors, e => e.Contains("https"));
        Assert.Contains(v.Warnings, w => w.Contains("link.open"));
    }

    [Fact]
    public void 未知控件类型只给警告()
    {
        var m = PortablePluginManifest.Parse(Manifest(
            widgets: """[{"id":"x","type":"chart","text":"future"}]"""));
        var v = m.Validate(PortableHostPlatform.Windows, new Version(1, 0, 0));
        Assert.True(v.Ok);
        Assert.Contains(v.Warnings, w => w.Contains("chart"));
    }

    [Fact]
    public void 安装解压状态与卸载()
    {
        var root = Path.Combine(Path.GetTempPath(), "scplug-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = Store(root);
            var bytes = Zip(
                ("manifest.json", Manifest()),
                ("assets/icon.png", "png"),
                ("README.md", "hello"));
            using var stream = new MemoryStream(bytes);
            var installed = store.Install(stream, "hello.scplug");

            Assert.Equal("com.example.hello", installed.Manifest.Id);
            Assert.True(installed.Enabled);
            Assert.True(File.Exists(Path.Combine(installed.Directory, "assets", "icon.png")));
            Assert.Single(store.List());

            store.SetState(installed.Manifest.Id, "enabled", true);
            Assert.True(store.GetState(installed.Manifest.Id, "enabled", false));

            store.Uninstall(installed.Manifest.Id);
            Assert.Empty(store.List());
            Assert.False(Directory.Exists(installed.Directory));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void 路径穿越的包被拒绝()
    {
        var root = Path.Combine(Path.GetTempPath(), "scplug-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = Store(root);
            var bytes = Zip(("manifest.json", Manifest()), ("../evil.txt", "x"));
            using var stream = new MemoryStream(bytes);
            Assert.Throws<InvalidDataException>(() => store.Install(stream, "evil.scplug"));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void 唯一顶层目录布局可安装()
    {
        var root = Path.Combine(Path.GetTempPath(), "scplug-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = Store(root);
            var bytes = Zip(("hello/manifest.json", Manifest()), ("hello/assets/a.txt", "a"));
            using var stream = new MemoryStream(bytes);
            var installed = store.Install(stream, "nested.scplug");
            Assert.True(File.Exists(Path.Combine(installed.Directory, "assets", "a.txt")));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
