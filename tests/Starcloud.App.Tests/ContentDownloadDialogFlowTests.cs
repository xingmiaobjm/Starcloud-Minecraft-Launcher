using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Starcloud.App.Services;
using Starcloud.App.ViewModels;
using Starcloud.App.Views.Dialogs;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.App.Tests;

public class ContentDownloadDialogFlowTests
{
    private static Button Button(ThemedDialog dialog, string name) => dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));

    [AvaloniaFact]
    public async Task Modal_waits_for_closure_and_returns_secondary_result()
    {
        var owner = new Window();
        var body = new TextBox { Text = "Original content" };
        var dialog = new ThemedDialog { Content = body, PrimaryButtonText = "Install", SecondaryButtonText = "Cancel", DefaultButton = DialogButton.Primary };
        try
        {
            owner.Show();
            var pending = dialog.ShowAsync(owner);
            dialog.UpdateLayout();
            Assert.False(pending.IsCompleted);
            Assert.Same(owner, dialog.Owner);
            Assert.Contains(body, dialog.GetVisualDescendants());
            Assert.True(Button(dialog, "ThemedDialogPrimaryButton").IsDefault);
            dialog.SecondaryButtonText = "Back";
            Assert.Equal("Back", Button(dialog, "ThemedDialogSecondaryButton").Content);
            Click(Button(dialog, "ThemedDialogSecondaryButton"));
            Assert.Equal(DialogResult.Secondary, await pending);
        }
        finally { dialog.Close(); owner.Close(); }
    }

    [AvaloniaFact]
    public async Task Primary_validation_can_cancel_then_accept_the_click()
    {
        var owner = new Window();
        var dialog = new ThemedDialog { PrimaryButtonText = "Accept", CloseButtonText = "Close" };
        var cancel = true;
        dialog.PrimaryButtonClick += (_, e) => e.Cancel = cancel;
        try
        {
            owner.Show();
            var pending = dialog.ShowAsync(owner);
            dialog.UpdateLayout();
            Click(Button(dialog, "ThemedDialogPrimaryButton"));
            Assert.False(pending.IsCompleted);
            dialog.IsPrimaryButtonEnabled = false;
            Assert.False(Button(dialog, "ThemedDialogPrimaryButton").IsEnabled);
            dialog.IsPrimaryButtonEnabled = true;
            cancel = false;
            Click(Button(dialog, "ThemedDialogPrimaryButton"));
            Assert.Equal(DialogResult.Primary, await pending);
        }
        finally { dialog.Close(); owner.Close(); }
    }

    [AvaloniaFact]
    public async Task Cancelled_closing_does_not_leak_a_previous_primary_result_into_title_bar_dismissal()
    {
        var dialog = new ThemedDialog { PrimaryButtonText = "Accept" };
        var preventClose = true;
        dialog.Closing += (_, e) => e.Cancel = preventClose;
        try
        {
            var pending = dialog.ShowAsync();
            dialog.CloseWithResult(DialogResult.Primary);
            Assert.False(pending.IsCompleted);
            preventClose = false;
            dialog.Close();
            Assert.Equal(DialogResult.None, await pending);
        }
        finally { preventClose = false; dialog.Close(); }
    }

    [AvaloniaFact]
    public void Project_constructor_loads_real_Xaml_and_preserves_feature_controls()
    {
        var dialog = new ContentDownloadDialog(new ModrinthHit { ProjectId = "test-project", Title = "Test project" }, "mod", "1.20.1", "fabric", "1.20.1");
        try
        {
            Assert.NotNull(dialog.FindControl<StackPanel>("DlDepsList"));
            Assert.NotNull(dialog.FindControl<StackPanel>("DlVersionList"));
            Assert.NotNull(dialog.FindControl<StackPanel>("DlVersionChips"));
            Assert.NotNull(dialog.FindControl<Panel>("DepPrompt"));
            Assert.NotNull(dialog.FindControl<Button>("DepPromptAuto"));
            Assert.Contains("1.20.1", dialog.FindControl<TextBlock>("DlTarget")!.Text);
            Assert.False(dialog.HasInstalledContent);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void Project_constructor_accepts_curseforge_source_and_rejects_mismatched_hits()
    {
        var curseHit = new ModrinthHit { ProjectId = "12345", Title = "CF project", Source = ContentSourceIds.CurseForge };
        var dialog = new ContentDownloadDialog(AppServices.Instance.ContentDownloads, AppServices.Instance.ContentDownloadHost,
            "mod", "forge", "1.20.1", "1.20.1", null, curseHit, null, ContentSourceIds.CurseForge);
        try
        {
            Assert.NotNull(dialog.FindControl<Button>("DlSourceCurseForge"));
            Assert.NotNull(dialog.FindControl<Button>("DlSourceModrinth"));
            Assert.Contains("CurseForge", dialog.FindControl<TextBox>("DlSearch")!.PlaceholderText);
        }
        finally { dialog.Close(); }

        // 来源不匹配的命中仍拒绝；未知来源直接拒绝。
        Assert.Throws<NotSupportedException>(() => new ContentDownloadDialog(AppServices.Instance.ContentDownloads,
            AppServices.Instance.ContentDownloadHost, "mod", "forge", "1.20.1", "1.20.1", null, curseHit));
        Assert.Throws<ArgumentException>(() => new ContentDownloadDialog(AppServices.Instance.ContentDownloads,
            AppServices.Instance.ContentDownloadHost, "mod", "forge", "1.20.1", "1.20.1", null, null, null, "gog"));
    }

    [Fact]
    public void Dependency_selection_honors_pins_and_rejects_wrong_loader_or_game()
    {
        ModrinthVersion Version(string id, string mc, string loader, string type, int day) => new()
        {
            Id = id, GameVersions = [mc], Loaders = [loader], VersionType = type,
            DatePublished = new DateTimeOffset(2026, 1, day, 0, 0, 0, TimeSpan.Zero), Files = [new ModrinthFile { Filename = id + ".jar" }]
        };
        var pinned = Version("pin", "1.20.1", "fabric", "release", 1);
        var newer = Version("new", "1.20.1", "fabric", "release", 2);
        var wrongLoader = Version("forge", "1.20.1", "forge", "release", 3);
        var beta = Version("beta", "1.20.1", "fabric", "beta", 4);
        ModrinthVersion[] versions = [pinned, newer, wrongLoader, beta];
        Assert.Same(pinned, ContentDownloadDialogSession.SelectDependencyVersion(versions, "pin", "1.20.1", "fabric"));
        Assert.Same(newer, ContentDownloadDialogSession.SelectDependencyVersion(versions, null, "1.20.1", "fabric"));
        Assert.Null(ContentDownloadDialogSession.SelectDependencyVersion(versions, "forge", "1.20.1", "fabric"));
        Assert.Null(ContentDownloadDialogSession.SelectDependencyVersion(versions, null, "1.21", "fabric"));
        Assert.Null(ContentDownloadDialogSession.SelectDependencyVersion(versions, null, null, "fabric"));
    }

    [Fact]
    public async Task Session_source_guards_and_defaults_are_enforced()
    {
        await AppServices.InitializeAsync();
        var session = new ContentDownloadDialogSession(AppServices.Instance, "resourcepack", "1.20.1", null, "1.20.1");
        Assert.Equal(ContentSourceIds.Modrinth, session.Source);
        Assert.Throws<ArgumentException>(() => session.Source = "gog");
        session.Source = ContentSourceIds.CurseForge;
        Assert.Equal(ContentSourceIds.CurseForge, session.Source);
        Assert.NotNull(session.Curse);
        Dispatcher.UIThread.RunJobs();
    }

    [Theory]
    [InlineData("../outside.jar")]
    [InlineData(@"..\outside.jar")]
    [InlineData(".")]
    [InlineData("")]
    public void Download_metadata_cannot_escape_the_content_directory(string filename) =>
        Assert.Throws<InvalidDataException>(() => ContentDownloadDialogSession.ValidateFile(new ModrinthFile { Filename = filename, Url = "https://cdn.modrinth.com/file.jar" }));

    [AvaloniaFact]
    public async Task Actual_download_is_hashed_adopted_and_installed_without_overwriting_existing_files()
    {
        await AppServices.InitializeAsync();
        var services = AppServices.Instance;
        var session = new ContentDownloadDialogSession(services, "resourcepack", "1.20.1", null, "1.20.1");
        var payload = Encoding.UTF8.GetBytes("Real local HTTP content fixture " + Guid.NewGuid());
        var filename = "dialog-test-" + Guid.NewGuid().ToString("N") + ".zip";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var serverStop = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            try
            {
                // Core first probes Range support, then opens another connection for the actual
                // download. Serve both (and any retries), rather than leaving the second socket idle.
                while (!serverStop.IsCancellationRequested)
                {
                    using var client = await listener.AcceptTcpClientAsync(serverStop.Token);
                    await using var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                    while (await reader.ReadLineAsync(serverStop.Token) is { Length: > 0 }) { }
                    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n"), serverStop.Token);
                    await stream.WriteAsync(payload, serverStop.Token);
                }
            }
            catch (OperationCanceledException) when (serverStop.IsCancellationRequested) { }
        });
        try
        {
        var file = new ModrinthFile { Filename = filename, Url = $"http://127.0.0.1:{port}/content", Sha1 = Convert.ToHexString(SHA1.HashData(payload)), Size = payload.Length };
        var version = new ModrinthVersion { Id = filename, ProjectId = "local-fixture", VersionNumber = "1", Files = [file] };
        var entry = await session.DownloadAsync(new ModrinthHit { ProjectId = version.ProjectId, Title = "Local fixture" }, version, file, "resourcepack", timeout.Token);
        var path = await session.InstallAsync(entry, null, timeout.Token);
        Assert.Equal(Path.Combine(session.TargetDirectory(), entry.FileName), path);
        Assert.Equal(payload, await File.ReadAllBytesAsync(path, timeout.Token));
        Assert.Single(session.InstalledPaths);
        await Assert.ThrowsAsync<IOException>(() => session.InstallAsync(entry, null, timeout.Token));
        Assert.Equal(payload, await File.ReadAllBytesAsync(path, timeout.Token));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.InstallAsync(entry, null, cancelled.Token));
        Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            serverStop.Cancel();
            await server;
        }
    }
}
