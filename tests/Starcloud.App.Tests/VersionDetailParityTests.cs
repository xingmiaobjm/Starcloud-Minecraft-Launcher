using System.IO.Compression;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Starcloud.App.Services;
using Starcloud.App.ViewModels;
using Starcloud.App.Views;
using Starcloud.Core.Services;
using global::Stellaria.Controls.Controls;
using Xunit;

namespace Starcloud.App.Tests;

[CollectionDefinition("Version detail", DisableParallelization = true)]
public sealed class VersionDetailCollection;

[Collection("Version detail")]
public sealed class VersionDetailParityTests
{
    [AvaloniaFact]
    public async Task Construction_and_section_navigation_are_safe_before_open()
    {
        var page = new VersionDetailPage();
        var navigation = page.FindControl<ListBox>("NavList")!;
        Assert.Contains("category-nav", navigation.Classes);
        Assert.Equal(5, navigation.ItemCount);
        Assert.Null(page.FindControl<Button>("SaveButton"));
        Assert.False(page.FindControl<Button>("VerifyButton")!.IsEnabled);
        Assert.False(page.FindControl<Button>("ChangeIconButton")!.IsEnabled);
        var names = new[] { "SecOverview", "SecContent", "SecSettings", "SecArgs", "SecBackup" };
        for (var i = 0; i < names.Length; i++)
        {
            navigation.SelectedIndex = i;
            await WaitForSectionTransitionAsync(page, names);
            for (var j = 0; j < names.Length; j++) Assert.Equal(i == j, page.FindControl<StackPanel>(names[j])!.IsVisible);
        }
        Assert.Equal(32, page.FindControl<TextBlock>("VersionTitle")!.FontSize);
    }

    /// <summary>分区切换带过场：等旧分区退场完成后再断言可见性，不做“快速点击”式断言。</summary>
    private static async Task WaitForSectionTransitionAsync(VersionDetailPage page, string[] names)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (names.Count(name => page.FindControl<StackPanel>(name)!.IsVisible) <= 1) return;
            await Task.Delay(20);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task Production_page_saves_real_isolated_profile_and_preserves_runtime_fields()
    {
        using var fixture = new Fixture();
        await AppServices.InitializeAsync();
        var state = LauncherUi.State;
        try
        {
            var page = new VersionDetailPage();
            await page.OpenAsync(fixture.Item);
            Assert.Null(page.FindControl<Button>("SaveButton"));
            Assert.Equal(fixture.Item.VersionDirectory, page.FindControl<TextBlock>("GameRootText")!.Text);
            Assert.True(page.FindControl<Border>("IsolatedBadge")!.IsVisible);
            page.FindControl<TextBox>("CategoryInput")!.Text = "  整合包  ";
            page.FindControl<RadioButtons>("MemoryModeInput")!.SelectedIndex = 2;
            page.FindControl<Slider>("MaximumMemorySlider")!.Value = 6;
            page.FindControl<RadioButtons>("WindowModeInput")!.SelectedIndex = 2;
            page.FindControl<NumberBox>("WidthInput")!.Value = 1440;
            page.FindControl<NumberBox>("HeightInput")!.Value = 900;
            page.FindControl<TextBox>("ServerInput")!.Text = "server.example.org:25565";
            // 环境变量区已改为动态行：经添加按钮 + 行内两个 TextBox 走真实 UI 路径。
            page.FindControl<Button>("EnvironmentAddButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var envRow = page.FindControl<StackPanel>("EnvironmentPanel")!.Children.OfType<Panel>().Last();
            envRow.Children.OfType<TextBox>().First().Text = "DETAIL_TEST";
            envRow.Children.OfType<TextBox>().Last().Text = "value=with=equals";
            page.FindControl<TextBox>("GameArgumentsInput")!.Text = "--demo\n--custom";
            Assert.True(await page.SaveAsync());
            var profile = fixture.Profile();
            Assert.Equal("整合包", profile.Category);
            Assert.Equal(6144, profile.MemoryMaxMb);
            Assert.Equal(1440, profile.WindowWidth);
            Assert.Equal(900, profile.WindowHeight);
            Assert.Equal("server.example.org:25565", profile.ServerAddress);
            Assert.Equal("value=with=equals", profile.EnvVars["DETAIL_TEST"]);
            Assert.Equal(new[] { "--demo", "--custom" }, profile.ExtraGameArgs);
            Assert.True(profile.Favorite); Assert.True(profile.Pinned);
            Assert.Equal(321, profile.PlaySeconds);
            Assert.Equal("retained.png", profile.IconPath);
            Assert.Equal("版本设置已自动保存", page.FindControl<TextBlock>("StatusText")!.Text);
            var before = File.ReadAllText(fixture.Store.FilePath);
            page.FindControl<TextBox>("ServerInput")!.Text = "bad host";
            Assert.False(await page.SaveAsync());
            Assert.Equal(before, File.ReadAllText(fixture.Store.FilePath));
        }
        finally { await state.RefreshAsync(); }
    }

    [Theory]
    [InlineData("server.example.org")]
    [InlineData("server.example.org:1")]
    [InlineData("server.example.org:65535")]
    public void Server_hosts_containing_s_and_valid_ports_are_accepted(string server)
    {
        var profile = new VersionProfile();
        new VersionDetailProfileEdit { Server = server }.ApplyTo(profile);
        Assert.Equal(server, profile.ServerAddress);
    }

    [AvaloniaFact]
    public async Task Unrelated_edit_preserves_legacy_memory_and_isolation_radio_uses_original_order()
    {
        using var fixture = new Fixture();
        var profile = fixture.Profile();
        profile.MemoryMode = "manual"; profile.MemoryMinMb = 768; profile.MemoryMaxMb = 3584;
        fixture.Store.Set(fixture.Item.Id, profile); fixture.Store.Save();
        var page = new VersionDetailPage();
        try
        {
            await page.OpenAsync(fixture.Item);
            Assert.Equal(2, page.FindControl<RadioButtons>("IsolationInput")!.SelectedIndex);
            page.FindControl<TextBox>("NoteInput")!.Text = "only a note";
            Assert.True(await page.FlushAutoSaveAsync());
            Assert.Equal(768, fixture.Profile().MemoryMinMb);
            Assert.Equal(3584, fixture.Profile().MemoryMaxMb);
            page.FindControl<RadioButtons>("IsolationInput")!.SelectedIndex = 1;
            Assert.True(await page.FlushAutoSaveAsync());
            Assert.Equal("shared", fixture.Profile().Isolation);
            Assert.Equal(fixture.Root, page.FindControl<TextBlock>("GameRootText")!.Text);
            page.FindControl<RadioButtons>("IsolationInput")!.SelectedIndex = 0;
            Assert.True(await page.FlushAutoSaveAsync());
            Assert.Null(fixture.Profile().Isolation);
        }
        finally { page.CancelAutoSave(); }
    }

    [Theory]
    [InlineData("bad host")]
    [InlineData("bad\thost")]
    [InlineData("server.example.org:0")]
    [InlineData("server.example.org:65536")]
    [InlineData("server.example.org:abc")]
    [InlineData("https://server.example.org")]
    [InlineData("server\\host")]
    public void Invalid_server_cannot_partially_modify_profile(string server)
    {
        var profile = new VersionProfile { Category = "keep" };
        Assert.Throws<InvalidOperationException>(() => new VersionDetailProfileEdit { Category = "changed", Server = server }.ApplyTo(profile));
        Assert.Equal("keep", profile.Category);
    }

    [Fact]
    public void Manual_values_round_trip_through_Core_store_and_effective_launch()
    {
        using var fixture = new Fixture();
        var profile = fixture.Profile();
        new VersionDetailProfileEdit
        {
            Isolation = "isolated", MemoryMode = "manual", MinimumMemory = 512, MaximumMemory = 6144,
            JavaMode = "manual", JavaPath = "custom-java", WindowMode = "manual", Width = 1600, Height = 900,
            Fullscreen = false, Language = "en_US", Server = "server.example.org", EnvironmentVariables = "TEST=local=a",
            PreCommand = "echo before", PostCommand = "echo after", JvmArguments = "-Da=b\r\n\n-Xfoo", GameArguments = "--demo"
        }.ApplyTo(profile);
        fixture.Store.Set(fixture.Item.Id, profile); fixture.Store.Save();
        fixture.Settings.GlobalEnvVars["TEST"] = "global";
        var launch = InstanceLayout.Resolve(fixture.Root, fixture.Item.Id, fixture.Profile(), fixture.Settings);
        Assert.Equal(fixture.Item.VersionDirectory, launch.GameRoot);
        Assert.Equal(6144, launch.MaxMem); Assert.Equal(512, launch.MinMem);
        Assert.Equal("custom-java", launch.Java);
        Assert.Equal(1600, launch.WindowW); Assert.Equal(900, launch.WindowH); Assert.False(launch.Fullscreen);
        Assert.Equal("local=a", launch.EnvVars!["TEST"]);
        Assert.Equal("en_US", launch.LanguageOverride);
        Assert.Equal("echo before", launch.PreCmd); Assert.Equal("echo after", launch.PostCmd);
        Assert.Equal(new[] { "-Da=b", "-Xfoo" }, launch.ExtraJvmArgs);
        Assert.Single(launch.ExtraGameArgs);
        new VersionDetailProfileEdit { MemoryMode = "auto", JavaMode = "auto", WindowMode = "auto" }.ApplyTo(profile);
        var automatic = InstanceLayout.Resolve(fixture.Root, fixture.Item.Id, profile, fixture.Settings, (0, false));
        Assert.Null(profile.MemoryMaxMb); Assert.Null(profile.JavaPath); Assert.Null(profile.WindowWidth);
        Assert.Equal(854, automatic.WindowW); Assert.Equal(480, automatic.WindowH); Assert.Null(automatic.Java);
        Assert.Equal(2, VersionDetailProfileEdit.ModeIndex(null, true));
    }

    [Fact]
    public void Invalid_numeric_and_environment_edits_are_rejected_atomically()
    {
        var edits = new[]
        {
            new VersionDetailProfileEdit { MemoryMode = "manual", MinimumMemory = 4096, MaximumMemory = 1024 },
            new VersionDetailProfileEdit { MemoryMode = "manual", MaximumMemory = double.NaN },
            new VersionDetailProfileEdit { WindowMode = "manual", Width = 199, Height = 900 },
            new VersionDetailProfileEdit { WindowMode = "manual", Width = 800.5, Height = 600 },
            new VersionDetailProfileEdit { EnvironmentVariables = "NAME=a\nNAME=b" },
            new VersionDetailProfileEdit { EnvironmentVariables = "1NAME=a" },
            new VersionDetailProfileEdit { EnvironmentVariables = "missing-equals" }
        };
        foreach (var edit in edits)
        {
            var profile = new VersionProfile { Category = "keep", PlaySeconds = 321 };
            var before = JsonSerializer.Serialize(profile);
            Assert.Throws<InvalidOperationException>(() => (edit with { Category = "changed" }).ApplyTo(profile));
            Assert.Equal(before, JsonSerializer.Serialize(profile));
        }
    }

    [Fact]
    public void Custom_java_without_a_path_retains_original_automatic_matching_behavior()
    {
        var profile = new VersionProfile();
        new VersionDetailProfileEdit { JavaMode = "manual", JavaPath = " " }.ApplyTo(profile);
        Assert.Equal("manual", profile.JavaMode);
        Assert.Null(profile.JavaPath);
    }

    [Fact]
    public async Task Local_content_uses_Core_mod_metadata_and_conflict_scan_and_toggles_without_overwrite()
    {
        using var fixture = new Fixture();
        fixture.Mod("first.jar", "same_mod"); fixture.Mod("second.jar", "same_mod");
        var entries = VersionDetailContent.Read(fixture.Item.VersionDirectory, 0);
        Assert.Equal(2, entries.Count); Assert.All(entries, entry => Assert.Equal("Fixture Mod", entry.Name));
        var report = await new ModConflictService().ScanAsync(fixture.Item.VersionDirectory);
        Assert.Contains(report.Conflicts, conflict => conflict.Kind == "重复安装");
        var entry = entries[0];
        var disabled = VersionDetailContent.Toggle(fixture.Item, fixture.Settings, fixture.Item.VersionDirectory, 0, entry);
        Assert.False(File.Exists(entry.Path)); Assert.True(File.Exists(disabled));
        var off = VersionDetailContent.Read(fixture.Item.VersionDirectory, 0).Single(e => e.Disabled);
        File.WriteAllText(entry.Path, "collision must survive");
        Assert.Throws<IOException>(() => VersionDetailContent.Toggle(fixture.Item, fixture.Settings, fixture.Item.VersionDirectory, 0, off));
        Assert.Equal("collision must survive", File.ReadAllText(entry.Path)); Assert.True(File.Exists(disabled));
    }

    [Fact]
    public void Content_rejects_stale_files_changed_isolation_and_outside_paths()
    {
        using var fixture = new Fixture(); fixture.Mod("local.jar", "local");
        var entry = Assert.Single(VersionDetailContent.Read(fixture.Item.VersionDirectory, 0));
        Assert.Throws<InvalidOperationException>(() => VersionDetailContent.Toggle(fixture.Item, fixture.Settings, fixture.Item.VersionDirectory, 0, entry with { Path = Path.Combine(fixture.Root, "outside.jar") }));
        File.AppendAllText(entry.Path, "changed");
        Assert.Throws<IOException>(() => VersionDetailContent.Toggle(fixture.Item, fixture.Settings, fixture.Item.VersionDirectory, 0, entry));
        var profile = fixture.Profile(); profile.Isolation = "shared"; fixture.Store.Set(fixture.Item.Id, profile); fixture.Store.Save();
        Assert.Throws<InvalidOperationException>(() => VersionDetailContent.Toggle(fixture.Item, fixture.Settings, fixture.Item.VersionDirectory, 0, entry));
        Assert.True(File.Exists(entry.Path));
        Assert.Empty(VersionDetailContent.Read(fixture.Root, 0));
        Assert.Equal(Path.Combine(fixture.Root, "resourcepacks"), VersionDetailContent.DirectoryFor(fixture.Root, 1));
        Assert.Equal(Path.Combine(fixture.Root, "shaderpacks"), VersionDetailContent.DirectoryFor(fixture.Root, 2));
        Directory.CreateDirectory(Path.Combine(fixture.Item.VersionDirectory, "saves", "World"));
        Assert.False(Assert.Single(VersionDetailContent.Read(fixture.Item.VersionDirectory, 3)).CanToggle);
    }

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "stellaria-detail-parity", Guid.NewGuid().ToString("N"));
        public LauncherSettings Settings { get; } = new();
        public LocalVersionItem Item { get; }
        public InstanceSettingsStore Store { get; }
        public Fixture()
        {
            Item = new LocalVersionItem("detail-" + Guid.NewGuid().ToString("N"), Root, "fabric", "release", "1.20.1", "original", true, 0, null, true, true, null, null);
            Directory.CreateDirectory(Item.VersionDirectory);
            File.WriteAllText(Path.Combine(Item.VersionDirectory, Item.Id + ".json"), "{\"id\":\"1.20.1\",\"type\":\"release\"}");
            Store = new InstanceSettingsStore(Root);
            Store.Set(Item.Id, new VersionProfile { Isolation = "isolated", Category = "original", Favorite = true, Pinned = true, PlaySeconds = 321, IconPath = "retained.png" });
            Store.Save();
        }
        public VersionProfile Profile() => new InstanceSettingsStore(Root).Get(Item.Id);
        public void Mod(string name, string id)
        {
            var directory = Path.Combine(Item.VersionDirectory, "mods"); Directory.CreateDirectory(directory);
            using var zip = ZipFile.Open(Path.Combine(directory, name), ZipArchiveMode.Create);
            using var writer = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open());
            writer.Write(JsonSerializer.Serialize(new { schemaVersion = 1, id, name = "Fixture Mod", version = "1.0.0" }));
        }
        public void Dispose() { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
    }
}
