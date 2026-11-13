// 启动器自更新：检查清单 → 下载校验 → 退出后由脚本静默升级 → 自动重启
// 设计：.trae/documents/auto-update-feature.md
//
// 两种安装形态（DetectInstallForm）：
//   NsisInstaller：注册表 InstallLocation == 当前 exe 目录，或目录有 uninstall.exe
//                  → 下载 setup.exe，退出后 `setup /S` 静默原地升级（沿用注册表目录）
//   Portable     ：其余情况 → 下载 zip 解压到 staging，退出后 robocopy /MIR 覆盖
//
// 注意：
//   - 下载/清单请求不接 DownloadSourceRegistry（那是 MC 资源镜像改写，自更新源必须原样直连）
//   - 版本号从入口程序集（Starcloud.App）读，Core 程序集自身版本与启动器版本无关
//   - 更新脚本用 PowerShell（UTF-8 BOM 编码写入），避免 cmd 按 ANSI 误读中文路径

using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Starcloud.Core.Services;

public enum UpdateInstallForm
{
    NsisInstaller,
    Portable,
}

/// <summary>当前平台的自更新能力（跨平台迁移设计：macOS/Linux 打包形态在 Phase 5 落地）</summary>
public enum UpdateCapability
{
    /// <summary>退出后脚本静默升级 + 自动重启（Windows NSIS / 便携）</summary>
    SilentInstall,

    /// <summary>仅检查与下载新版本，由用户手动安装（macOS dmg / Linux deb·AppImage）</summary>
    ManualDownload,
}

/// <summary>更新产物（安装器或便携包），file 为相对清单 URL 的文件名</summary>
public sealed record UpdateArtifact(
    [property: JsonPropertyName("file")] string File,
    [property: JsonPropertyName("sha256")] string Sha256,
    [property: JsonPropertyName("size")] long Size);

/// <summary>更新清单（服务端 latest.json）</summary>
public sealed record UpdateManifest(
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("notes")] string Notes,
    [property: JsonPropertyName("notes_en")] string? NotesEn,
    [property: JsonPropertyName("published_at")] string? PublishedAt,
    [property: JsonPropertyName("setup")] UpdateArtifact? Setup,
    [property: JsonPropertyName("portable")] UpdateArtifact? Portable);

public sealed class SelfUpdateService
{
    private const string MainExe = "Starcloud.App.exe";

    /// <summary>当前平台自更新能力：Windows 支持静默升级；macOS/Linux 引导用户手动下载安装</summary>
    public static UpdateCapability Capability =>
        OperatingSystem.IsWindows() ? UpdateCapability.SilentInstall : UpdateCapability.ManualDownload;

    /// <summary>
    /// 内置清单目录。文件名按渠道区分：
    /// <list type="bullet">
    /// <item><c>latest.json</c> —— 正式版（**旧客户端固定请求这个名字，必须永远保留**）</item>
    /// <item><c>latest-public-beta.json</c> / <c>latest-beta.json</c> / <c>latest-alpha.json</c> / <c>latest-pre-alpha.json</c></item>
    /// </list>
    /// <para>兼容约定：老版本启动器不认识渠道，只会拉 <c>latest.json</c>；所以正式版清单名不能改，
    /// 新渠道全部新增文件。服务端未部署某渠道清单时，客户端回落到正式版清单（见 <see cref="ManifestUrl"/>）。</para>
    /// </summary>
    public const string ManifestBaseUrl = "https://starcloudfur.cn/downloads/";

    /// <summary>兼容旧代码：正式版清单完整地址</summary>
    public const string DefaultManifestUrl = ManifestBaseUrl + "latest.json";

    /// <summary>
    /// 测试注入：把内置清单目录换成本地假服务器（渠道回落整条链路要能端到端跑）。
    /// 生产路径恒为 null，<see cref="ManifestBaseUrl"/> 才是线上地址。
    /// </summary>
    internal static string? ManifestBaseOverride { get; set; }

    private static string ManifestBase => ManifestBaseOverride ?? ManifestBaseUrl;

    /// <summary>渠道 → 清单文件名（release 保持 latest.json 不变，向后兼容）</summary>
    public static string ManifestFileName(string? channel) => channel?.Trim().ToLowerInvariant() switch
    {
        "public-beta" => "latest-public-beta.json",
        "beta" => "latest-beta.json",
        "alpha" => "latest-alpha.json",
        "pre-alpha" => "latest-pre-alpha.json",
        _ => "latest.json",
    };

    /// <summary>清单是否按渠道分发（自定义地址时恒为 false：测试一律用用户给的单一清单）</summary>
    public bool UsesChannelManifest => string.IsNullOrWhiteSpace(_settings().UpdateManifestUrl);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly Func<LauncherSettings> _settings;
    private readonly HttpClient _http;

    public SelfUpdateService(Func<LauncherSettings> settings)
    {
        _settings = settings;
        _http = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
        })
        {
            Timeout = TimeSpan.FromSeconds(100),
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Starcloud-Launcher");
    }

    /// <summary>
    /// 当前渠道的清单地址：
    /// ① 设置里手填了 <c>UpdateManifestUrl</c> → 用它（测试/内网，不分渠道）；
    /// ② 否则按 <c>ReleaseChannel</c> 拼文件名，正式版仍是 <c>latest.json</c>（旧客户端一致）。
    /// </summary>
    public string ManifestUrl
    {
        get
        {
            var s = _settings().UpdateManifestUrl?.Trim();
            if (!string.IsNullOrWhiteSpace(s)) return s!;
            return ManifestBase + ManifestFileName(_settings().ReleaseChannel);
        }
    }

    /// <summary>启动器自身版本（入口程序集 InformationalVersion，去 +commit 后缀）</summary>
    public static string CurrentVersion()
    {
        var asm = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var raw = asm.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false)
            .OfType<AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion ?? "";
        return NormalizeVersion(raw);
    }

    /// <summary>candidate 是否比 current 新；任一方解析失败（或更旧）都返回 false，安全侧不误升级</summary>
    public static bool IsNewerVersion(string candidate, string current)
    {
        var a = TryParseVersion(candidate);
        var b = TryParseVersion(current);
        // System.Version 把缺省 Build/Revision 视为 -1（小于 0），补齐为 0 使 "0.2.1" == "0.2.1.0"
        return a is not null && b is not null && NormalizeVersion(a) > NormalizeVersion(b);
    }

    private static Version NormalizeVersion(Version v) => new(
        v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    private static Version? TryParseVersion(string v)
    {
        if (string.IsNullOrWhiteSpace(v)) return null;
        var i = v.IndexOf('+');
        if (i >= 0) v = v[..i];
        return Version.TryParse(v.Trim(), out var ver) ? ver : null;
    }

    private static string NormalizeVersion(string v) =>
        TryParseVersion(v)?.ToString() ?? v.Trim();

    // ── 安装形态 ──

    /// <summary>注册表 InstallLocation 指向当前目录，或目录有 uninstall.exe → NSIS 安装版；否则便携版</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static UpdateInstallForm DetectInstallForm()
    {
        string? regLoc = null;
        try
        {
            regLoc = Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Starcloud\Starcloud Minecraft Launcher",
                null, null) as string;
        }
        catch { /* 注册表不可读按便携处理 */ }

        var exeDir = TrimDir(AppContext.BaseDirectory);
        var uninstallExists = File.Exists(Path.Combine(exeDir, "uninstall.exe"));
        return DetectInstallForm(exeDir, regLoc, uninstallExists);
    }

    internal static UpdateInstallForm DetectInstallForm(
        string exeDir, string? registryInstallLocation, bool uninstallExeExists)
    {
        if (!string.IsNullOrWhiteSpace(registryInstallLocation) &&
            SameDir(registryInstallLocation, exeDir))
            return UpdateInstallForm.NsisInstaller;
        if (uninstallExeExists) return UpdateInstallForm.NsisInstaller;
        return UpdateInstallForm.Portable;
    }

    private static bool SameDir(string a, string b)
    {
        try
        {
            return string.Equals(TrimDir(Path.GetFullPath(a)), TrimDir(Path.GetFullPath(b)),
                StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static string TrimDir(string d) =>
        d.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    // ── 检查与下载 ──

    /// <summary>
    /// 拉取并解析更新清单；网络/解析异常向上抛（启动路径静默，手动路径提示）。
    /// <para>渠道回退：非正式版清单若还没部署（404），回落到正式版 latest.json，
    /// 保证「服务端只发正式版」时所有渠道都能更新；回退事实会写日志。</para>
    /// </summary>
    public async Task<UpdateManifest> FetchManifestAsync(CancellationToken ct = default)
    {
        var url = ManifestUrl;
        LastManifestUrl = null;           // 每次检查重新记账，别把上一次的回落地址留下来
        LastManifestFellBackToRelease = false;
        try
        {
            return await FetchManifestFromAsync(url, ct);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound
                                             && UsesChannelManifest
                                             && !url.EndsWith("latest.json", StringComparison.Ordinal))
        {
            LauncherLog.Write("update",
                $"渠道清单 {Path.GetFileName(url)} 未部署（404），回落到正式版 latest.json");
            LastManifestFellBackToRelease = true;
            return await FetchManifestFromAsync(ManifestBase + "latest.json", ct);
        }
    }

    /// <summary>本次检查是否因为渠道清单缺失而回落到了正式版（UI 可提示）</summary>
    public bool LastManifestFellBackToRelease { get; private set; }

    /// <summary>
    /// **本次实际取到的**清单地址（回落时是 latest.json，而不是带渠道名的那份）。
    /// <para>签名文件与更新包都必须按它解析：原来统一用 <see cref="ManifestUrl"/>，
    /// 于是 alpha 渠道回落成功后，验签仍去取 <c>latest-alpha.json.sig</c>（404），
    /// 整次检查以「HTTP 404」失败告终 —— 回落等于没发生（2026-11-06 日志复现）。</para>
    /// </summary>
    public string? LastManifestUrl { get; private set; }

    private async Task<UpdateManifest> FetchManifestFromAsync(string url, CancellationToken ct)
    {
        // 去掉可能的 UTF-8 BOM：清单是打包脚本生成的（Windows PowerShell 的
        // Set-Content -Encoding UTF8 会带 BOM），而 System.Text.Json 的字符串重载
        // 遇到开头 U+FEFF 会直接判为非法 JSON。生成端已经改成无 BOM 写出，
        // 这里再兜一层，免得手工传的清单把自动更新整条路堵死。
        var json = (await _http.GetStringAsync(url, ct)).TrimStart('\uFEFF');
        await VerifyManifestSignatureAsync(url, json, ct);
        var m = JsonSerializer.Deserialize<UpdateManifest>(json, JsonOptions)
                ?? throw new InvalidDataException("清单为空");
        LastManifestUrl = url;
        return m;
    }

    /// <summary>
    /// 清单签名公钥（ECDSA P-256，SubjectPublicKeyInfo DER，hex）。发布构建必须有值；
    /// 签名由 tools/sign-manifest.py 在打包时写下（latest.json.sig，与清单一起上传）。
    /// </summary>
    internal static readonly string ManifestSigningPublicKeyHex =
        "3059301306072a8648ce3d020106082a8648ce3d030107034200048cd2f43fccc42cd82aa65a71710f3116c9e46f335558c62486e5b92a41b3c1bf92ae4075f2eabd60202057842850eefe71fecaf5bd10e3faf80e05e2a9a24278";

#if DEBUG
    /// <summary>
    /// 仅 Debug 构建存在：允许 localhost 清单跳过验签。Release 构建里这个字段和下面的
    /// 跳过分支都不参与编译，二进制里没有任何「不验签也能更新」的路径。
    /// </summary>
    internal static bool AllowUnsignedManifestForTests = false;
#endif

    /// <summary>
    /// 清单 ECDSA P-256 验签：对清单原始字节（去 BOM 后）验签，签名在同目录 .sig 文件。
    /// 验签失败直接拒绝本次更新——这是「清单被篡改 = 推任意 exe」的唯一根治手段。
    /// </summary>
    internal async Task VerifyManifestSignatureAsync(string manifestUrl, string json,
        CancellationToken ct = default)
    {
        // 唯一的跳过路径，且只在 Debug 构建里存在：显式置位测试开关 + 地址为本机。
        // 不存在按 host 自动跳过的分支——那会让「设置里改个 URL」绕过整段验签。
#if DEBUG
        if (AllowUnsignedManifestForTests &&
            Uri.TryCreate(manifestUrl, UriKind.Absolute, out var uri) &&
            uri.Host is "localhost" or "127.0.0.1" or "[::1]")
            return;
#endif

        // 签名必须跟着**实际取到的清单**走：渠道回落正式版时这里也必须是 latest.json.sig
        var sigText = (await _http.GetStringAsync(manifestUrl + ".sig", ct)).Trim();
        VerifyWithKey(ManifestSigningPublicKeyHex, json, sigText);
    }

    /// <summary>验签核心（纯函数）：公钥作为参数传入，测试无需改动生产字段。</summary>
    internal static void VerifyWithKey(string publicKeyHex, string json, string signatureBase64)
    {
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(Convert.FromHexString(publicKeyHex), out _);
        // 无「公钥为空则跳过」的分支：公钥缺失 = 配置错误，直接抛
        var signature = Convert.FromBase64String(signatureBase64);
        // 显式要求 DER（Rfc3279）签名：Windows CNG 的默认输出是 r||s 固定拼接，
        // 而 tools/sign-manifest.py（Python cryptography）签出的是 DER——不指定格式两端无法互验。
        if (!ecdsa.VerifyData(Encoding.UTF8.GetBytes(json), signature,
                HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
            throw new InvalidDataException("更新源签名校验失败：清单可能被篡改，已拒绝本次更新");
    }

    /// <summary>
    /// 下载产物到 UpdateDownloadDir 并做大小 + SHA256 校验，返回成品路径。
    /// 已有校验通过的成品直接复用（覆盖「下载完没重启就退出」的场景）；不做断点续传。
    /// </summary>
    public async Task<string> DownloadArtifactAsync(
        UpdateArtifact artifact, IProgress<double>? progress, CancellationToken ct = default)
    {
        if (artifact is null || string.IsNullOrWhiteSpace(artifact.File))
            throw new InvalidDataException("清单缺少下载文件信息");
        Directory.CreateDirectory(LauncherPaths.UpdateDownloadDir);
        var target = Path.Combine(LauncherPaths.UpdateDownloadDir, artifact.File);

        if (File.Exists(target) && MatchesArtifact(target, artifact))
        {
            LauncherLog.Write("update", $"已缓存校验通过的更新包 {artifact.File}，跳过下载");
            return target;
        }

        var part = target + ".part";
        try
        {
            using var resp = await _http.GetAsync(
                ResolveArtifactUrl(artifact.File),
                HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();

            await using (var fs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var stream = await resp.Content.ReadAsStreamAsync(ct);
                var total = resp.Content.Headers.ContentLength;
                var buffer = new byte[81920];
                long read = 0;
                int n;
                while ((n = await stream.ReadAsync(buffer, ct)) > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, n), ct);
                    read += n;
                    if (total is > 0) progress?.Report(read * 100.0 / total.Value);
                }
            }

            VerifyArtifact(part, artifact);
            File.Move(part, target, overwrite: true);
            LauncherLog.Write("update", $"更新包下载完成 {artifact.File}");
            return target;
        }
        catch
        {
            try { if (File.Exists(part)) File.Delete(part); } catch { }
            throw;
        }
    }

    /// <summary>产物 URL = 清单地址所在目录 + 文件名（构建脚本只填文件名，上传整体拷贝即可）</summary>
    private Uri ResolveArtifactUrl(string fileName)
    {
        // 产物地址与清单同源：Release 只认 https；Debug 额外放行本机 http 联调
        var manifestUrl = LastManifestUrl ?? ManifestUrl;
        if (!Uri.TryCreate(manifestUrl, UriKind.Absolute, out var baseUri))
            throw new InvalidOperationException($"清单地址无效：{ManifestUrl}");
#if DEBUG
        if (baseUri.Scheme != Uri.UriSchemeHttps &&
            !(baseUri.Scheme == Uri.UriSchemeHttp && baseUri.Host is "localhost" or "127.0.0.1" or "[::1]"))
#else
        if (baseUri.Scheme != Uri.UriSchemeHttps)
#endif
            throw new InvalidOperationException($"更新源必须使用 https：{manifestUrl}");
        return new Uri(baseUri, fileName);
    }

    private static bool MatchesArtifact(string file, UpdateArtifact artifact)
    {
        try
        {
            if (new FileInfo(file).Length != artifact.Size) return false;
            VerifyArtifact(file, artifact);
            return true;
        }
        catch { return false; }
    }

    /// <summary>流式校验大小 + SHA256，不匹配抛 InvalidDataException</summary>
    public static void VerifyArtifact(string file, UpdateArtifact artifact)
    {
        var fi = new FileInfo(file);
        if (artifact.Size <= 0)
            throw new InvalidDataException("清单里的文件大小非法（必须为正数）");
        if (fi.Length != artifact.Size)
            throw new InvalidDataException($"文件大小不匹配（期望 {artifact.Size}，实际 {fi.Length}）");

        // 清单是发布方签过名的：字段残缺 = 清单本身被篡改或生成出错，拒绝而不是降级
        var expected = artifact.Sha256?.Trim() ?? "";
        if (expected.Length != 64 || !expected.All(Uri.IsHexDigit))
            throw new InvalidDataException("清单里的 SHA256 缺失或格式非法，已拒绝该更新包");
        var actual = ComputeSha256(file);
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"SHA256 校验失败（期望 {expected[..Math.Min(12, expected.Length)]}…）");
    }

    private static string ComputeSha256(string file)
    {
        using var fs = File.OpenRead(file);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        int n;
        while ((n = fs.Read(buffer, 0, buffer.Length)) > 0)
            hash.AppendData(buffer, 0, n);
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>便携版：解压 zip 到 staging 并确认主程序存在，返回 staging 路径</summary>
    public Task<string> ExtractPortableAsync(string zipPath, CancellationToken ct = default)
    {
        var staging = LauncherPaths.UpdateStagingDir;
        try
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
        catch (Exception ex)
        {
            throw new IOException("无法清理更新暂存目录（可能被占用）", ex);
        }
        Directory.CreateDirectory(staging);
        System.IO.Compression.ZipFile.ExtractToDirectory(zipPath, staging, overwriteFiles: true);
        if (!File.Exists(Path.Combine(staging, MainExe)))
            throw new InvalidDataException("更新包内容异常：未找到 Starcloud.App.exe");
        return Task.FromResult(staging);
    }

    // ── 更新脚本（PowerShell 5.1，UTF-8 BOM 写入以支持中文路径） ──

    /// <summary>写更新脚本并立即启动（不等待），脚本会等本实例与所有启动器实例退出后执行升级并重启</summary>
    public void LaunchUpdaterScript(int pid, UpdateInstallForm form, string artifactPath, string version)
    {
        var appDir = TrimDir(AppContext.BaseDirectory);
        var appExe = Path.Combine(appDir, MainExe);
        var script = form switch
        {
            UpdateInstallForm.NsisInstaller => BuildInstallerScript(pid, artifactPath, appExe),
            _ => BuildPortableScript(pid, LauncherPaths.UpdateStagingDir, appDir, appExe),
        };

        Directory.CreateDirectory(LauncherPaths.UpdateDir);
        var scriptPath = Path.Combine(LauncherPaths.UpdateDir,
            $"update-{DateTime.Now:yyyyMMddHHmmss}.ps1");
        File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        LauncherLog.Write("update", $"启动更新脚本（{form}，当前 {version}）：{scriptPath}");
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
            CreateNoWindow = true,   // 项目约束：子进程禁止弹控制台窗口
            UseShellExecute = false,
        };
        Process.Start(psi);
    }

    /// <summary>安装器形态：等退出 → setup /S 静默原地升级 → 重启 → 自删</summary>
    internal static string BuildInstallerScript(int pid, string setupExe, string appExe)
    {
        const string tmpl = """
$ErrorActionPreference = 'SilentlyContinue'
# 等发起更新的实例退出（最多 60s）
$deadline = (Get-Date).AddSeconds(60)
while ((Get-Date) -lt $deadline -and (Get-Process -Id @PID@ -ErrorAction SilentlyContinue)) { Start-Sleep -Milliseconds 500 }
# 等所有启动器实例退出（覆盖多开），超时后强推
$deadline = (Get-Date).AddSeconds(60)
while ((Get-Date) -lt $deadline -and (Get-Process -Name '@MAINNAME@' -ErrorAction SilentlyContinue)) { Start-Sleep -Milliseconds 500 }
Start-Sleep -Seconds 2
# NSIS /S 静默安装自动沿用注册表里的原安装目录，原地升级
Start-Process -FilePath '@SETUP@' -ArgumentList '/S' -Wait
Start-Sleep -Seconds 1
Start-Process -FilePath '@APPEXE@'
Remove-Item -LiteralPath $PSCommandPath -Force
""";
        return tmpl.Replace("@PID@", pid.ToString())
            .Replace("@MAINNAME@", Path.GetFileNameWithoutExtension(MainExe))
            .Replace("@SETUP@", setupExe)
            .Replace("@APPEXE@", appExe);
    }

    /// <summary>便携形态：等退出 → robocopy /MIR 覆盖（与 NSIS 的 RMDir /r 语义对齐，杜绝新旧 dll 混装）→ 重启 → 自删</summary>
    internal static string BuildPortableScript(int pid, string stagingDir, string appDir, string appExe)
    {
        const string tmpl = """
$ErrorActionPreference = 'SilentlyContinue'
# 等发起更新的实例退出（最多 60s）
$deadline = (Get-Date).AddSeconds(60)
while ((Get-Date) -lt $deadline -and (Get-Process -Id @PID@ -ErrorAction SilentlyContinue)) { Start-Sleep -Milliseconds 500 }
# 等所有启动器实例退出（覆盖多开），超时后强推
$deadline = (Get-Date).AddSeconds(60)
while ((Get-Date) -lt $deadline -and (Get-Process -Name '@MAINNAME@' -ErrorAction SilentlyContinue)) { Start-Sleep -Milliseconds 500 }
Start-Sleep -Seconds 2
& robocopy '@STAGING@' '@APPDIR@' /MIR /R:2 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { exit 1 }
Start-Process -FilePath '@APPEXE@'
Remove-Item -LiteralPath $PSCommandPath -Force
""";
        return tmpl.Replace("@PID@", pid.ToString())
            .Replace("@MAINNAME@", Path.GetFileNameWithoutExtension(MainExe))
            .Replace("@STAGING@", stagingDir)
            .Replace("@APPDIR@", appDir)
            .Replace("@APPEXE@", appExe);
    }

    // ── 辅助 ──

    /// <summary>exe 目录可写探测（便携版放在 Program Files 时无法就地更新）</summary>
    public static bool IsAppDirWritable(string exeDir)
    {
        try
        {
            var probe = Path.Combine(TrimDir(exeDir), $".update-probe-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "x");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }

    /// <summary>清空自更新工作目录（下载缓存 / staging / 旧脚本），启动时调用；静默吞异常</summary>
    public static void CleanupLeftovers()
    {
        try
        {
            if (Directory.Exists(LauncherPaths.UpdateDir))
                Directory.Delete(LauncherPaths.UpdateDir, recursive: true);
        }
        catch { /* 被占用等场景下忽略，下次再清 */ }
        try { Directory.CreateDirectory(LauncherPaths.UpdateDir); } catch { }
    }
}
