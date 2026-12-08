# 发布种子地图能力模块到 S3 兼容对象存储（RainS3）。
#
# 默认是 dry-run：只打印将上传的对象、大小、SHA-256、目标 URL，不联网、不上传。
# 只有显式 -Upload 且提供凭证时才执行 PUT：
#   $env:RAINS3_ACCESS_KEY = "..."
#   $env:RAINS3_SECRET_KEY = "..."
#   $env:RAINS3_ENDPOINT   = "https://<s3-endpoint>"   # S3 API 地址，不是公开下载域名
#   $env:RAINS3_REGION     = "<region>"                # 可选，默认 us-east-1
#   pwsh -File tools/publish-capabilities.ps1 -Upload
#
# 凭证也可以走 -AccessKey/-SecretKey 参数，但会进入 shell 历史/进程列表，优先用环境变量。
# 本脚本不会把密钥写入任何文件或日志。
[CmdletBinding()]
param(
    [string]$Source = "releases/capabilities",
    [string]$BaseUrl = "https://starcloud.cn-nb1.rains3.com/capabilities",

    # 对象 key 前缀；默认取 BaseUrl 的路径部分（/capabilities -> capabilities）。
    [string]$KeyPrefix = "",

    [string]$Bucket = "starcloud",
    [string]$Endpoint = "",
    [string]$Region = "",
    [string]$AccessKey = "",
    [string]$SecretKey = "",

    # 只有显式指定才上传。
    [switch]$Upload,

    # 透传给校验脚本：警告也视为失败。
    [switch]$StrictVerify
)

$ErrorActionPreference = "Stop"
$script:Root = Split-Path $PSScriptRoot -Parent

Add-Type -AssemblyName System.Net.Http -ErrorAction SilentlyContinue | Out-Null

function Resolve-RepoPath {
    param([string]$Path)
    if ([IO.Path]::IsPathRooted($Path)) { return [IO.Path]::GetFullPath($Path) }
    return [IO.Path]::GetFullPath((Join-Path $script:Root $Path))
}

function Get-FileSha256 {
    param([string]$Path)
    $stream = [IO.File]::OpenRead($Path)
    try {
        $sha = [Security.Cryptography.SHA256]::Create()
        try {
            return ([BitConverter]::ToString($sha.ComputeHash($stream)) -replace "-", "").ToLowerInvariant()
        }
        finally { $sha.Dispose() }
    }
    finally { $stream.Dispose() }
}

function Get-FirstNonEmpty {
    param([string[]]$Values)
    foreach ($value in $Values) {
        if (-not [string]::IsNullOrWhiteSpace($value)) { return $value }
    }
    return ""
}

function Get-HmacSha256 {
    param([byte[]]$Key, [string]$Data)
    $hmac = [Security.Cryptography.HMACSHA256]::new($Key)
    try {
        return $hmac.ComputeHash([Text.Encoding]::UTF8.GetBytes($Data))
    }
    finally { $hmac.Dispose() }
}

function ConvertTo-S3Path {
    param([string]$Key)
    $segments = $Key -split "/"
    $encoded = foreach ($segment in $segments) { [Uri]::EscapeDataString($segment) }
    return ($encoded -join "/")
}

# 对单个对象执行 S3 SigV4 PUT。返回 ETag；失败抛异常。
# 注意：Authorization 头只在内存中构造，不打印。
function Invoke-S3Put {
    param(
        [string]$EndpointUri,
        [string]$BucketName,
        [string]$ObjectKey,
        [string]$FilePath,
        [string]$ContentType,
        [string]$Ak,
        [string]$Sk,
        [string]$RegionName
    )

    $endpointUriValue = [Uri]$EndpointUri
    $virtualHosted = $endpointUriValue.Host.StartsWith(
        "$BucketName.", [StringComparison]::OrdinalIgnoreCase)

    $encodedKey = ConvertTo-S3Path $ObjectKey
    $endpointPath = $endpointUriValue.AbsolutePath.TrimEnd("/")
    if ($virtualHosted) {
        $canonicalUri = "$endpointPath/$encodedKey"
    }
    else {
        $canonicalUri = "$endpointPath/$BucketName/$encodedKey"
    }

    $hostHeader = $endpointUriValue.Authority.ToLowerInvariant()
    $requestUri = "{0}://{1}{2}" -f $endpointUriValue.Scheme, $endpointUriValue.Authority, $canonicalUri
    $payloadHash = Get-FileSha256 $FilePath
    $fileSize = (Get-Item -LiteralPath $FilePath).Length

    $lastError = $null
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        $now = [DateTime]::UtcNow
        $amzDate = $now.ToString("yyyyMMddTHHmmssZ", [Globalization.CultureInfo]::InvariantCulture)
        $dateStamp = $now.ToString("yyyyMMdd", [Globalization.CultureInfo]::InvariantCulture)
        $scope = "$dateStamp/$RegionName/s3/aws4_request"

        $canonicalHeaders = "host:$hostHeader`n" +
            "x-amz-content-sha256:$payloadHash`n" +
            "x-amz-date:$amzDate`n"
        $signedHeaders = "host;x-amz-content-sha256;x-amz-date"
        $canonicalRequest = "PUT`n$canonicalUri`n`n$canonicalHeaders`n$signedHeaders`n$payloadHash"

        $shaCanonical = [Security.Cryptography.SHA256]::Create()
        try {
            $canonicalHash = ([BitConverter]::ToString(
                $shaCanonical.ComputeHash([Text.Encoding]::UTF8.GetBytes($canonicalRequest))) -replace "-", "").ToLowerInvariant()
        }
        finally { $shaCanonical.Dispose() }

        $stringToSign = "AWS4-HMAC-SHA256`n$amzDate`n$scope`n$canonicalHash"
        $kDate = Get-HmacSha256 ([Text.Encoding]::UTF8.GetBytes("AWS4$Sk")) $dateStamp
        $kRegion = Get-HmacSha256 $kDate $RegionName
        $kService = Get-HmacSha256 $kRegion "s3"
        $kSigning = Get-HmacSha256 $kService "aws4_request"
        $signature = ([BitConverter]::ToString(
            (Get-HmacSha256 $kSigning $stringToSign)) -replace "-", "").ToLowerInvariant()
        $authorization = "AWS4-HMAC-SHA256 Credential=$Ak/$scope, " +
            "SignedHeaders=$signedHeaders, Signature=$signature"

        $client = [System.Net.Http.HttpClient]::new()
        $client.Timeout = [TimeSpan]::FromSeconds(120)
        $stream = $null
        $request = $null
        $response = $null
        $fatalMessage = $null
        try {
            $stream = [IO.File]::OpenRead($FilePath)
            $content = [System.Net.Http.StreamContent]::new($stream)
            $content.Headers.ContentLength = $fileSize
            $content.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::Parse($ContentType)

            $request = [System.Net.Http.HttpRequestMessage]::new(
                [System.Net.Http.HttpMethod]::Put, $requestUri)
            $request.Content = $content
            $request.Headers.Host = $hostHeader
            $request.Headers.TryAddWithoutValidation("x-amz-content-sha256", $payloadHash) | Out-Null
            $request.Headers.TryAddWithoutValidation("x-amz-date", $amzDate) | Out-Null
            $request.Headers.TryAddWithoutValidation("Authorization", $authorization) | Out-Null

            $response = $client.SendAsync($request).GetAwaiter().GetResult()
            $statusCode = [int]$response.StatusCode
            if ($response.IsSuccessStatusCode) {
                $etag = if ($null -ne $response.Headers.ETag) { $response.Headers.ETag.Tag } else { "" }
                return $etag
            }

            $body = ""
            try { $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult() } catch { }
            if ($body.Length -gt 400) { $body = $body.Substring(0, 400) }
            $message = "HTTP $statusCode $($response.ReasonPhrase) $body"

            # 4xx（除 429）是确定性失败，重试没有意义。
            if (($statusCode -lt 500) -and ($statusCode -ne 429)) {
                $fatalMessage = "PUT $ObjectKey 失败：$message"
            }
            else { $lastError = $message }
        }
        catch {
            $lastError = $_.Exception.Message
        }
        finally {
            if ($null -ne $response) { $response.Dispose() }
            if ($null -ne $request) { $request.Dispose() } elseif ($null -ne $stream) { $stream.Dispose() }
            $client.Dispose()
        }

        if ($fatalMessage) { throw $fatalMessage }
        if ($attempt -ge 3) { throw "PUT $ObjectKey 失败（已重试 3 次）：$lastError" }
        Start-Sleep -Seconds ([Math]::Pow(2, $attempt - 1))
    }
    throw "PUT $ObjectKey 失败：$lastError"
}

# ---------- 参数与源校验 ----------

$sourcePath = Resolve-RepoPath $Source
if (-not (Test-Path -LiteralPath $sourcePath -PathType Container)) {
    throw "发布目录不存在：$sourcePath（先运行 tools/build-seedmap-capability.ps1）"
}
$manifestPath = Join-Path $sourcePath "manifest.json"
if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
    throw "发布目录缺少 manifest.json：$sourcePath"
}

$baseUri = $null
try { $baseUri = [Uri]$BaseUrl } catch { }
if (($null -eq $baseUri) -or (-not $baseUri.IsAbsoluteUri) -or ($baseUri.Scheme -notin @("http", "https"))) {
    throw "非法的 -BaseUrl '$BaseUrl'：必须是 http/https 绝对地址"
}
$baseUrlTrimmed = $BaseUrl.TrimEnd("/")
$origin = "{0}://{1}" -f $baseUri.Scheme, $baseUri.Authority

$prefix = ""
if ([string]::IsNullOrWhiteSpace($KeyPrefix)) {
    $prefix = $baseUri.AbsolutePath.Trim("/")
}
else {
    $prefix = $KeyPrefix.Trim("/")
}
if ($prefix -match "(^|/)\.\.(/|$)") { throw "非法的 -KeyPrefix '$KeyPrefix'" }

# 凭证只在 -Upload 时解析和检查；dry-run 完全不接触密钥。
$uploadSettings = $null
if ($Upload) {
    $resolvedAccessKey = Get-FirstNonEmpty @($AccessKey, $env:RAINS3_ACCESS_KEY, $env:AWS_ACCESS_KEY_ID)
    $resolvedSecretKey = Get-FirstNonEmpty @($SecretKey, $env:RAINS3_SECRET_KEY, $env:AWS_SECRET_ACCESS_KEY)
    if (-not $resolvedAccessKey -or -not $resolvedSecretKey) {
        throw ("-Upload 需要 S3 凭证：用 -AccessKey/-SecretKey，或环境变量 " +
            "RAINS3_ACCESS_KEY / RAINS3_SECRET_KEY（也兼容 AWS_ACCESS_KEY_ID / AWS_SECRET_ACCESS_KEY）。" +
            "凭证不会写入日志。")
    }

    $resolvedEndpoint = Get-FirstNonEmpty @($Endpoint, $env:RAINS3_ENDPOINT, $env:AWS_ENDPOINT_URL_S3, $env:AWS_ENDPOINT_URL)
    if (-not $resolvedEndpoint) {
        throw ("-Upload 需要 S3 API 地址：用 -Endpoint，或环境变量 RAINS3_ENDPOINT。" +
            "公开下载域名（$BaseUrl）不一定就是 S3 API 端点。")
    }
    $endpointUri = $null
    try { $endpointUri = [Uri]$resolvedEndpoint } catch { }
    if (($null -eq $endpointUri) -or (-not $endpointUri.IsAbsoluteUri) -or ($endpointUri.Scheme -notin @("http", "https"))) {
        throw "非法的 -Endpoint '$resolvedEndpoint'：必须是 http/https 绝对地址"
    }
    if ([string]::IsNullOrWhiteSpace($Bucket)) { throw "-Bucket 不能为空" }

    # 常见误配：把公开下载地址 .../capabilities 当成 S3 API 端点，
    # 会导致对象 key 变成 capabilities/capabilities/...。
    $basePath = $baseUri.AbsolutePath.Trim("/")
    $endpointPath = $endpointUri.AbsolutePath.Trim("/")
    if ($basePath -and ($endpointPath -eq $basePath)) {
        throw ("-Endpoint 包含了公开下载前缀 /{0}。请只填 S3 API 主机（或服务端要求的路径前缀），对象 key 前缀由 -KeyPrefix 控制。" -f $basePath)
    }

    $resolvedRegion = Get-FirstNonEmpty @($Region, $env:RAINS3_REGION, $env:AWS_REGION, $env:AWS_DEFAULT_REGION)
    if (-not $resolvedRegion) { $resolvedRegion = "us-east-1" }

    $uploadSettings = [pscustomobject]@{
        Endpoint = $resolvedEndpoint.TrimEnd("/")
        Bucket = $Bucket
        Region = $resolvedRegion
        AccessKey = $resolvedAccessKey
        SecretKey = $resolvedSecretKey
    }
}

# ---------- 校验 + 枚举对象 ----------

$verifyScript = Join-Path $PSScriptRoot "build-seedmap-capability.ps1"
$shellPath = (Get-Process -Id $PID).Path
if ([string]::IsNullOrWhiteSpace($shellPath)) {
    $shellPath = if (Get-Command pwsh -ErrorAction SilentlyContinue) { "pwsh" } else { "powershell" }
}
$verifyArgs = @("-NoProfile", "-File", $verifyScript, "-Verify", "-Out", $sourcePath)
if ($env:OS -eq "Windows_NT") {
    $verifyArgs = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", $verifyScript, "-Verify", "-Out", $sourcePath)
}
if ($StrictVerify) { $verifyArgs += "-Strict" }
& $shellPath @verifyArgs
if ($LASTEXITCODE -ne 0) {
    throw "本地 zip/manifest 校验未通过（exit $LASTEXITCODE）；拒绝发布"
}

$sourceFull = [IO.Path]::GetFullPath($sourcePath).TrimEnd("\", "/")

# 只发布 manifest 实际引用的 zip；旧版本/孤儿 zip 不碰。
$manifestData = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$referencedByPath = @{}
$referencedFiles = @()
$manifestBases = @{}
foreach ($capability in @($manifestData.capabilities)) {
    $capId = [string]$capability.id
    $capVersion = [string]$capability.version
    foreach ($property in @($capability.platforms.PSObject.Properties)) {
        $url = [string]$property.Value.url
        $uri = [Uri]$url
        $fileName = [IO.Path]::GetFileName([Uri]::UnescapeDataString($uri.AbsolutePath))

        # 从 <base>/<id>/<version>/<file> 反推 manifest 使用的基址，
        # 防止把本地 manifest 发到正式域名（或反向）。
        $segments = @($uri.AbsolutePath.Trim("/") -split "/")
        if ($segments.Count -ge 3) {
            $tail = @($segments[$segments.Count - 3], $segments[$segments.Count - 2], $segments[$segments.Count - 1]) -join "/"
            if ($tail -eq "$capId/$capVersion/$fileName") {
                $baseSegments = @()
                if ($segments.Count -gt 3) {
                    $baseSegments = @($segments[0..($segments.Count - 4)])
                }
                $derivedBase = "{0}://{1}" -f $uri.Scheme, $uri.Authority
                if ($baseSegments.Count -gt 0) {
                    $derivedBase = "$derivedBase/" + ($baseSegments -join "/")
                }
                $manifestBases[$derivedBase.TrimEnd("/")] = $true
            }
        }

        $candidate = Join-Path (Join-Path (Join-Path $sourcePath $capId) $capVersion) $fileName
        if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            throw "manifest 引用的 zip 不存在：$candidate"
        }
        $fullPath = [IO.Path]::GetFullPath($candidate)
        $lookup = $fullPath.ToLowerInvariant()
        if (-not $referencedByPath.ContainsKey($lookup)) {
            $referencedByPath[$lookup] = $true
            $referencedFiles += Get-Item -LiteralPath $fullPath
        }
    }
}
if ($referencedFiles.Count -eq 0) {
    throw "manifest 没有可发布的平台 zip：$manifestPath"
}
if ($manifestBases.Keys.Count -gt 1) {
    throw ("manifest 的平台 URL 混用了多个源基址：" + (($manifestBases.Keys | Sort-Object) -join ", ") +
        "；请重新生成 manifest，不要本地/正式混用。")
}
if ($manifestBases.Keys.Count -eq 1) {
    $manifestBase = @($manifestBases.Keys)[0]
    if ($manifestBase -ne $baseUrlTrimmed) {
        throw ("manifest 平台 URL 的基址是 {0}，与 -BaseUrl {1} 不一致。本地/正式源不能混用：请显式传 -BaseUrl {0}，或重新生成 manifest。" -f $manifestBase, $baseUrlTrimmed)
    }
}
else {
    Write-Host "未能从 manifest URL 推断 <base>/<id>/<version>/<file> 基址，跳过 -BaseUrl 一致性检查。" -ForegroundColor Yellow
}

$orphans = @(Get-ChildItem -LiteralPath $sourcePath -Recurse -File -Filter "*.zip" |
    Where-Object {
        -not $referencedByPath.ContainsKey([IO.Path]::GetFullPath($_.FullName).ToLowerInvariant())
    })
foreach ($orphan in $orphans) {
    Write-Host ("skip（未被 manifest 引用，不发布）：{0}" -f $orphan.FullName) -ForegroundColor DarkGray
}

$orderedFiles = @($referencedFiles | Sort-Object FullName) + @(Get-Item -LiteralPath $manifestPath)

$objects = @()
$totalBytes = 0L
foreach ($file in $orderedFiles) {
    $relative = $file.FullName.Substring($sourceFull.Length).TrimStart("\", "/") -replace "\\", "/"
    $key = if ($prefix) { "$prefix/$relative" } else { $relative }
    $sha256 = Get-FileSha256 $file.FullName
    $size = $file.Length
    $contentType = if ($file.Extension -eq ".json") { "application/json; charset=utf-8" } else { "application/zip" }
    $objects += [pscustomobject]@{
        File = $file.FullName
        Key = $key
        Size = $size
        Sha256 = $sha256
        ContentType = $contentType
        Url = "$origin/$key"
    }
    $totalBytes += $size
}

Write-Host ""
Write-Host ("publish source : {0}" -f $sourcePath)
Write-Host ("object prefix  : {0}" -f $(if ($prefix) { $prefix } else { "(root)" }))
Write-Host ("target base    : {0}" -f $baseUrlTrimmed)
Write-Host ("mode           : {0}" -f $(if ($Upload) { "UPLOAD（显式 -Upload）" } else { "DRY RUN（默认，不上传）" }))
if ($Upload) {
    Write-Host ("endpoint       : {0}" -f $uploadSettings.Endpoint)
    Write-Host ("bucket/region  : {0} / {1}" -f $uploadSettings.Bucket, $uploadSettings.Region)
    Write-Host ("credentials    : <set>（不回显）")
}
Write-Host ""

$index = 0
foreach ($object in $objects) {
    $index++
    Write-Host ("[{0}/{1}] key: {2}" -f $index, $objects.Count, $object.Key)
    Write-Host ("      size: {0}  sha256: {1}" -f $object.Size, $object.Sha256)
    Write-Host ("      url : {0}" -f $object.Url)
    if ($Upload) {
        $etag = Invoke-S3Put -EndpointUri $uploadSettings.Endpoint -BucketName $uploadSettings.Bucket `
            -ObjectKey $object.Key -FilePath $object.File -ContentType $object.ContentType `
            -Ak $uploadSettings.AccessKey -Sk $uploadSettings.SecretKey -RegionName $uploadSettings.Region
        Write-Host ("      PUT ok  ETag: {0}" -f $etag) -ForegroundColor Green
    }
}
Write-Host ""
Write-Host ("合计 {0} 个对象，{1} bytes" -f $objects.Count, $totalBytes)

if (-not $Upload) {
    Write-Host ""
    Write-Host "未上传（dry-run）。确认无误后加 -Upload 并提供 S3 凭证；默认不会执行任何网络写操作。"
    Write-Host "凭证 env：RAINS3_ACCESS_KEY / RAINS3_SECRET_KEY / RAINS3_ENDPOINT [/ RAINS3_REGION]"
}
else {
    Write-Host ""
    Write-Host ("已 PUT {0} 个对象到 bucket '{1}'。" -f $objects.Count, $uploadSettings.Bucket) -ForegroundColor Green
}
