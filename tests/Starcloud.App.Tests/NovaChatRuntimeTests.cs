using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Starcloud.App.Services;
using Starcloud.App.ViewModels;
using Starcloud.App.Views;
using Starcloud.App.Views.Controls;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.App.Tests;

[CollectionDefinition("Nova chat", DisableParallelization = true)]
public sealed class NovaChatCollection;

[Collection("Nova chat")]
public class NovaChatRuntimeTests
{
    [AvaloniaFact]
    public async Task Real_Sse_Deltas_Use_Configured_Profile_And_Previous_History_Without_Duplicating_Input()
    {
        await using var first = new NovaLoopbackServer(async (_, stream, _, ct) =>
        {
            await NovaLoopbackServer.Header(stream, 200, "text/event-stream", ct);
            await NovaLoopbackServer.Delta(stream, "前半", ct);
            await NovaLoopbackServer.Delta(stream, "后半", ct);
            await NovaLoopbackServer.Done(stream, ct);
        });
        await using var second = NovaLoopbackServer.Text("第二个模型回复");
        var (runtime, settings, _) = Fixture(first.BaseUrl);
        var updates = new List<string>();
        var onUi = true;
        runtime.MessageUpdated += message => { updates.Add(message.Content); onUi &= Dispatcher.UIThread.CheckAccess(); };
        runtime.PropertyChanged += (_, _) => onUi &= Dispatcher.UIThread.CheckAccess();
        Assert.True(await runtime.SendAsync("第一轮问题"));
        Assert.Contains("前半", updates);
        Assert.Equal("前半后半", runtime.Messages[1].Content);
        Assert.False(runtime.Messages[1].IsPending);
        Assert.True(onUi);
        var firstBody = JsonDocument.Parse(Assert.Single(first.Bodies));
        Assert.Equal("nova-loopback", firstBody.RootElement.GetProperty("model").GetString());
        Assert.True(firstBody.RootElement.GetProperty("stream").GetBoolean());
        Assert.Single(firstBody.RootElement.GetProperty("messages").EnumerateArray().Where(m => m.GetProperty("role").GetString() == "user"));
        Assert.All(firstBody.RootElement.GetProperty("tools").EnumerateArray(), tool =>
            Assert.DoesNotContain(tool.GetProperty("function").GetProperty("name").GetString(), new[] { "install_content", "set_settings", "computer_click" }));
        settings.NovaLlmProfiles.Add(new NovaLlmProfile { Id = "second", BaseUrl = second.BaseUrl, Model = "changed-model", ApiKey = "" });
        settings.NovaLlmActiveId = "second";
        Assert.True(await runtime.SendAsync("第二轮问题"));
        using var next = JsonDocument.Parse(Assert.Single(second.Bodies));
        Assert.Equal("changed-model", next.RootElement.GetProperty("model").GetString());
        Assert.Equal(new[] { "第一轮问题", "前半后半", "第二轮问题" }, next.RootElement.GetProperty("messages")
            .EnumerateArray().Where(m => m.GetProperty("role").GetString() != "system")
            .Select(m => m.GetProperty("content").GetString()).ToArray());
        Assert.Equal(4, runtime.Messages.Count);
        Assert.False(runtime.IsBusy);
    }

    [AvaloniaFact]
    public async Task Cancel_Stops_The_Real_Request_Preserves_Partial_Text_And_Releases_The_Busy_Gate()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new NovaLoopbackServer(async (number, stream, _, ct) =>
        {
            await NovaLoopbackServer.Header(stream, 200, "text/event-stream", ct);
            await NovaLoopbackServer.Delta(stream, number == 1 ? "已到达的内容" : "继续回复", ct);
            if (number == 1) await release.Task.WaitAsync(ct);
            await NovaLoopbackServer.Done(stream, ct);
        });
        var (runtime, _, _) = Fixture(server.BaseUrl);
        var delta = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        runtime.MessageUpdated += message => { if (message.Content == "已到达的内容") delta.TrySetResult(); };
        var sending = runtime.SendAsync("待取消的问题");
        await delta.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(runtime.IsBusy);
        Assert.False(await runtime.SendAsync("并发输入"));
        Assert.Equal(2, runtime.Messages.Count);
        runtime.CancelCurrent();
        await sending.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(runtime.IsBusy);
        Assert.Equal("已到达的内容", runtime.Messages[1].Content);
        Assert.Contains("已停止", runtime.Messages[1].Notice);
        Assert.False(runtime.Messages[1].IsPending);
        release.TrySetResult();
        Assert.True(await runtime.SendAsync("继续提问"));
        Assert.Equal("继续回复", runtime.Messages[3].Content);
        using var body = JsonDocument.Parse(server.Bodies.Last());
        var turns = body.RootElement.GetProperty("messages").EnumerateArray().ToArray();
        Assert.DoesNotContain(turns, m => m.GetProperty("content").GetString() == "已到达的内容");
        Assert.Single(turns.Where(m => m.GetProperty("role").GetString() == "user"));
    }

    [AvaloniaFact]
    public async Task Provider_401_Is_Displayed_And_A_Subsequent_Request_Can_Succeed()
    {
        await using var server = new NovaLoopbackServer(async (_, stream, body, ct) =>
        {
            if (body.Contains("重试请求", StringComparison.Ordinal))
            {
                await NovaLoopbackServer.Header(stream, 200, "text/event-stream", ct);
                await NovaLoopbackServer.Delta(stream, "连接已恢复", ct);
                await NovaLoopbackServer.Done(stream, ct);
            }
            else
            {
                await NovaLoopbackServer.Header(stream, 401, "application/json", ct);
                await stream.WriteAsync(Encoding.UTF8.GetBytes("{\"error\":{\"message\":\"invalid_api_key\"}}"), ct);
            }
        });
        var (runtime, _, _) = Fixture(server.BaseUrl);
        await runtime.SendAsync("测试模型连接");
        Assert.Contains("401", runtime.Messages[1].Content);
        Assert.False(runtime.IsBusy);
        Assert.False(runtime.Messages[1].IsPending);
        await runtime.SendAsync("重试请求");
        Assert.Equal("连接已恢复", runtime.Messages[3].Content);
    }

    [AvaloniaFact]
    public async Task Core_Local_Plan_Does_Not_Write_Before_Confirmation_And_Uses_Original_Audit_Log()
    {
        var (runtime, settings, log) = Fixture(null);
        settings.DefaultMaxMemoryMb = 1234;
        settings.VersionIsolated = false;
        var file = LauncherPaths.SettingsFile;
        var before = File.Exists(file) ? await File.ReadAllBytesAsync(file) : null;
        try
        {
            await runtime.SendAsync("优化配置");
            var cancelled = Assert.Single(runtime.Messages.Where(m => m.HasPlan));
            Assert.True(cancelled.CanConfirm);
            Assert.Equal(1234, settings.DefaultMaxMemoryMb);
            Assert.False(settings.VersionIsolated);
            Assert.Equal(before, File.Exists(file) ? await File.ReadAllBytesAsync(file) : null);
            runtime.CancelPlan(cancelled);
            Assert.Equal("cancelled", cancelled.PlanState);
            await runtime.ConfirmPlanAsync(cancelled);
            Assert.False(settings.VersionIsolated);
            Assert.Contains(log.Entries, e => e.Id == cancelled.Plan!.Id && e.State == "已取消");
            await runtime.SendAsync("优化配置");
            var confirmed = runtime.Messages.Last(m => m.HasPlan);
            await Task.WhenAll(runtime.ConfirmPlanAsync(confirmed), runtime.ConfirmPlanAsync(confirmed));
            Assert.Equal("done", confirmed.PlanState);
            Assert.True(settings.VersionIsolated);
            Assert.Equal(512, settings.DefaultMinMemoryMb);
            Assert.NotEmpty(confirmed.ResultText);
            Assert.Single(log.Entries.Where(e => e.Id == confirmed.Plan!.Id && e.State == "已确认执行"));
        }
        finally
        {
            if (before is not null) await File.WriteAllBytesAsync(file, before);
            else if (File.Exists(file)) File.Delete(file);
        }
    }

    [AvaloniaFact]
    public async Task Foreign_And_Stale_Plans_Cannot_Execute()
    {
        var (runtime, settings, _) = Fixture(null);
        var executed = false;
        var foreign = new NovaChatMessageViewModel("assistant", "", new NovaPlan("foreign", "foreign", [],
            _ => { executed = true; return Task.FromResult("should not execute"); }));
        await runtime.ConfirmPlanAsync(foreign);
        Assert.False(executed);
        await runtime.SendAsync("优化配置");
        var pending = runtime.Messages.Last(m => m.HasPlan);
        settings.LastVersion = "changed-instance";
        await runtime.ConfirmPlanAsync(pending);
        Assert.Equal("expired", pending.PlanState);
        Assert.False(runtime.IsBusy);
    }

    [AvaloniaFact]
    public async Task Avalonia_Views_Share_Messages_Render_Markdown_And_Unsubscribe_When_Detached()
    {
        await using var server = NovaLoopbackServer.Text("**流式回复**");
        var (runtime, _, _) = Fixture(server.BaseUrl);
        var first = new NovaChatView(runtime);
        var second = new NovaChatView(runtime);
        var panel = new StackPanel { Children = { first, second } };
        var window = new Window { Width = 900, Height = 700, Content = panel };
        try
        {
            window.Show();
            await runtime.SendAsync("显示回复");
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Assert.Same(first.FindControl<ItemsControl>("ChatList")!.ItemsSource, second.FindControl<ItemsControl>("ChatList")!.ItemsSource);
            Assert.Same(runtime.Messages, first.FindControl<ItemsControl>("ChatList")!.ItemsSource);
            Assert.Contains(first.GetVisualDescendants().OfType<SelectableTextBlock>(), t =>
                t.Inlines?.OfType<Run>().Any(r => r.Text == "流式回复" && r.FontWeight == FontWeight.Bold) == true);
            runtime.RequestInput("已注入输入"); Dispatcher.UIThread.RunJobs();
            Assert.Equal("已注入输入", first.FindControl<TextBox>("InputBox")!.Text);
            window.Content = null; Dispatcher.UIThread.RunJobs();
            runtime.RequestInput("卸载后输入"); Dispatcher.UIThread.RunJobs();
            Assert.Equal("已注入输入", first.FindControl<TextBox>("InputBox")!.Text);
            window.Content = panel; Dispatcher.UIThread.RunJobs();
            runtime.RequestInput("重新挂载输入"); Dispatcher.UIThread.RunJobs();
            Assert.Equal("重新挂载输入", first.FindControl<TextBox>("InputBox")!.Text);
        }
        finally { window.Close(); }
        Assert.Same(new NovaChatView().Runtime, new NovaChatView().Runtime);
        var page = new NovaPage();
        Assert.Empty(page.GetLogicalDescendants().OfType<NovaChatView>());
        Assert.NotNull(page.FindControl<StackPanel>("SettingsBody"));
        Assert.NotNull(page.FindControl<Button>("QuotaRefreshBtn"));
    }

    [AvaloniaFact]
    public void Markdown_Uses_Core_Tokens_And_Selector_Uses_Avalonia_DataTemplates()
    {
        var target = new SelectableTextBlock();
        NovaMarkdown.SetText(target, "# 标题\n\n**粗体** 与 ~普通~\n\n- 列表\n\n> 引用\n\n[链接](https://example.com)");
        var runs = target.Inlines!.OfType<Run>().ToArray();
        Assert.Contains(runs, r => r.Text == "标题" && r.FontWeight == FontWeight.Bold);
        Assert.Contains(runs, r => r.Text == "粗体" && r.FontWeight == FontWeight.Bold);
        Assert.Contains(runs, r => r.Text!.Contains("https://example.com"));
        Assert.DoesNotContain(runs, r => r.Text!.Contains("**"));
        var selector = new ChatMessageTemplateSelector
        {
            MineTemplate = new FuncDataTemplate<NovaChatMessageViewModel>((_, _) => new TextBlock { Text = "mine" }),
            TheirsTemplate = new FuncDataTemplate<NovaChatMessageViewModel>((_, _) => new TextBlock { Text = "theirs" }),
        };
        Assert.True(selector.Match(new NovaChatMessageViewModel("user", "x")));
        Assert.Equal("mine", Assert.IsType<TextBlock>(selector.Build(new NovaChatMessageViewModel("user", "x"))).Text);
        Assert.Equal("theirs", Assert.IsType<TextBlock>(selector.Build(new NovaChatMessageViewModel("assistant", "x"))).Text);
    }

    private static (NovaRuntime Runtime, LauncherSettings Settings, NovaActionLog Log) Fixture(string? url)
    {
        var settings = new LauncherSettings
        {
            DotMinecraft = Path.Combine(TestAppBuilder.TestRoot, "nova", Guid.NewGuid().ToString("N")),
            NovaGatewayEnabled = false,
        };
        if (url is not null) settings.NovaLlmProfiles.Add(new NovaLlmProfile { BaseUrl = url, Model = "nova-loopback", ApiKey = "" });
        var download = new DownloadService(() => settings);
        var cache = new ResourceCacheService(() => settings);
        var manifest = new ManifestService(download, cache);
        var installer = new InstallerService(download);
        var mods = new ModrinthService(download, cache);
        var java = new JavaService(download);
        var launcher = new GameLauncher(installer, java);
        var log = new NovaActionLog();
        var permissions = new NovaPermissionStore();
        var tools = new NovaToolRegistry(new NovaToolContext
        {
            Manifest = manifest, Installer = installer, Mods = mods, Settings = () => settings,
            Library = new ContentLibraryService(download, mods, manifest, () => settings), Permissions = permissions,
        }, readOnlyOnly: true);
        var nova = new NovaService(mods, new GameDiagnosticsService(installer, manifest), new ModConflictService(),
            permissions, log, new NovaMomentsService(), new NovaInviteService(installer, manifest, java, launcher, download),
            new SaveService(), tools, gateway: new NovaLlmGateway(() => settings));
        return (new NovaRuntime(nova, () => settings, log), settings, log);
    }

    private sealed class NovaLoopbackServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        public ConcurrentQueue<string> Bodies { get; } = new();
        public string BaseUrl { get; }
        public NovaLoopbackServer(Func<int, Stream, string, CancellationToken, Task> reply)
        {
            _listener.Start();
            BaseUrl = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/v1";
            _loop = Task.Run(async () =>
            {
                try
                {
                    while (!_stop.IsCancellationRequested)
                    {
                        using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                        await using var stream = client.GetStream();
                        var bytes = new List<byte>();
                        var single = new byte[1];
                        while (bytes.Count < 32768)
                        {
                            if (await stream.ReadAsync(single, _stop.Token) == 0) throw new IOException("Incomplete request");
                            bytes.Add(single[0]);
                            if (bytes.Count >= 4 && bytes[^4] == 13 && bytes[^3] == 10 && bytes[^2] == 13 && bytes[^1] == 10) break;
                        }
                        var headers = Encoding.ASCII.GetString(bytes.ToArray());
                        var length = int.Parse(headers.Split("\r\n").Single(h => h.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)).Split(':')[1].Trim());
                        var body = new byte[length];
                        await stream.ReadExactlyAsync(body, _stop.Token);
                        var text = Encoding.UTF8.GetString(body);
                        Bodies.Enqueue(text);
                        try { await reply(Bodies.Count, stream, text, _stop.Token); }
                        catch (IOException) { /* A cancelled request closes its socket. */ }
                    }
                }
                catch (OperationCanceledException) { }
                catch (SocketException) when (_stop.IsCancellationRequested) { }
            });
        }
        public static NovaLoopbackServer Text(string text) => new(async (_, stream, _, ct) =>
        { await Header(stream, 200, "text/event-stream", ct); await Delta(stream, text, ct); await Done(stream, ct); });
        public static async Task Header(Stream stream, int status, string type, CancellationToken ct)
        { await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} Result\r\nContent-Type: {type}\r\nConnection: close\r\n\r\n"), ct); }
        public static async Task Delta(Stream stream, string text, CancellationToken ct)
        {
            var data = JsonSerializer.Serialize(new { choices = new[] { new { delta = new { content = text } } } });
            await stream.WriteAsync(Encoding.UTF8.GetBytes("data: " + data + "\n\n"), ct);
            await stream.FlushAsync(ct);
        }
        public static async Task Done(Stream stream, CancellationToken ct)
        { await stream.WriteAsync(Encoding.UTF8.GetBytes("data: [DONE]\n\n"), ct); await stream.FlushAsync(ct); }
        public async ValueTask DisposeAsync()
        { await _stop.CancelAsync(); _listener.Stop(); await _loop.WaitAsync(TimeSpan.FromSeconds(5)); _stop.Dispose(); }
    }
}

