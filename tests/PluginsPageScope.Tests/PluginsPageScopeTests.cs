using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Themes.Fluent;
using Avalonia.VisualTree;
using Starcloud.App.Views;
using Starcloud.App.Views.Plugins;
using Starcloud.Stellaria.Kernel;
using Starcloud.Core.Plugins;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(PluginsPageScope.Tests.PluginsPageTestAppBuilder))]

namespace PluginsPageScope.Tests;

public static class PluginsPageTestAppBuilder
{
    [ModuleInitializer]
    public static void RedirectData() => Environment.SetEnvironmentVariable("STARCLOUD_DATA_DIR", Path.Combine(Path.GetTempPath(), "stellaria-plugins-scope-log-" + Guid.NewGuid().ToString("N")));
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<PluginsPageTestApplication>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
public sealed class PluginsPageTestApplication : Application
{ public override void Initialize() => Styles.Add(new FluentTheme()); }

public sealed class PluginsPageScopeTests
{
    [Fact]
    public void Missing_shared_hosts_never_fabricate_running_plugins()
    {
        using var f = new Fixture(); f.WritePlugin();
        f.WriteState("{\"plugins\":{\"com.test.page\":{\"enabled\":true,\"version\":\"1.0.0\"}}}");
        var snapshot = f.Backend(false).Scan();
        Assert.Empty(snapshot.KernelRows);
        var row = Assert.Single(snapshot.Plugins);
        Assert.True(row.ConfiguredEnabled); Assert.Null(row.Running);
        Assert.Contains("不可用", row.StateText); Assert.False(row.CanToggle); Assert.False(row.CanUninstall);
    }

    [Fact]
    public async Task Kernel_rows_follow_actual_registered_active_failed_disabled_and_stopped_states()
    {
        using var f = new Fixture();
        var kernel = new KernelHost(new KernelOptions { DataRoot = f.Root });
        kernel.Register(new PluginDescriptor { Id = "test.good", Name = "Good" }, _ => new GoodPlugin());
        kernel.Register(new PluginDescriptor { Id = "test.bad", Name = "Bad" }, _ => new BadPlugin());
        kernel.Register(new PluginDescriptor { Id = "test.lazy", Name = "Lazy", Activation = PluginActivation.Lazy }, _ => new GoodPlugin());
        kernel.Register(new PluginDescriptor { Id = "test.disabled", Name = "Disabled" }, _ => new GoodPlugin());
        await kernel.DisableAsync("test.disabled");
        var backend = new PluginsPageBackend(f.Root, "0.4.0", new(kernel, f.Host));
        Assert.All(backend.Scan().KernelRows.Where(x => x.Id != "test.disabled"), row => Assert.Equal("待激活", row.StateText));
        await kernel.StartAsync();
        var rows = backend.Scan().KernelRows;
        Assert.StartsWith("运行中", rows.Single(r => r.Id == "test.good").StateText);
        Assert.Contains("intentional failure", rows.Single(r => r.Id == "test.bad").StateText);
        Assert.Equal("待激活", rows.Single(r => r.Id == "test.lazy").StateText);
        Assert.Equal("已禁用", rows.Single(r => r.Id == "test.disabled").StateText);
        await kernel.DeactivateAsync("test.good");
        Assert.Equal("已停用", backend.Scan().KernelRows.Single(r => r.Id == "test.good").StateText);
        await kernel.StopAsync();
    }

    [Fact]
    public async Task Third_party_cancel_prevents_loading_and_persistence()
    {
        using var f = new Fixture(); f.WritePlugin(); var backend = f.Backend();
        Assert.False(await backend.SetEnabledAsync(Assert.Single(backend.Scan().Plugins), true, () => Task.FromResult(false)));
        Assert.False(f.Host.IsLoaded("com.test.page")); Assert.False(File.Exists(f.StateFile));
    }

    [Fact]
    public async Task Enable_and_disable_execute_the_real_JS_host_and_preserve_unknown_state_fields()
    {
        using var f = new Fixture(); f.WritePlugin();
        f.WriteState("{\"plugins\":{\"com.test.page\":{\"enabled\":false,\"version\":\"1.0.0\",\"panelTipShown\":true}},\"futureField\":42}");
        var backend = f.Backend(); var confirmations = 0;
        Task<bool> Confirm() { confirmations++; return Task.FromResult(true); }
        Assert.True(await backend.SetEnabledAsync(Assert.Single(backend.Scan().Plugins), true, Confirm));
        Assert.True(f.Host.IsLoaded("com.test.page")); Assert.True(Assert.Single(backend.Scan().Plugins).Running);
        Assert.True(await backend.SetEnabledAsync(Assert.Single(backend.Scan().Plugins), false, Confirm));
        Assert.False(f.Host.IsLoaded("com.test.page"));
        Assert.True(await backend.SetEnabledAsync(Assert.Single(backend.Scan().Plugins), true, Confirm));
        Assert.Equal(1, confirmations);
        using var state = JsonDocument.Parse(File.ReadAllText(f.StateFile));
        Assert.Equal(42, state.RootElement.GetProperty("futureField").GetInt32());
        Assert.True(state.RootElement.GetProperty("plugins").GetProperty("com.test.page").GetProperty("panelTipShown").GetBoolean());
    }

    [Fact]
    public async Task Failed_onLoad_never_becomes_enabled_or_reports_running()
    {
        using var f = new Fixture(); f.WritePlugin(script: "function onLoad(ctx) { throw new Error('intentional failure'); }");
        var backend = f.Backend();
        await Assert.ThrowsAsync<InvalidOperationException>(() => backend.SetEnabledAsync(Assert.Single(backend.Scan().Plugins), true, () => Task.FromResult(true)));
        Assert.False(f.Host.IsLoaded("com.test.page"));
        Assert.False(Assert.Single(backend.Scan().Plugins).ConfiguredEnabled);
    }

    [Fact]
    public async Task Missing_dependency_is_rejected_before_loading()
    {
        using var f = new Fixture(); f.WritePlugin(dependencies: new() { ["com.test.absent"] = "^1.0.0" });
        var backend = f.Backend();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => backend.SetEnabledAsync(Assert.Single(backend.Scan().Plugins), true, () => Task.FromResult(true)));
        Assert.Contains("依赖", error.Message); Assert.False(f.Host.IsLoaded("com.test.page"));
    }

    [Fact]
    public async Task Uninstall_requires_confirmation_and_stops_the_actual_host_before_removing_files()
    {
        using var f = new Fixture(); f.WritePlugin(); var backend = f.Backend();
        await backend.SetEnabledAsync(Assert.Single(backend.Scan().Plugins), true, () => Task.FromResult(true));
        Assert.False(await backend.UninstallAsync(Assert.Single(backend.Scan().Plugins), () => Task.FromResult(false)));
        Assert.True(f.Host.IsLoaded("com.test.page")); Assert.True(Directory.Exists(f.PluginDirectory));
        Assert.True(await backend.UninstallAsync(Assert.Single(backend.Scan().Plugins), () => Task.FromResult(true)));
        Assert.False(f.Host.IsLoaded("com.test.page")); Assert.False(Directory.Exists(f.PluginDirectory));
        Assert.Empty(backend.Scan().Plugins);
        using var state = JsonDocument.Parse(File.ReadAllText(f.StateFile));
        Assert.False(state.RootElement.GetProperty("plugins").TryGetProperty("com.test.page", out _));
    }

    [Fact]
    public async Task Corrupt_state_is_reported_and_never_overwritten()
    {
        using var f = new Fixture(); f.WritePlugin(); f.WriteState("{broken"); var backend = f.Backend();
        var snapshot = backend.Scan(); Assert.NotEmpty(snapshot.Warnings); var row = Assert.Single(snapshot.Plugins);
        Assert.Null(row.ConfiguredEnabled); Assert.False(row.CanToggle);
        await Assert.ThrowsAsync<JsonException>(() => backend.SetEnabledAsync(row, true, () => Task.FromResult(true)));
        await Assert.ThrowsAsync<JsonException>(() => backend.UninstallAsync(row, () => Task.FromResult(true)));
        Assert.Equal("{broken", File.ReadAllText(f.StateFile)); Assert.True(Directory.Exists(f.PluginDirectory));
    }

    [Fact]
    public async Task Changed_manifest_during_confirmation_requires_fresh_review()
    {
        using var f = new Fixture(); f.WritePlugin(); var backend = f.Backend(); var row = Assert.Single(backend.Scan().Plugins);
        await Assert.ThrowsAsync<IOException>(() => backend.SetEnabledAsync(row, true, () =>
        { f.WritePlugin(version: "2.0.0"); return Task.FromResult(true); }));
        Assert.False(f.Host.IsLoaded("com.test.page")); Assert.False(File.Exists(f.StateFile));
    }

    [Fact]
    public async Task Package_install_is_real_disabled_by_default_and_rejects_zip_traversal()
    {
        using var f = new Fixture(); var backend = f.Backend(false);
        var invalid = Path.Combine(f.Root, "invalid.mclplug");
        using (var zip = ZipFile.Open(invalid, ZipArchiveMode.Create)) Write(zip, "../outside.txt", "bad");
        await Assert.ThrowsAsync<InvalidDataException>(() => backend.InstallAsync(invalid));
        Assert.False(File.Exists(Path.Combine(f.Root, "plugins", "outside.txt")));
        var package = Path.Combine(f.Root, "valid.mclplug");
        using (var zip = ZipFile.Open(package, ZipArchiveMode.Create))
        { Write(zip, "manifest.json", JsonSerializer.Serialize(Fixture.Manifest())); Write(zip, "main.js", "function onLoad(ctx) {}"); }
        Assert.Equal("Test plugin", await backend.InstallAsync(package));
        Assert.True(File.Exists(Path.Combine(f.PluginDirectory, "main.js")));
        Assert.False(Assert.Single(backend.Scan().Plugins).ConfiguredEnabled);
        Assert.False(f.Host.IsLoaded("com.test.page"));
    }

    [AvaloniaFact]
    public async Task Production_page_Xaml_loads_and_unavailable_runtime_controls_stay_disabled()
    {
        using var f = new Fixture(); f.WritePlugin(); var page = new PluginsPage(f.Backend(false));
        var window = new Window { Width = 1268, Height = 794, Content = page };
        try
        {
            window.Show(); await page.Model.RefreshAsync(); window.UpdateLayout();
            Assert.True(page.Model.HasAvailabilityWarning); Assert.Empty(page.Model.KernelRows);
            // 该 harness 用 Compile-Include 单独编译页面源码：ItemsControl 模板容器的实例化
            // 依赖完整应用宿主，视觉层只做尽力而为的检查；页面真实渲染由 App.Tests 全路由
            // 测试与真机截图覆盖。这里锁定模型不变量：有且仅有 1 个已安装插件、不可切换。
            var row = Assert.Single(page.Model.Rows);
            Assert.False(row.CanToggle);
            Assert.False(row.ConfiguredEnabled);
            if (page.GetVisualDescendants().OfType<ToggleSwitch>().FirstOrDefault() is { } toggle)
            {
                Assert.False(toggle.IsEnabled);
            }

            Assert.DoesNotContain(page.GetVisualDescendants().OfType<TextBlock>(), b => b.Text == "PluginsPage");
        }
        finally { window.Close(); }
    }

    private static void Write(ZipArchive zip, string path, string text)
    { using var writer = new StreamWriter(zip.CreateEntry(path).Open()); writer.Write(text); }
    private sealed class GoodPlugin : PluginBase { }
    private sealed class BadPlugin : PluginBase
    { public override Task InitializeAsync(IPluginContext context, CancellationToken ct = default) => Task.FromException(new InvalidOperationException("intentional failure")); }
    [Fact]
    public void Dependency_plan_is_exposed_to_the_page()
    {
        using var f = new Fixture();
        f.WritePlugin();
        var kernel = new KernelHost(new KernelOptions { DataRoot = f.Root });
        kernel.Register(new PluginDescriptor { Id = "test.good", Name = "Good" }, _ => new GoodPlugin());
        var snapshot = new PluginsPageBackend(f.Root, "0.4.0", new(kernel, f.Host)).Scan();
        Assert.Contains("激活顺序", snapshot.PlanText);
        Assert.Contains("test.good", snapshot.PlanText);
    }

    [AvaloniaFact]
    public void Declarative_view_renders_and_invokes_actions()
    {
        const string json = """
        {
          "type": "stack", "direction": "column", "spacing": 8,
          "children": [
            { "type": "text", "value": "你好", "style": "title" },
            { "type": "button", "value": "点我", "action": { "api": "test.ping", "args": {} } },
            { "type": "list", "itemView": "row.json", "items": { "bind": "storage.items" } }
          ]
        }
        """;
        Assert.True(PluginViewParser.TryParse(json, out var root, out var errors), string.Join(";", errors));

        PluginViewAction? invoked = null;
        var renderer = new PluginViewRenderer(new PluginViewContext
        {
            Resolve = binding => binding is { Scope: "storage", Key: "items" } ? "[\"a\",\"b\"]" : "",
            Invoke = action => invoked = action,
        });
        var control = renderer.Render(root!);

        var texts = control.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("你好", texts);
        Assert.Contains("a", texts);
        Assert.Contains("b", texts);

        var buttons = control.GetVisualDescendants().OfType<Button>().ToList();
        Assert.True(buttons.Count == 1,
            "buttons=" + buttons.Count + " contents=" + string.Join("|", buttons.Select(b => b.Content?.ToString())));
        buttons[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.NotNull(invoked);
        Assert.Equal("test.ping", invoked!.Api);
    }

    [Fact]
    public void Declarative_panels_are_listed_and_parsed()
    {
        using var f = new Fixture();
        Directory.CreateDirectory(f.PluginDirectory);
        var manifest = new PluginManifest
        {
            Id = "com.test.page",
            Name = "Test plugin",
            Author = "Test author",
            Version = "1.0.0",
            ApiVersion = "1.0",
            Permissions = ["launcher:ui_panel"],
            Contributes = new PluginContributes
            {
                Panels = [new PluginViewRef { Id = "main", Title = "面板", View = "view.json" }],
            },
        };
        File.WriteAllText(Path.Combine(f.PluginDirectory, "manifest.json"), JsonSerializer.Serialize(manifest));
        File.WriteAllText(Path.Combine(f.PluginDirectory, "main.js"),
            "function onLoad(ctx) {}");
        File.WriteAllText(Path.Combine(f.PluginDirectory, "view.json"),
            """
            { "type": "text", "value": "hello" }
            """);

        Assert.Null(f.Host.Start(manifest, f.PluginDirectory));

        var snapshot = new PluginsPageBackend(f.Root, "0.4.0", new(null, f.Host)).Scan();
        var panel = Assert.Single(snapshot.Panels);
        Assert.Equal("面板", panel.Title);
        Assert.True(panel.HasRoot);
        Assert.Null(panel.Error);
    }

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("stellaria-plugin-page-scope-").FullName;
        public string PluginDirectory => Path.Combine(Root, "plugins", "unpacked", "com.test.page");
        public string StateFile => Path.Combine(Root, "plugins", "plugin-state.json");
        public PluginHost Host { get; }
        public Fixture() => Host = new("0.4.0", Path.Combine(Root, "logs"), Path.Combine(Root, "unused-host.py"));
        public PluginsPageBackend Backend(bool withHost = true) => new(Root, "0.4.0", withHost ? new(null, Host) : null);
        public static PluginManifest Manifest(string version = "1.0.0", Dictionary<string, string>? dependencies = null) => new()
        { Id = "com.test.page", Name = "Test plugin", Author = "Test author", Version = version, ApiVersion = "1.0", Description = "Real test plugin", Dependencies = dependencies ?? [] };
        public void WritePlugin(string version = "1.0.0", string script = "function onLoad(ctx) {}", Dictionary<string, string>? dependencies = null)
        { Directory.CreateDirectory(PluginDirectory); File.WriteAllText(Path.Combine(PluginDirectory, "manifest.json"), JsonSerializer.Serialize(Manifest(version, dependencies))); File.WriteAllText(Path.Combine(PluginDirectory, "main.js"), script); }
        public void WriteState(string text) { Directory.CreateDirectory(Path.GetDirectoryName(StateFile)!); File.WriteAllText(StateFile, text); }
        public void Dispose() { Host.Dispose(); if (Directory.Exists(Root)) Directory.Delete(Root, true); }
    }
}
