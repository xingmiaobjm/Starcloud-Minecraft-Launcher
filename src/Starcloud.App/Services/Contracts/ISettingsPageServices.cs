using Starcloud.Core.Services;

namespace Starcloud.App.Services.Contracts;

/// <summary>设置页/版本详情需要的 Java 运行时枚举；页面不直接持有 JavaService。</summary>
public interface IJavaRuntimeService
{
    Task<IReadOnlyList<JavaRuntime>> ListRuntimesAsync(CancellationToken ct = default,
        string? officialRuntimeDir = null);
}

/// <summary>设置写入后的副作用（日志级别、下载代理）；页面不直接操作具体下载服务。</summary>
public interface ISettingsEffects
{
    void Apply(LauncherSettings settings, bool proxy);
}
