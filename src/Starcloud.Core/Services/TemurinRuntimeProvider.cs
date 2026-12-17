// 内置 Java 运行时提供者：Eclipse Temurin（Adoptium），支持 windows/linux/mac 与 x64/aarch64。
// 由 BuiltinJavaRuntimePlugin 登记到内核，设置页可在「Java 运行时」领域切换到第三方提供者。

using Starcloud.Stellaria.Kernel.Contracts;

namespace Starcloud.Core.Services;

public sealed class TemurinRuntimeProvider(TemurinRuntimeInstaller installer) : IJavaRuntimeProvider
{
    public const string ProviderId = TemurinRuntimeInstaller.SourceId;

    public string Id => ProviderId;

    public string DisplayName => "Temurin（Adoptium）";

    public bool CanProvide(JavaRuntimeRequest request) =>
        request.MajorVersion > 0 &&
        TemurinRuntimeInstaller.IsSupportedPlatform(request.Os, request.Arch);

    public Task<JavaRuntimeInstall> EnsureRuntimeAsync(JavaRuntimeRequest request,
        IProgress<BatchProgress>? progress = null, CancellationToken ct = default) =>
        installer.InstallAsync(request, progress, ct);
}
