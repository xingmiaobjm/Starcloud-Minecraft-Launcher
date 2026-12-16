// 平台能力注入点：桌面是进程/JDK，Android 是 JNI/组件包。
// 业务层只依赖这些契约；宿主在启动时注册平台实现。

namespace Starcloud.Core.Services;

public sealed record LaunchBackendRequest(
    string VersionId,
    string DotMinecraft,
    string? AccountName,
    string? AccountUuid,
    int MaxMemoryMb,
    bool VersionIsolated);

/// <summary>游戏启动后端：桌面=子进程，Android=进程内 JVM。</summary>
public interface ILaunchBackend
{
    Task<string> LaunchAsync(LaunchBackendRequest request, CancellationToken ct = default);
}

/// <summary>平台侧 Java 运行时定位（桌面=自动下载 JDK，Android=组件包 JRE）。
/// 注意与插件领域契约 <c>Starcloud.Stellaria.Kernel.Contracts.IJavaRuntimeProvider</c>（运行时下载/安装）区分。</summary>
public interface IPlatformJavaRuntimeProvider
{
    string ComponentsRoot { get; }

    /// <summary>返回 JRE 根目录（含 bin/java、lib）；不可用返回 null。</summary>
    string? ResolveJavaHome(string versionId, int? requiredMajor);

    /// <summary>组件包中的 natives 搜索目录（Android 的 .so）。</summary>
    IReadOnlyList<string> NativeDirectories(string versionId);
}

/// <summary>运行组件提供者：状态检查与目录。</summary>
public interface IComponentProvider
{
    string ComponentsRoot { get; }

    bool IsComponentDeployed(string name);

    IReadOnlyList<string> DeployedComponents { get; }
}

public static class PlatformServices
{
    public static ILaunchBackend? Launch { get; set; }
    public static IPlatformJavaRuntimeProvider? Java { get; set; }
    public static IComponentProvider? Components { get; set; }
}
