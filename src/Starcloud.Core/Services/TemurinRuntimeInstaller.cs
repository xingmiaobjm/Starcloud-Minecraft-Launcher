// Temurin（Adoptium）运行时安装器：把原来 JavaService 里的下载/解压/提升/校验逻辑抽出来，
// 同时支持 JDK 与 JRE（macOS 默认 JRE），供内置提供者 java.temurin 使用。
//
// 失败统一抛 JavaRuntimeException（带 URL / HTTP 状态码 / 落盘路径），
// 由 JavaService 决定是否回落其它提供者或直接上抛。

using System.Net;
using System.Net.Http;
using Starcloud.Stellaria.Kernel.Contracts;

namespace Starcloud.Core.Services;

/// <summary>Java 运行时安装失败（保留 URL / HTTP 状态码 / 落盘路径，便于界面与日志定位）。</summary>
public sealed class JavaRuntimeException : Exception
{
    public JavaRuntimeException(string message, Exception? inner = null, string? url = null,
        int? statusCode = null, string? installPath = null) : base(message, inner)
    {
        Url = url;
        StatusCode = statusCode;
        InstallPath = installPath;
    }

    public string? Url { get; }
    public int? StatusCode { get; }
    public string? InstallPath { get; }
}

/// <summary>
/// 从 Temurin 镜像（清华 TUNA）/ Adoptium 官方 API 下载并安装指定主版本的 Java。
/// JRE 优先但镜像与官方都没有 JRE 时，自动回落同主版本 JDK。
/// </summary>
public sealed class TemurinRuntimeInstaller(DownloadService downloader)
{
    public const string SourceId = "java.temurin";

    /// <summary>允许的目标平台（Adoptium 口径）。</summary>
    public static bool IsSupportedPlatform(string? os, string? arch) =>
        os is ("windows" or "linux" or "mac") && arch is ("x64" or "aarch64");

    public async Task<JavaRuntimeInstall> InstallAsync(JavaRuntimeRequest request,
        IProgress<BatchProgress>? progress, CancellationToken ct)
    {
        if (request.MajorVersion <= 0)
            throw new JavaRuntimeException($"无效的 Java 主版本：{request.MajorVersion}");
        if (!IsSupportedPlatform(request.Os, request.Arch))
            throw new JavaRuntimeException($"不支持的目标平台：{request.Os}/{request.Arch}");

        // 本机架构与请求架构不一致时直接拒绝（x64 Mac 不装 aarch64 运行时；Rosetta 下进程架构即 x64）
        if (OperatingSystem.IsMacOS() && request.Os == "mac" && request.Arch != PlatformInfo.AdoptiumArch)
            throw new JavaRuntimeException(
                $"当前 Mac 架构为 {PlatformInfo.AdoptiumArch}，不能安装 {request.Arch} 架构的 Java 运行时");

        LauncherPaths.EnsureDataDir();
        var installRoot = string.IsNullOrWhiteSpace(request.InstallRoot)
            ? LauncherPaths.JavaDir
            : request.InstallRoot;
        Directory.CreateDirectory(installRoot);

        if (request.PreferJre)
        {
            try
            {
                return await InstallImageAsync(request, installRoot, "jre", progress, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                LauncherLog.Write("java",
                    $"Temurin JRE {request.MajorVersion}（{request.Os}/{request.Arch}）安装失败，回落 JDK：{ex.Message}");
            }
        }
        return await InstallImageAsync(request, installRoot, "jdk", progress, ct).ConfigureAwait(false);
    }

    private async Task<JavaRuntimeInstall> InstallImageAsync(JavaRuntimeRequest request, string installRoot,
        string imageType, IProgress<BatchProgress>? progress, CancellationToken ct)
    {
        var major = request.MajorVersion;
        var exeName = request.Os == "windows" ? "java.exe" : "java";

        string url;
        // ① 国内镜像优先：Temurin 的包本体在 GitHub，直连常被拒，清华镜像目录页不走 GitHub。
        var mirror = await TemurinMirror.TryGetUrlAsync(major, request.Os, request.Arch, ct, imageType)
            .ConfigureAwait(false);
        if (mirror is { Length: > 0 })
        {
            url = mirror;
            LauncherLog.Write("java", $"Java {major}（{imageType}）：使用国内镜像（Temurin）");
        }
        else
        {
            try
            {
                url = await downloader.GetAdoptiumDownloadUrlAsync(major, request.Os, request.Arch, imageType, ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                if (imageType == "jre")
                    throw new JavaRuntimeException(
                        $"Adoptium 无 Java {major} JRE 下载地址：{ex.Message}", ex);
                // Adoptium 没有这个大版本（新版本 GA 前后常见）：换龙井（Alibaba Dragonwell）兜底
                LauncherLog.Write("java", $"Adoptium 无 Java {major}（{ex.Message}），尝试龙井…");
                url = await JavaService.GetDragonwellUrlAsync(major, ct).ConfigureAwait(false)
                    ?? throw new JavaRuntimeException(
                        $"找不到可用的 Java {major} 运行时（Temurin 与龙井都没有）", ex);
            }
        }

        progress?.Report(new BatchProgress("已取得下载地址，开始下载…", 0, 1, 0, 0, 0, null));

        var suffix = imageType == "jre" ? $"{major}-jre" : major.ToString();
        var archiveExt = request.Os == "windows" ? ".zip" : ".tar.gz";
        var archivePath = Path.Combine(installRoot, $"java-{suffix}{archiveExt}");
        try
        {
            await JavaService.DownloadWithMirrorsAsync(downloader, url, archivePath, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            throw new JavaRuntimeException(
                $"下载 Java {major}（{imageType}）失败：{ex.Message}", ex, url,
                FindStatusCode(ex), archivePath);
        }

        progress?.Report(new BatchProgress("下载完成，解压安装中…", 1, 1, 0, 0, 0, null));

        var dest = Path.Combine(installRoot, suffix);
        try
        {
            if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true);
            Directory.CreateDirectory(dest);
            JavaService.ExtractRuntimeArchive(archivePath, dest);
            TryDelete(archivePath);
            JavaService.PromoteJavaHome(dest, exeName);
            JavaService.MakeRuntimeExecutable(dest);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            throw new JavaRuntimeException(
                $"解压 Java {major}（{imageType}）失败：{ex.Message}", ex, url, null, dest);
        }

        var exe = Path.Combine(dest, "bin", exeName);
        if (!File.Exists(exe))
            throw new JavaRuntimeException(
                $"Java {major}（{imageType}）安装后未找到可执行文件：{exe}", null, url, null, dest);

        if (OperatingSystem.IsMacOS() && request.Os == "mac")
            EnsureMachOArch(exe, request.Arch);

        var probe = await JavaService.ProbeAsync(exe, ct).ConfigureAwait(false);
        if (probe is null)
            throw new JavaRuntimeException(
                $"安装的 Java {major}（{imageType}）无法执行：{exe}", null, url, null, dest);
        if (probe.MajorVersion != major)
            throw new JavaRuntimeException(
                $"安装的 Java 主版本不符：期望 {major}，实际 {probe.MajorVersion}（{probe.VersionString}）",
                null, url, null, dest);

        return new JavaRuntimeInstall(exe, probe.MajorVersion, probe.VersionString, $"{SourceId} ({imageType})");
    }

    /// <summary>
    /// 校验 macOS 上安装的可执行文件类型与请求架构一致（x64 → x86_64，aarch64 → arm64）。
    /// 只对 thin 64-bit Mach-O 做确定性判断；读不到/不认识的文件头不阻断（交给 ProbeAsync 给真实失败原因）。
    /// </summary>
    internal static void EnsureMachOArch(string executable, string expectedArch)
    {
        try
        {
            using var fs = File.OpenRead(executable);
            Span<byte> header = stackalloc byte[8];
            if (fs.Read(header) < 8) return;
            var magic = BitConverter.ToUInt32(header[..4]);
            // 64-bit Mach-O little-endian：磁盘字节 CF FA ED FE → LE 读出 0xFEEDFACF
            if (magic != 0xFEEDFACF) return;
            var cpuType = BitConverter.ToUInt32(header[4..8]);
            var actual = cpuType switch
            {
                0x0100000C => "aarch64", // CPU_TYPE_ARM64
                0x01000007 => "x64",     // CPU_TYPE_X86_64
                _ => null,
            };
            if (actual is not null && actual != expectedArch)
                throw new JavaRuntimeException(
                    $"安装的 Java 架构不匹配：期望 {expectedArch}，实际 {actual}（{executable}）",
                    installPath: executable);
        }
        catch (JavaRuntimeException) { throw; }
        catch
        {
            // 文件头读取失败不阻断安装校验：ProbeAsync 会给出可执行的失败原因
        }
    }

    private static int? FindStatusCode(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is HttpRequestException { StatusCode: { } code })
                return (int)code;
            if (e is WebException { Response: HttpWebResponse response })
                return (int)response.StatusCode;
        }
        return null;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { /* 安装包残留不影响结果，下次下载会覆盖 */ }
    }
}
