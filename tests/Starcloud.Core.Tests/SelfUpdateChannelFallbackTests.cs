// 渠道清单回落的回归：非正式版清单 404 时，验签和更新包地址必须跟着**回落后的**清单走。
//
// 真实故障（2026-11-06 启动器日志）：
//   [update] 渠道清单 latest-alpha.json 未部署（404），回落到正式版 latest.json
//   [update] 启动时检查更新失败：HttpRequestException: 404 (Not Found)
// 原因是 ManifestUrl 全局只有一个：清单回落到 latest.json，但 VerifyManifestSignatureAsync
// 和 ResolveArtifactUrl 仍在用 ManifestUrl（= latest-alpha.json），于是去取
// latest-alpha.json.sig → 404 → 整次检查失败，回落等于没发生。

using System.Net;
using System.Net.Sockets;
using System.Text;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.Core.Tests;

public class SelfUpdateChannelFallbackTests
{
    private const string ManifestJson = """
{"version":"9.9.9","notes":"测试","notes_en":null,"published_at":"2026-11-06T00:00:00Z",
 "setup":{"file":"setup.exe","sha256":"aa","size":1},
 "portable":{"file":"portable.zip","sha256":"bb","size":1}}
""";

    [Fact]
    public async Task 渠道清单404后_验签改用回落清单的sig()
    {
        using var server = new FakeManifestServer(channelExists: false);
        var saved = SelfUpdateService.ManifestBaseOverride;
        SelfUpdateService.ManifestBaseOverride = server.BaseUrl;
        try
        {
            var s = new SelfUpdateService(() =>
                new LauncherSettings { ReleaseChannel = "alpha", UpdateManifestUrl = "" });

            // 回落后的清单能取到，签名是假的 → 必须在「验签」这一步失败，
            // 而不是在「取 latest-alpha.json.sig」这一步抛 404（那正是本次修复的 bug）。
            var ex = await Assert.ThrowsAnyAsync<Exception>(() => s.FetchManifestAsync());

            Assert.True(s.LastManifestFellBackToRelease, "应记录为回落正式版");
            Assert.DoesNotContain("404", ex.Message);
            Assert.IsNotType<HttpRequestException>(ex);
        }
        finally
        {
            SelfUpdateService.ManifestBaseOverride = saved;
        }
    }

    [Fact]
    public async Task 渠道清单存在时不回落且用渠道sig()
    {
        using var server = new FakeManifestServer(channelExists: true);
        var saved = SelfUpdateService.ManifestBaseOverride;
        SelfUpdateService.ManifestBaseOverride = server.BaseUrl;
        try
        {
            var s = new SelfUpdateService(() =>
                new LauncherSettings { ReleaseChannel = "alpha", UpdateManifestUrl = "" });

            await Assert.ThrowsAnyAsync<Exception>(() => s.FetchManifestAsync());

            Assert.False(s.LastManifestFellBackToRelease);
            Assert.Contains(server.RequestedPaths, p => p.EndsWith("latest-alpha.json.sig"));
        }
        finally
        {
            SelfUpdateService.ManifestBaseOverride = saved;
        }
    }

    /// <summary>最小 HTTP 服务器：记录请求路径，按有无渠道清单返回 200/404。</summary>
    private sealed class FakeManifestServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly bool _channelExists;
        private readonly List<string> _paths = [];
        private readonly object _lock = new();

        public FakeManifestServer(bool channelExists)
        {
            _channelExists = channelExists;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUrl = $"http://127.0.0.1:{port}/downloads/";
            _ = AcceptLoopAsync();
        }

        public string BaseUrl { get; }

        public IReadOnlyList<string> RequestedPaths
        {
            get { lock (_lock) return _paths.ToList(); }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            _cts.Dispose();
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch { return; }
                _ = HandleAsync(client);
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, leaveOpen: true);
                    var requestLine = await reader.ReadLineAsync();
                    if (requestLine is null) return;
                    for (var line = await reader.ReadLineAsync();
                         !string.IsNullOrEmpty(line);
                         line = await reader.ReadLineAsync()) { }

                    var path = requestLine.Split(' ').ElementAtOrDefault(1) ?? "/";
                    lock (_lock) _paths.Add(path);

                    var (status, body, type) = Route(path);
                    var bytes = Encoding.UTF8.GetBytes(body);
                    var head = $"HTTP/1.1 {status}\r\nContent-Length: {bytes.Length}\r\n" +
                               $"Content-Type: {type}\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
                    await stream.WriteAsync(bytes);
                    await stream.FlushAsync();
                }
                catch
                {
                    // 客户端提前断开是预期行为
                }
            }
        }

        private (string Status, string Body, string Type) Route(string path)
        {
            var file = path[(path.LastIndexOf('/') + 1)..];
            if (file == "latest-alpha.json" || file == "latest-alpha.json.sig")
                return _channelExists
                    ? ("200 OK", file.EndsWith(".sig") ? "AAAA" : ManifestJson, "application/octet-stream")
                    : ("404 Not Found", "not found", "text/plain");
            if (file == "latest.json")
                return ("200 OK", ManifestJson, "application/json");
            if (file == "latest.json.sig")
                return ("200 OK", "AAAA", "application/octet-stream");
            return ("404 Not Found", "not found", "text/plain");
        }
    }
}
