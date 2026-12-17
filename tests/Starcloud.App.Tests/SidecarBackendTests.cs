// launch.sidecar 后端回归：真实插件目录 + manifest contributes.sidecar + MockSidecar 可执行进程，
// 走生产路径 SidecarRegistry.Scan → SidecarLaunchBackend → SidecarClient → SidecarSession。

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Starcloud.Core.Plugins;
using Starcloud.Core.Services;
using Starcloud.Core.Services.Launch;
using Starcloud.Stellaria.Kernel;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Stellaria.Kernel.Plugins;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class SidecarBackendTests : IDisposable
{
    private const string PluginId = "com.example.mock.sidecar";
    private const string SidecarId = "mock.sidecar";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "sc-sidecar-backend-tests", Guid.NewGuid().ToString("N"));

    public SidecarBackendTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
        GC.SuppressFinalize(this);
    }

    private static string FixtureDir => Path.Combine(AppContext.BaseDirectory, "fixtures");

    [Fact]
    public async Task 未选择边车时不可启动且给出明确错误()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("MockSidecar.exe apphost 仅在 Windows 运行。"); return; }
        StagePlugin();
        var backend = Backend(new LauncherSettings());

        Assert.False(await backend.CanLaunchAsync(Request()));
        var ex = await Assert.ThrowsAsync<SidecarException>(() => backend.LaunchAsync(Request()));
        Assert.Contains("未找到边车启动后端", ex.Message);
    }

    [Fact]
    public async Task 内置边车插件未配置时不注册启动后端()
    {
        var kernel = KernelComposition.Create(new KernelCompositionOptions
        {
            DataRoot = _root,
            Platform = "windows-x64",
            Settings = () => new LauncherSettings(),
            Log = (_, _) => { },
        });
        try
        {
            Assert.True(await kernel.ActivateAsync(BuiltinSidecarLaunchPlugin.Descriptor.Id));
            Assert.False(kernel.TryGet<IGameLaunchBackend>(out _));
        }
        finally
        {
            await kernel.StopAsync();
        }
    }

    [Fact]
    public async Task 启动成功_输出日志写入文件并回传退出码()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("MockSidecar.exe apphost 仅在 Windows 运行。"); return; }
        StagePlugin("--exit-code", "7", "--log-lines", "2", "--start-delay-ms", "500");
        var ensured = new List<int>();
        var backend = Backend(new LauncherSettings { LaunchSidecarId = SidecarId },
            ensured, javaResult: "/host/java", requiredJava: 21);

        Assert.True(await backend.CanLaunchAsync(Request()));

        var session = await backend.LaunchAsync(Request(languageOverride: "en_US", server: "mc.example.com"));
        var lines = new ConcurrentQueue<string>();
        var exitedCode = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.OutputLine += line => lines.Enqueue(line);
        session.Exited += code => exitedCode.TrySetResult(code);

        var code = await session.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(7, code);
        Assert.Equal(7, await exitedCode.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(GameSessionState.Exited, session.State);
        Assert.True(session.HasExited);
        Assert.Equal(7, session.ExitCode);
        Assert.Equal(new[] { 21 }, ensured);
        Assert.Equal("mock-session-1", session.Id);
        Assert.True(session.ProcessId > 0);

        Assert.Contains(lines, l => l.Contains("mock.start")
            && l.Contains("versionId=1.20.1")
            && l.Contains("playerName=Steve")
            && l.Contains("java=/host/java")
            && l.Contains("server=mc.example.com")
            && l.Contains("language=en_US")
            && l.Contains("maxMemoryMb=2048"));
        Assert.Contains(lines, l => l == "mock log 1");
        Assert.Contains(lines, l => l == "mock log 2");

        Assert.True(File.Exists(session.LogPath));
        var logText = File.ReadAllText(session.LogPath);
        Assert.Contains("mock.start", logText);
        Assert.Contains("mock log 2", logText);
        Assert.Contains("# 会话结束，退出码 7", logText);
    }

    [Fact]
    public async Task 边车自备运行时时不再调用宿主Java()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("MockSidecar.exe apphost 仅在 Windows 运行。"); return; }
        StagePlugin("--runtime", "/sidecar/jdk21/bin/java", "--exit-code", "0", "--log-lines", "0", "--start-delay-ms", "150");
        var ensured = new List<int>();
        var backend = Backend(new LauncherSettings { LaunchSidecarId = SidecarId },
            ensured, javaResult: "/host/java", requiredJava: 21);

        var session = await backend.LaunchAsync(Request());
        var lines = new ConcurrentQueue<string>();
        session.OutputLine += line => lines.Enqueue(line);

        var code = await session.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(0, code);
        Assert.Empty(ensured);
        Assert.Contains(lines, l => l.Contains("java=/sidecar/jdk21/bin/java"));
    }

    [Fact]
    public async Task 请求指定的Java优先于边车与宿主()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("MockSidecar.exe apphost 仅在 Windows 运行。"); return; }
        StagePlugin("--runtime", "/sidecar/java", "--exit-code", "0", "--log-lines", "0", "--start-delay-ms", "150");
        var ensured = new List<int>();
        var backend = Backend(new LauncherSettings { LaunchSidecarId = SidecarId },
            ensured, javaResult: "/host/java", requiredJava: 21);

        var session = await backend.LaunchAsync(Request(java: "/requested/java"));
        var lines = new ConcurrentQueue<string>();
        session.OutputLine += line => lines.Enqueue(line);

        await session.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Empty(ensured);
        Assert.Contains(lines, l => l.Contains("java=/requested/java"));
    }

    [Fact]
    public async Task 边车协议不兼容时抛出带错误码的异常()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("MockSidecar.exe apphost 仅在 Windows 运行。"); return; }
        StagePlugin("--protocol", "starcloud.launch.v2");
        var backend = Backend(new LauncherSettings { LaunchSidecarId = SidecarId });

        var ex = await Assert.ThrowsAsync<SidecarException>(() => backend.LaunchAsync(Request()));

        Assert.Equal(SidecarProtocol.ErrorCodes.HandshakeFailed, ex.Code);
        Assert.Contains("不兼容", ex.Message);
    }

    [Fact]
    public async Task 边车启动失败时抛出启动失败异常()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("MockSidecar.exe apphost 仅在 Windows 运行。"); return; }
        StagePlugin("--fail-start");
        var backend = Backend(new LauncherSettings { LaunchSidecarId = SidecarId });

        var ex = await Assert.ThrowsAsync<SidecarException>(() => backend.LaunchAsync(Request()));

        Assert.Equal(SidecarProtocol.ErrorCodes.LaunchFailed, ex.Code);
        Assert.Contains("模拟启动失败", ex.Message);
    }

    [Fact]
    public async Task 终止会话发送kill并清理边车进程()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("MockSidecar.exe apphost 仅在 Windows 运行。"); return; }
        StagePlugin("--start-delay-ms", "60000", "--log-lines", "0");
        var backend = Backend(new LauncherSettings { LaunchSidecarId = SidecarId });

        var session = await backend.LaunchAsync(Request());
        var exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Exited += code => exited.TrySetResult(code);

        session.Kill();

        var code = await session.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(143, code);
        Assert.Equal(143, await exited.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(session.HasExited);
        Assert.False(IsProcessAlive(session.ProcessId, TimeSpan.FromSeconds(10)));
    }

    // ── 工具 ──

    private void StagePlugin(params string[] sidecarArgs)
    {
        var dir = Path.Combine(_root, "plugins", "unpacked", PluginId);
        var bin = Path.Combine(dir, "mock");
        Directory.CreateDirectory(bin);
        foreach (var name in new[] { "MockSidecar.exe", "MockSidecar.dll", "MockSidecar.runtimeconfig.json" })
            File.Copy(Path.Combine(FixtureDir, name), Path.Combine(bin, name), overwrite: true);

        var manifest = new
        {
            id = PluginId,
            name = "模拟边车插件",
            version = "1.0.0",
            apiVersion = "2.0",
            author = "tests",
            engines = new { starcloud = ">=0.1.0" },
            permissions = new[] { "game:launch" },
            contributes = new
            {
                sidecar = new
                {
                    id = SidecarId,
                    name = "模拟边车",
                    command = "mock/MockSidecar.exe",
                    args = sidecarArgs,
                    protocol = "starcloud.launch.v1",
                },
            },
        };
        File.WriteAllText(Path.Combine(dir, "manifest.json"), JsonSerializer.Serialize(manifest));
        File.WriteAllText(Path.Combine(_root, "plugins", "plugin-state.json"),
            JsonSerializer.Serialize(new
            {
                plugins = new Dictionary<string, object>
                {
                    [PluginId] = new { enabled = true, version = "1.0.0" },
                },
            }));
    }

    private SidecarLaunchBackend Backend(
        LauncherSettings settings,
        List<int>? ensuredMajors = null,
        string javaResult = "/host/java",
        int requiredJava = 21)
    {
        var registry = SidecarRegistry.Scan(Path.Combine(_root, "plugins"));
        return new SidecarLaunchBackend(
            () => settings,
            registry,
            (major, _) => { ensuredMajors?.Add(major); return Task.FromResult(javaResult); },
            (_, _) => Task.FromResult(requiredJava),
            "1.0.0",
            logDirectory: Path.Combine(_root, "logs"));
    }

    private static LaunchRequest Request(
        string? java = null,
        string? languageOverride = null,
        string? server = null) => new(
        VersionId: "1.20.1",
        SharedDir: "/shared",
        GameDir: "/game",
        PlayerName: "Steve",
        Credentials: new LaunchCredentials("uuid-1", "token-1", "msa"),
        MinMemoryMb: 512,
        MaxMemoryMb: 2048,
        JavaExecutable: java,
        Language: "zh_CN",
        LanguageOverride: languageOverride,
        ServerAddress: server);

    private static bool IsProcessAlive(int pid, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                if (process.HasExited) return false;
            }
            catch (ArgumentException) { return false; }

            if (DateTime.UtcNow >= deadline) return true;
            Thread.Sleep(50);
        }
    }
}
