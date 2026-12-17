// 边车协议 starcloud.launch.v1 回归：真实子进程（tests/fixtures/MockSidecar）走生产 SidecarClient，
// 覆盖握手、安装运行时、计划、会话日志/退出通知、错误码与崩溃诊断尾巴。

using System.Collections.Concurrent;
using Starcloud.Core.Services.Launch;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class SidecarProtocolTests
{
    private static string MockDll => Path.Combine(AppContext.BaseDirectory, "fixtures", "MockSidecar.dll");
    private static string MockDir => Path.GetDirectoryName(MockDll)!;

    private static SidecarClient StartMock(params string[] args)
    {
        var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host
            ? host
            : "dotnet";
        var fullArgs = new List<string> { "exec", MockDll };
        fullArgs.AddRange(args);
        return SidecarClient.Start(dotnet, fullArgs, MockDir);
    }

    [Fact]
    public async Task 握手返回协议名称版本与能力()
    {
        await using var client = StartMock();

        var handshake = await client.HandshakeAsync("1.0.0");

        Assert.Equal(SidecarProtocol.Version, handshake.Protocol);
        Assert.Equal("Mock Sidecar", handshake.Name);
        Assert.Equal("1.0.0-mock", handshake.Version);
        Assert.Equal(new[] { "mock", "test" }, handshake.Capabilities);
    }

    [Fact]
    public async Task 边车声明其它协议时握手失败并带错误码()
    {
        await using var client = StartMock("--protocol", "starcloud.launch.v2");

        var ex = await Assert.ThrowsAsync<SidecarException>(() => client.HandshakeAsync("1.0.0"));

        Assert.Equal(SidecarProtocol.ErrorCodes.HandshakeFailed, ex.Code);
        Assert.Contains("不兼容", ex.Message);
        Assert.Contains("starcloud.launch.v2", ex.Message);
    }

    [Fact]
    public async Task 运行时与启动计划按协议返回()
    {
        await using var client = StartMock("--runtime", "/mock/jdk17/bin/java");
        await client.HandshakeAsync("1.0.0");

        var executable = await client.EnsureRuntimeAsync(17, "windows", "x64");
        var plan = await client.PlanAsync(new Dictionary<string, object?>
        {
            ["versionId"] = "1.20.1",
            ["gameDir"] = "/game",
        });

        Assert.Equal("/mock/jdk17/bin/java", executable);
        Assert.Equal("/game", SidecarJson.String(plan, "workingDir"));
        Assert.True(plan.TryGetProperty("command", out var command) && command.GetArrayLength() == 2);
    }

    [Fact]
    public async Task 边车不提供运行时时返回空()
    {
        await using var client = StartMock();
        await client.HandshakeAsync("1.0.0");

        Assert.Null(await client.EnsureRuntimeAsync(21, "macos", "arm64"));
    }

    [Fact]
    public async Task 启动会话后收到日志与退出通知()
    {
        await using var client = StartMock("--exit-code", "7", "--log-lines", "2", "--start-delay-ms", "50");
        await client.HandshakeAsync("1.0.0");

        var lines = new ConcurrentQueue<string>();
        var exited = new TaskCompletionSource<SidecarExitNotice>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Log += notice => lines.Enqueue(notice.Line);
        client.Exit += notice => { if (notice.SessionId is not null) exited.TrySetResult(notice); };

        var sessionId = await client.StartAsync(new Dictionary<string, object?>
        {
            ["versionId"] = "1.20.1",
            ["playerName"] = "Steve",
            ["javaExecutable"] = "/jdk/bin/java",
            ["language"] = "zh_CN",
            ["maxMemoryMb"] = 2048,
        });

        Assert.Equal("mock-session-1", sessionId);
        var exit = await exited.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("mock-session-1", exit.SessionId);
        Assert.Equal(7, exit.Code);
        Assert.Contains(lines, l => l.Contains("mock.start")
            && l.Contains("versionId=1.20.1")
            && l.Contains("playerName=Steve")
            && l.Contains("java=/jdk/bin/java")
            && l.Contains("maxMemoryMb=2048"));
        Assert.Contains(lines, l => l == "mock log 1");
        Assert.Contains(lines, l => l == "mock log 2");
    }

    [Fact]
    public async Task 启动失败返回启动失败错误码与原因()
    {
        await using var client = StartMock("--fail-start");
        await client.HandshakeAsync("1.0.0");

        var ex = await Assert.ThrowsAsync<SidecarException>(() =>
            client.StartAsync(new Dictionary<string, object?> { ["versionId"] = "1.20.1" }));

        Assert.Equal(SidecarProtocol.ErrorCodes.LaunchFailed, ex.Code);
        Assert.Contains("模拟启动失败", ex.Message);
    }

    [Fact]
    public async Task 未知方法返回方法不存在错误码()
    {
        await using var client = StartMock();

        var ex = await Assert.ThrowsAsync<SidecarException>(() => client.RequestAsync("no.such.method"));

        Assert.Equal(SidecarProtocol.ErrorCodes.MethodNotFound, ex.Code);
        Assert.Contains("no.such.method", ex.Message);
    }

    [Fact]
    public async Task 边车崩溃后请求失败并带退出码与stderr尾巴()
    {
        await using var client = StartMock("--die");

        var code = await client.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(3, code);

        var ex = await Assert.ThrowsAsync<SidecarException>(() => client.RequestAsync("handshake"));
        Assert.Contains("退出码 3", ex.Message);
        Assert.NotNull(ex.StderrTail);
        Assert.Contains("mock-sidecar fatal", ex.StderrTail);
        Assert.Contains("mock-sidecar stderr banner", ex.StderrTail);
    }
}
