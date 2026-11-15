using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Starcloud.App.Services;
using Starcloud.App.ViewModels;
using Starcloud.App.Views;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.NovaSettings.Tests;

public sealed class NovaSettingsTests
{
    private sealed class CheckinHandler(string body) : HttpMessageHandler
    {
        public List<HttpMethod> Methods { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Methods.Add(request.Method);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    [Fact]
    public async Task Checkin_Client_Only_Writes_When_Explicit_And_Rejects_Malformed_Success()
    {
        var session = new StarcloudSession("test-user", "Test", "test-credential", "cloud", DateTime.Now);
        var handler = new CheckinHandler("{\"signed_today\":true,\"reward_tokens\":25,\"streak\":2,\"month_days\":3}");
        using var http = new HttpClient(handler);
        var client = new NovaSettingsCheckinClient(http);
        Assert.Empty(handler.Methods);
        Assert.True((await client.RequestAsync(session, false, TestContext.Current.CancellationToken)).SignedToday);
        Assert.Equal(HttpMethod.Get, Assert.Single(handler.Methods));
        Assert.Equal(25, (await client.RequestAsync(session, true, TestContext.Current.CancellationToken)).RewardTokens);
        Assert.Equal(HttpMethod.Post, handler.Methods[1]);
        using var invalidHttp = new HttpClient(new CheckinHandler("{}"));
        await Assert.ThrowsAsync<InvalidDataException>(() => new NovaSettingsCheckinClient(invalidHttp).RequestAsync(session, true, TestContext.Current.CancellationToken));
    }

    [AvaloniaFact]
    public async Task Probe_Is_Explicit_And_A_Late_Response_Cannot_Reopen_A_Cancelled_Editor()
    {
        var services = AppServices.Instance; services.Reset(new LauncherSettings());
        var response = new TaskCompletionSource<LlmProbeResult>();
        var calls = 0; CancellationToken requestToken = default;
        var page = new NovaPage(new ProbeOverrideNovaServices(new AppNovaFriendsServices(services))
        {
            Probe = (_, _, ct) => { calls++; requestToken = ct; return response.Task; },
        });
        var window = new Window { Content = page }; window.Show();
        try
        {
            await Task.Delay(80); Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, calls);
            page.FindControl<Button>("LlmAddOpenBtn")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            page.FindControl<TextBox>("LlmKeyBox")!.Text = "test-credential";
            Assert.Equal(0, calls);
            page.FindControl<Button>("LlmTestBtn")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, calls);
            window.Content = null; Dispatcher.UIThread.RunJobs();
            Assert.True(requestToken.IsCancellationRequested);
            response.SetResult(LlmProbeResult.Success(["late-model"]));
            await Task.Delay(30); Dispatcher.UIThread.RunJobs();
            Assert.False(page.FindControl<TextBlock>("LlmTestHint")!.IsVisible);
            Assert.False(page.FindControl<Border>("LlmAddPanel")!.IsVisible);
            Assert.Empty(page.FindControl<TextBox>("LlmKeyBox")!.Text!);
            Assert.Equal(0, services.Writes);
        }
        finally { window.Close(); }
    }

    [Fact]
    public void Profiles_Use_Core_Fallback_And_Delete_Active_Without_Reviving_Legacy_Credentials()
    {
        var settings = new LauncherSettings();
        var first = NovaSettingsData.CreateProfile("local", "localhost:11434", "", "model-a", false);
        var second = NovaSettingsData.CreateProfile("remote", "https://example.test", "test-credential", "model-b", true);
        NovaSettingsData.AddProfile(settings, first); NovaSettingsData.AddProfile(settings, second);
        Assert.Equal(first.Id, settings.ReadyLlmProfile()!.Id);
        Assert.Equal("http://localhost:11434/v1", first.BaseUrl);
        NovaSettingsData.ActivateProfile(settings, second.Id);
        Assert.Equal(second.Id, settings.ActiveLlmProfile()!.Id);
        settings.NovaLlmBaseUrl = second.BaseUrl; settings.NovaLlmApiKey = second.ApiKey; settings.NovaLlmModel = second.Model;
        NovaSettingsData.DeleteProfile(settings, second.Id);
        Assert.Equal(first.Id, settings.ActiveLlmProfile()!.Id); Assert.Empty(settings.NovaLlmApiKey!);
        NovaSettingsData.DeleteProfile(settings, first.Id);
        Assert.Null(settings.ReadyLlmProfile());
    }

    [Fact]
    public void Profile_Rows_Never_Expose_Keys_Or_Url_Credentials()
    {
        var profile = new NovaLlmProfile { Name = "test-credential", BaseUrl = "https://user:pass@example.test/v1?token=hidden#private", Model = "model", ApiKey = "test-credential" };
        var settings = new LauncherSettings { NovaLlmProfiles = [profile] };
        var row = Assert.Single(NovaSettingsData.ProfileRows(settings));
        var rendered = row.Name + row.Detail;
        Assert.DoesNotContain(profile.ApiKey, rendered); Assert.DoesNotContain("pass", rendered);
        Assert.DoesNotContain("token", rendered); Assert.DoesNotContain("private", rendered);
        Assert.True(row.IsActive);
    }

    [Theory]
    [InlineData("https://user:pass@example.test/v1")]
    [InlineData("https://example.test/v1?key=secret")]
    [InlineData("file:///tmp/service")]
    public void Endpoint_Rejects_Credentials_And_Non_Http(string endpoint) => Assert.Throws<ArgumentException>(() => NovaSettingsData.ValidateEndpoint(endpoint));

    [Fact]
    public void Quota_Is_Unknown_Without_Server_Data_And_Hidden_Outside_Cloud_Channel()
    {
        var settings = new LauncherSettings();
        var session = new StarcloudSession("test-user", "Test", "test-credential", "cloud", DateTime.Now);
        Assert.Contains("还没取到", NovaSettingsData.QuotaHint(settings, session, null));
        Assert.Contains("还没登录", NovaSettingsData.QuotaHint(settings, null, new NovaQuota(100, 10, 90, null)));
        settings.NovaGatewayEnabled = false;
        Assert.Contains("已关闭", NovaSettingsData.QuotaHint(settings, session, null));
        settings.NovaGatewayEnabled = true;
        NovaSettingsData.AddProfile(settings, NovaSettingsData.CreateProfile("local", "localhost:11434", "", "model", false));
        Assert.Contains("自己的模型", NovaSettingsData.QuotaHint(settings, session, null));
    }

    [Fact]
    public void Memory_Missing_Is_Empty_But_Corrupt_Is_Unknown()
    {
        var path = Path.Combine(Path.GetTempPath(), "nova-settings-test-" + Guid.NewGuid() + ".json");
        try
        {
            Assert.Contains("0 场", NovaSettingsData.ReadMemory(path).Stats);
            File.WriteAllText(path, "{}"); Assert.Throws<InvalidDataException>(() => NovaSettingsData.ReadMemory(path));
            File.WriteAllText(path, "invalid"); Assert.ThrowsAny<JsonException>(() => NovaSettingsData.ReadMemory(path));
            File.WriteAllText(path, "{\"moments\":[],\"reports\":[{}]}"); Assert.Throws<InvalidDataException>(() => NovaSettingsData.ReadMemory(path));
            var report = new NovaSessionReport("r", DateTime.Today, DateTime.Today.AddMinutes(20), "1.21", 3, 1, 2, null, 0);
            File.WriteAllText(path, JsonSerializer.Serialize(new { moments = Array.Empty<NovaMoment>(), reports = new[] { report } }));
            var memory = NovaSettingsData.ReadMemory(path);
            Assert.Contains("1 场", memory.Stats); Assert.Contains("1.21", memory.Report); Assert.Contains("20 分钟", memory.Report);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [AvaloniaFact]
    public async Task Page_Is_Settings_And_Opening_It_Does_Not_Write_Settings()
    {
        var services = AppServices.Instance; services.Reset(new LauncherSettings());
        var page = new NovaPage(); var window = new Window { Content = page, Width = 1280, Height = 900 };
        window.Show();
        try
        {
            await Task.Delay(80); Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, services.Writes);
            Assert.DoesNotContain(page.GetVisualDescendants(), c => c.GetType().Name == "NovaChatView");
            Assert.True(page.FindControl<StackPanel>("SettingsBody")!.IsEnabled);
            Assert.True(page.FindControl<StackPanel>("ProfileEmptyText")!.IsVisible);
            Assert.False(page.FindControl<StackPanel>("QuotaBody")!.IsVisible);
            var cards = page.FindControl<StackPanel>("SettingsBody")!.Children;
            Assert.True(cards[0].Bounds.Top < cards[1].Bounds.Top);
            Assert.True(cards[1].Bounds.Top < cards[2].Bounds.Top);
            page.FindControl<Button>("LlmAddOpenBtn")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(page.FindControl<Border>("LlmAddPanel")!.IsVisible);
            var secret = page.FindControl<TextBox>("LlmKeyBox")!; Assert.NotEqual(default(char), secret.PasswordChar);
            secret.Text = "test-credential";
            window.Content = null; Dispatcher.UIThread.RunJobs();
            Assert.Empty(secret.Text!); Assert.Equal(0, services.Writes);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Explicit_Gateway_And_Profile_Actions_Persist_Through_Shared_Service()
    {
        var services = AppServices.Instance; services.Reset(new LauncherSettings());
        var page = new NovaPage(); var window = new Window { Content = page }; window.Show();
        try
        {
            await Task.Delay(80); Dispatcher.UIThread.RunJobs();
            page.FindControl<ToggleSwitch>("GatewaySwitch")!.IsChecked = false;
            await Task.Delay(40); Dispatcher.UIThread.RunJobs();
            Assert.False(services.Settings.NovaGatewayEnabled); Assert.Equal(1, services.Writes);
            page.FindControl<Button>("LlmAddOpenBtn")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            page.FindControl<ComboBox>("LlmPresetBox")!.SelectedIndex = 7;
            page.FindControl<Button>("LlmSaveBtn")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(40); Dispatcher.UIThread.RunJobs();
            var profile = Assert.Single(services.Settings.NovaLlmProfiles);
            Assert.Equal(profile.Id, services.Settings.NovaLlmActiveId); Assert.Empty(profile.ApiKey);
            Assert.Equal(2, services.Writes); Assert.False(page.FindControl<Border>("LlmAddPanel")!.IsVisible);
        }
        finally { window.Close(); }
    }
}
