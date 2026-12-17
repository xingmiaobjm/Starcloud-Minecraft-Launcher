// 内核 · 契约：Java 运行时下载/安装。
//
// **契约按能力切**：宿主只描述"给我准备一个指定主版本、指定平台的 Java 运行时"，
// 从哪下、用哪家发行版、装到哪由提供者决定。
// 内置实现是 java.temurin（Kernel/Plugins/BuiltinJavaRuntimePlugin.cs），
// 用户可在「设置 → 服务与后端」切换为第三方（如 .netplug 的 macOS JRE 插件）。

using Starcloud.Core.Services;

namespace Starcloud.Stellaria.Kernel.Contracts;

/// <summary>一次 Java 运行时准备请求。</summary>
/// <param name="MajorVersion">主版本（8/11/17/21/25…）</param>
/// <param name="Os">windows / linux / mac（Adoptium 口径）</param>
/// <param name="Arch">x64 / aarch64</param>
/// <param name="InstallRoot">安装根目录（通常是 LauncherPaths.JavaDir）</param>
/// <param name="PreferJre">是否优先安装 JRE（macOS 默认 true）</param>
public sealed record JavaRuntimeRequest(
    int MajorVersion,
    string Os,
    string Arch,
    string InstallRoot,
    bool PreferJre);

/// <summary>Java 运行时安装结果。</summary>
/// <param name="Executable">可执行的 java 路径</param>
/// <param name="MajorVersion">实际主版本（提供者须自证与请求一致）</param>
/// <param name="VersionString">java -version 版本串</param>
/// <param name="Source">提供者 id + 发行版名，用于日志/UI</param>
public sealed record JavaRuntimeInstall(
    string Executable,
    int MajorVersion,
    string VersionString,
    string Source);

/// <summary>Java 运行时提供者（一个插件提供一个实现，设置页按领域切换）。</summary>
public interface IJavaRuntimeProvider
{
    /// <summary>提供者 id（与插件 id 一致，如 java.temurin）</summary>
    string Id { get; }

    /// <summary>界面展示名</summary>
    string DisplayName { get; }

    /// <summary>该提供者能否处理此请求（平台/架构/版本）</summary>
    bool CanProvide(JavaRuntimeRequest request);

    /// <summary>
    /// 确保请求版本的 Java 运行时可用；已存在时可复用，缺失时下载并安装。
    /// 失败抛 <see cref="JavaRuntimeException"/>（含 URL / 状态码 / 落盘路径），由调用方决定是否回落。
    /// </summary>
    Task<JavaRuntimeInstall> EnsureRuntimeAsync(
        JavaRuntimeRequest request,
        IProgress<BatchProgress>? progress = null,
        CancellationToken ct = default);
}
