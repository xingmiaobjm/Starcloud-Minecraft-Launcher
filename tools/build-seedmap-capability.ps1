# 打包种子地图能力模块并生成/校验能力清单（schema 1）。
# 默认只写本地 releases/ 目录，不上传；上传见 tools/publish-capabilities.ps1。
#
# 构建：
#   pwsh -File tools/build-seedmap-capability.ps1 -Version 0.1.2
#   pwsh -File tools/build-seedmap-capability.ps1 -Version 0.1.2 -Platforms all
# 只校验本地 zip 与 manifest（不构建、不联网、不上传）：
#   pwsh -File tools/build-seedmap-capability.ps1 -Verify -Out releases/capabilities
[CmdletBinding(DefaultParameterSetName = "Build")]
param(
    [Parameter(ParameterSetName = "Build")]
    [string]$Version = "0.1.0",

    [Parameter(ParameterSetName = "Build")]
    [string]$BaseUrl = "https://starcloud.cn-nb1.rains3.com/capabilities",

    # 构建和校验共用：manifest 所在目录（构建时也是输出目录）。
    [string]$Out = "releases/capabilities",

    # 空 / auto = 只打包当前存在的平台产物；all = 六个平台缺一即失败；
    # 也可传具体标签，如 -Platforms android-arm64,win-x64。
    [Parameter(ParameterSetName = "Build")]
    [string[]]$Platforms = @(),

    [Parameter(ParameterSetName = "Build")]
    [switch]$Force,

    [Parameter(ParameterSetName = "Verify", Mandatory = $true)]
    [switch]$Verify,

    # 可选：显式指定 manifest 路径（相对仓库根目录或绝对路径）。
    [Parameter(ParameterSetName = "Verify")]
    [string]$Manifest,

    # 警告也视为失败（退出码 2）。
    [Parameter(ParameterSetName = "Verify")]
    [switch]$Strict
)

$ErrorActionPreference = "Stop"
$script:Root = Split-Path $PSScriptRoot -Parent
$script:Errors = 0
$script:Warnings = 0

Add-Type -AssemblyName System.IO.Compression | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem -ErrorAction SilentlyContinue | Out-Null

# 平台标签、归档内路径、本地产物候选路径（按顺序取第一个存在的）。
# Android 两个条目与已发布 manifest 完全一致；其余为 schema 1 的预留平台。
$script:Targets = @(
    [pscustomobject]@{
        Tag = "android-x86_64"; Entry = "lib/x86_64/libseedmap.so"
        Sources = @("build/seedmap-android-x86_64/libseedmap.so")
    }
    [pscustomobject]@{
        Tag = "android-arm64"; Entry = "lib/arm64-v8a/libseedmap.so"
        Sources = @("build/seedmap-android-arm64-v8a/libseedmap.so")
    }
    [pscustomobject]@{
        Tag = "win-x64"; Entry = "bin/win-x64/seedmap.dll"
        Sources = @(
            "build/seedmap-win/Release/seedmap.dll"
            "src/Starcloud.App/Assets/SeedMap/win-x64/seedmap.dll"
        )
    }
    [pscustomobject]@{
        Tag = "macos"; Entry = "bin/macos/libseedmap.dylib"
        Sources = @(
            "build/seedmap-macos/libseedmap.dylib"
            "src/Starcloud.App/Assets/SeedMap/macos/libseedmap.dylib"
        )
    }
    [pscustomobject]@{
        Tag = "linux"; Entry = "bin/linux-x64/libseedmap.so"
        Sources = @(
            "build/seedmap-linux-x64/libseedmap.so"
            "build/seedmap-linux/libseedmap.so"
            "src/Starcloud.App/Assets/SeedMap/linux-x64/libseedmap.so"
        )
    }
    [pscustomobject]@{
        Tag = "web-wasm"; Entry = "bin/web-wasm/seedmap.wasm"
        Sources = @("build/seedmap-wasm/seedmap.wasm")
    }
)

function Resolve-RepoPath {
    param([string]$Path)
    if ([IO.Path]::IsPathRooted($Path)) { return [IO.Path]::GetFullPath($Path) }
    return [IO.Path]::GetFullPath((Join-Path $script:Root $Path))
}

function Get-TargetSource {
    param($Target)
    foreach ($candidate in $Target.Sources) {
        $path = Resolve-RepoPath $candidate
        if (Test-Path -LiteralPath $path -PathType Leaf) { return $path }
    }
    return $null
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

function Get-JsonProperty {
    param($Object, [string]$Name)
    if ($null -eq $Object) { return $null }
    $property = $Object.PSObject.Properties[$Name]
    if ($null -eq $property) { return $null }
    return $property.Value
}

function Test-JsonProperty {
    param($Object, [string]$Name)
    return (($null -ne $Object) -and ($null -ne $Object.PSObject.Properties[$Name]))
}

function Add-Issue {
    param(
        [ValidateSet("ERROR", "WARN", "INFO")]
        [string]$Level,
        [string]$Scope,
        [string]$Message
    )
    $line = "[{0}] {1}: {2}" -f $Level, $Scope, $Message
    switch ($Level) {
        "ERROR" { $script:Errors++; Write-Host $line -ForegroundColor Red }
        "WARN"  { $script:Warnings++; Write-Host $line -ForegroundColor Yellow }
        default { Write-Host $line -ForegroundColor DarkGray }
    }
}

# 直接按目标 entry 路径写入 zip，避免 Compress-Archive 在 Windows 上生成
# lib\x86_64\... 这类反斜杠条目，保证 zip 内路径与 manifest entry 一致。
function New-CapabilityZip {
    param([string]$ZipPath, [string]$EntryName, [string]$SourcePath)

    if (Test-Path -LiteralPath $ZipPath) { Remove-Item -LiteralPath $ZipPath -Force }
    $sourceInfo = Get-Item -LiteralPath $SourcePath
    $zipStream = [IO.File]::Open($ZipPath, [IO.FileMode]::CreateNew)
    try {
        $archive = [System.IO.Compression.ZipArchive]::new(
            $zipStream, [System.IO.Compression.ZipArchiveMode]::Create, $true)
        try {
            $entry = $archive.CreateEntry($EntryName, [System.IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = $sourceInfo.LastWriteTime
            $entryStream = $entry.Open()
            try {
                $sourceStream = [IO.File]::OpenRead($SourcePath)
                try { $sourceStream.CopyTo($entryStream) }
                finally { $sourceStream.Dispose() }
            }
            finally { $entryStream.Dispose() }
        }
        finally { $archive.Dispose() }
    }
    finally { $zipStream.Dispose() }
}

function Get-ZipEntrySha256 {
    param([string]$ZipPath, [string]$EntryName)
    $archive = [System.IO.Compression.ZipFile]::OpenRead($ZipPath)
    try {
        $entry = $archive.GetEntry($EntryName)
        if ($null -eq $entry) { return $null }
        # 解压并哈希：同时让 .NET 校验条目 CRC，确认归档内容与源文件一致。
        $stream = $entry.Open()
        $sha = [Security.Cryptography.SHA256]::Create()
        try {
            return ([BitConverter]::ToString($sha.ComputeHash($stream)) -replace "-", "").ToLowerInvariant()
        }
        finally {
            $sha.Dispose()
            $stream.Dispose()
        }
    }
    finally { $archive.Dispose() }
}

function Select-BuildTargets {
    param([string[]]$Requested)

    # -File 调用时 "-Platforms a,b,c" 会作为单个字符串传入；这里同时支持
    # 数组（PowerShell 内调用）和逗号/分号分隔的单个字符串。
    $requestedTags = @()
    foreach ($item in @($Requested)) {
        if ($null -eq $item) { continue }
        foreach ($part in ([string]$item -split "[,;]")) {
            $trimmed = $part.Trim()
            if ($trimmed) { $requestedTags += $trimmed }
        }
    }

    $all = @($script:Targets)
    $auto = ($requestedTags.Count -eq 0) -or
            (($requestedTags.Count -eq 1) -and ($requestedTags[0] -in @("auto", "")))
    if ($auto) {
        $selected = @()
        foreach ($target in $all) {
            if ($null -ne (Get-TargetSource $target)) {
                $selected += $target
            }
            else {
                Write-Host ("跳过 {0}：未找到 {1}" -f $target.Tag, ($target.Sources -join " 或 ")) -ForegroundColor DarkGray
            }
        }
        return $selected
    }

    if ($requestedTags -contains "all") {
        $missing = @()
        foreach ($target in $all) {
            if ($null -eq (Get-TargetSource $target)) {
                $missing += ("{0} ({1})" -f $target.Tag, ($target.Sources -join " 或 "))
            }
        }
        if ($missing.Count -gt 0) {
            throw ("-Platforms all 要求六个平台产物齐全，缺少：`n  " + ($missing -join "`n  "))
        }
        return $all
    }

    $selected = @()
    foreach ($tag in $requestedTags) {
        $target = $all | Where-Object { $_.Tag -eq $tag } | Select-Object -First 1
        if ($null -eq $target) {
            throw ("未知平台标签 '{0}'；支持：{1}" -f $tag, (($all.Tag) -join ", "))
        }
        if ($null -eq (Get-TargetSource $target)) {
            throw ("缺少 {0} 的产物：{1}" -f $tag, ($target.Sources -join " 或 "))
        }
        if ($selected.Tag -notcontains $tag) { $selected += $target }
    }
    return $selected
}

function Invoke-Build {
    if ($Version -notmatch "^[0-9A-Za-z][0-9A-Za-z._-]{0,63}$" -or $Version -in @(".", "..")) {
        throw "非法的 -Version '$Version'：只允许字母数字和 . _ -，且不能是 . 或 .."
    }

    $BaseUrl = $BaseUrl.TrimEnd("/")
    $baseUri = $null
    try { $baseUri = [Uri]$BaseUrl } catch { }
    if (($null -eq $baseUri) -or (-not $baseUri.IsAbsoluteUri) -or ($baseUri.Scheme -notin @("http", "https"))) {
        throw "非法的 -BaseUrl '$BaseUrl'：必须是 http/https 绝对地址"
    }

    $outDir = Resolve-RepoPath $Out
    $versionDir = Join-Path (Join-Path $outDir "seedmap") $Version
    $manifestPath = Join-Path $outDir "manifest.json"

    if (-not $Force) {
        if (Test-Path -LiteralPath $manifestPath) {
            throw "已存在 $manifestPath；发布产物不可变，请换 -Version 或显式 -Force（会覆盖清单）"
        }
        if (Test-Path -LiteralPath $versionDir) {
            throw "已存在 $versionDir；请换 -Version 或显式 -Force（会覆盖同版本 zip）"
        }
    }

    $targets = @(Select-BuildTargets $Platforms)
    if ($targets.Count -eq 0) {
        throw "没有任何平台产物可打包；先按 docs/SEEDMAP.md 构建 libseedmap"
    }

    New-Item -ItemType Directory -Force -Path $versionDir | Out-Null

    $platforms = [ordered]@{}
    $rows = @()
    foreach ($target in $targets) {
        $sourcePath = Get-TargetSource $target
        if ($null -eq $sourcePath) {
            throw ("缺少 {0} 的产物：{1}" -f $target.Tag, ($target.Sources -join " 或 "))
        }
        $zipPath = Join-Path $versionDir ("seedmap-{0}.zip" -f $target.Tag)
        New-CapabilityZip -ZipPath $zipPath -EntryName $target.Entry -SourcePath $sourcePath

        if (-not (Test-Path -LiteralPath $zipPath -PathType Leaf)) {
            throw "打包失败：没有生成 $zipPath"
        }
        $sourceHash = Get-FileSha256 $sourcePath
        $extractedHash = Get-ZipEntrySha256 -ZipPath $zipPath -EntryName $target.Entry
        if ($null -eq $extractedHash) {
            throw "打包自检失败：$zipPath 中找不到 $($target.Entry)"
        }
        if ($extractedHash -ne $sourceHash) {
            throw "打包自检失败：解压后 SHA-256 与源文件不一致（$zipPath）"
        }
        $hash = Get-FileSha256 $zipPath
        $size = (Get-Item -LiteralPath $zipPath).Length
        $url = "{0}/seedmap/{1}/seedmap-{2}.zip" -f $BaseUrl, $Version, $target.Tag

        $platforms[$target.Tag] = [ordered]@{
            url = $url
            sha256 = $hash
            size = $size
            archive = "zip"
            entry = $target.Entry
        }
        $rows += [pscustomobject]@{
            Platform = $target.Tag
            Entry = $target.Entry
            Size = $size
            Sha256 = $hash
        }
        Write-Host ("built {0} ({1} bytes)" -f $zipPath, $size)
    }

    $manifest = [ordered]@{
        schema = 1
        capabilities = @(
            [ordered]@{
                id = "seedmap"
                name = "种子地图"
                version = $Version
                platforms = $platforms
            }
        )
    }
    $json = $manifest | ConvertTo-Json -Depth 8
    # 显式 UTF-8 BOM：与已发布 manifest 的编码保持一致。
    [IO.File]::WriteAllText($manifestPath, $json, [System.Text.UTF8Encoding]::new($true))

    Write-Host ""
    Write-Host ("{0,-20} {1,10}  {2}" -f "platform", "size", "sha256")
    foreach ($row in $rows) {
        Write-Host ("{0,-20} {1,10}  {2}" -f $row.Platform, $row.Size, $row.Sha256)
    }
    Write-Host ""
    Write-Host "manifest: $manifestPath"
    Write-Host "未上传。校验：pwsh -File tools/build-seedmap-capability.ps1 -Verify -Out $Out"
    Write-Host "发布预演：pwsh -File tools/publish-capabilities.ps1 -Source $Out"
}

function Invoke-Verify {
    param([string]$ManifestPath, [switch]$StrictVerify)

    if ([string]::IsNullOrWhiteSpace($ManifestPath)) {
        $ManifestPath = Join-Path (Resolve-RepoPath $Out) "manifest.json"
    }
    else {
        $ManifestPath = Resolve-RepoPath $ManifestPath
    }
    if (-not (Test-Path -LiteralPath $ManifestPath -PathType Leaf)) {
        throw "找不到 manifest：$ManifestPath"
    }
    $outDir = Split-Path -Parent ([IO.Path]::GetFullPath($ManifestPath))
    Write-Host "verify manifest: $ManifestPath"
    Write-Host "verify root:     $outDir"
    Write-Host ""

    try {
        $manifest = Get-Content -LiteralPath $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    }
    catch {
        throw "manifest 不是合法 JSON：$($_.Exception.Message)"
    }

    $schema = Get-JsonProperty $manifest "schema"
    if ($null -eq $schema) { Add-Issue ERROR "manifest" "缺少 schema" }
    elseif ("$schema" -ne "1") { Add-Issue ERROR "manifest" "schema=$schema，仅支持 1" }

    $capabilities = Get-JsonProperty $manifest "capabilities"
    if ($null -eq $capabilities -or @($capabilities).Count -eq 0) {
        Add-Issue ERROR "manifest" "capabilities 为空"
        $capabilities = @()
    }

    $knownTags = @($script:Targets.Tag)
    $expectedFiles = @{}
    $platformCount = 0
    $seenCapIds = @{}
    $presentTags = @{}
    $rows = @()

    foreach ($capability in @($capabilities)) {
        $capId = [string](Get-JsonProperty $capability "id")
        $capName = [string](Get-JsonProperty $capability "name")
        $capVersion = [string](Get-JsonProperty $capability "version")
        $scope = if ($capId) { $capId } else { "<missing-id>" }

        if ([string]::IsNullOrWhiteSpace($capId)) {
            Add-Issue ERROR "manifest" "能力缺少 id"
        }
        elseif ($capId -notmatch "^[a-z0-9][a-z0-9._-]*$") {
            Add-Issue ERROR $scope "id 只允许小写字母数字和 . _ -"
        }
        elseif ($seenCapIds.ContainsKey($capId)) {
            Add-Issue ERROR $scope "重复的能力 id"
        }
        else { $seenCapIds[$capId] = $true }

        if ([string]::IsNullOrWhiteSpace($capName)) { Add-Issue WARN $scope "缺少 name" }
        if ([string]::IsNullOrWhiteSpace($capVersion)) {
            Add-Issue ERROR $scope "缺少 version"
        }
        elseif ($capVersion -notmatch "^[0-9A-Za-z][0-9A-Za-z._-]{0,63}$" -or $capVersion -in @(".", "..")) {
            Add-Issue ERROR $scope "非法 version '$capVersion'"
        }

        $platforms = Get-JsonProperty $capability "platforms"
        if ($null -eq $platforms -or @($platforms.PSObject.Properties).Count -eq 0) {
            Add-Issue ERROR $scope "platforms 为空"
            continue
        }

        $capHosts = @{}
        foreach ($property in @($platforms.PSObject.Properties)) {
            $tag = $property.Name
            $platform = $property.Value
            $platformScope = "$capId/$capVersion/$tag"
            $platformCount++
            $presentTags[$tag] = $true
            $status = "OK"
            $actualHash = "-"
            $actualSizeText = "-"
            $localPath = $null

            if ($knownTags -notcontains $tag) {
                Add-Issue WARN $platformScope "未知平台标签（schema 未登记）；仍校验文件"
            }

            $url = [string](Get-JsonProperty $platform "url")
            $sha256 = [string](Get-JsonProperty $platform "sha256")
            $sizeValue = Get-JsonProperty $platform "size"
            $archive = [string](Get-JsonProperty $platform "archive")
            $entry = [string](Get-JsonProperty $platform "entry")

            $missing = @()
            foreach ($field in @("url", "sha256", "size", "archive", "entry")) {
                if (-not (Test-JsonProperty $platform $field)) { $missing += $field }
            }
            if ($missing.Count -gt 0) {
                Add-Issue ERROR $platformScope ("缺少字段：" + ($missing -join ", "))
                $status = "FAIL"
            }

            if ([string]::IsNullOrWhiteSpace($sha256) -or $sha256 -notmatch "^[0-9a-fA-F]{64}$") {
                Add-Issue ERROR $platformScope "sha256 必须是 64 位十六进制"
                $status = "FAIL"
            }
            elseif ($sha256 -cne $sha256.ToLowerInvariant()) {
                Add-Issue WARN $platformScope "sha256 不是小写；建议统一小写"
            }

            $size = 0L
            $sizeOk = $false
            if ($null -ne $sizeValue) {
                try {
                    $size = [int64]$sizeValue
                    $sizeOk = ($size -gt 0)
                }
                catch { $sizeOk = $false }
            }
            if (-not $sizeOk) {
                Add-Issue ERROR $platformScope "size 必须是正整数"
                $status = "FAIL"
            }

            if ($archive -ne "zip") {
                Add-Issue ERROR $platformScope "archive='$archive'，当前安装器只支持 zip"
                $status = "FAIL"
            }

            if ([string]::IsNullOrWhiteSpace($entry) -or
                $entry.StartsWith("/") -or $entry.StartsWith("\") -or
                $entry -match "(^|[/\\])\.\.([/\\]|$)" -or
                $entry -match "^[A-Za-z]:") {
                Add-Issue ERROR $platformScope "entry 必须是归档内的相对路径：'$entry'"
                $status = "FAIL"
            }
            elseif ($entry.Contains("\")) {
                Add-Issue WARN $platformScope "manifest entry 使用反斜杠；约定为正斜杠"
            }

            $uri = $null
            try { $uri = [Uri]$url } catch { }
            if (($null -eq $uri) -or (-not $uri.IsAbsoluteUri) -or ($uri.Scheme -notin @("http", "https"))) {
                Add-Issue ERROR $platformScope "url 必须是 http/https 绝对地址：'$url'"
                $status = "FAIL"
            }
            else {
                $capHosts[$uri.Host] = $true
            }

            $fileName = ""
            if ($null -ne $uri) {
                $fileName = [IO.Path]::GetFileName([Uri]::UnescapeDataString($uri.AbsolutePath))
            }
            if ([string]::IsNullOrWhiteSpace($fileName)) {
                Add-Issue ERROR $platformScope "url 未指向具体文件"
                $status = "FAIL"
            }
            elseif ($null -ne $uri) {
                $segments = @($uri.AbsolutePath.Trim("/") -split "/")
                if ($segments.Count -ge 3) {
                    $urlId = $segments[$segments.Count - 3]
                    $urlVersion = $segments[$segments.Count - 2]
                    if (($urlId -ne $capId) -or ($urlVersion -ne $capVersion)) {
                        Add-Issue WARN $platformScope "url 路径不是 <id>/<version>/<file> 约定"
                    }
                }
            }

            if ($capId -and $capVersion -and $fileName) {
                $localPath = Join-Path (Join-Path (Join-Path $outDir $capId) $capVersion) $fileName
                $expectedFiles[[IO.Path]::GetFullPath($localPath).ToLowerInvariant()] = $true
                if (-not (Test-Path -LiteralPath $localPath -PathType Leaf)) {
                    Add-Issue ERROR $platformScope "缺少本地文件：$localPath"
                    $status = "FAIL"
                }
                else {
                    $actualHash = Get-FileSha256 $localPath
                    $actualSize = (Get-Item -LiteralPath $localPath).Length
                    $actualSizeText = $actualSize
                    if (($sha256 -match "^[0-9a-fA-F]{64}$") -and ($actualHash -ne $sha256.ToLowerInvariant())) {
                        Add-Issue ERROR $platformScope "sha256 不匹配：manifest=$($sha256.ToLowerInvariant()) actual=$actualHash"
                        $status = "FAIL"
                    }
                    if ($sizeOk -and ($actualSize -ne $size)) {
                        Add-Issue ERROR $platformScope "size 不匹配：manifest=$size actual=$actualSize"
                        $status = "FAIL"
                    }

                    # 即使 manifest 字段有问题，zip 是否可解压/entry 是否存在仍值得报告。
                    try {
                        $zip = [System.IO.Compression.ZipFile]::OpenRead($localPath)
                        try {
                            $entries = @($zip.Entries)
                            if ($entries.Count -eq 0) {
                                Add-Issue ERROR $platformScope "zip 为空"
                                $status = "FAIL"
                            }
                            $names = @{}
                            $byNormalized = @{}
                            foreach ($zipEntry in $entries) {
                                $name = $zipEntry.FullName
                                if ($names.ContainsKey($name)) {
                                    Add-Issue ERROR $platformScope "zip 内重复条目：$name"
                                    $status = "FAIL"
                                }
                                else { $names[$name] = $true }

                                $normalized = $name -replace "\\", "/"
                                if ($normalized.StartsWith("/") -or
                                    $normalized -match "(^|/)\.\.(/|$)" -or
                                    $normalized -match "^[A-Za-z]:") {
                                    Add-Issue ERROR $platformScope "zip 内非法路径：$name"
                                    $status = "FAIL"
                                }
                                if (-not $byNormalized.ContainsKey($normalized)) {
                                    $byNormalized[$normalized] = $zipEntry
                                }
                            }

                            if ($entry -and -not $names.ContainsKey($entry)) {
                                if ($byNormalized.ContainsKey($entry)) {
                                    Add-Issue WARN $platformScope "zip 条目使用反斜杠（$($byNormalized[$entry].FullName)）；与 manifest entry '$entry' 不一致，建议用本脚本重打包"
                                    if ($status -eq "OK") { $status = "WARN" }
                                }
                                else {
                                    Add-Issue ERROR $platformScope "zip 内缺少 entry：$entry"
                                    $status = "FAIL"
                                }
                            }

                            if ($entry -and $byNormalized.ContainsKey($entry)) {
                                $zipEntry = $byNormalized[$entry]
                                if ($zipEntry.Length -le 0) {
                                    Add-Issue ERROR $platformScope "entry 是空文件：$entry"
                                    $status = "FAIL"
                                }
                                else {
                                    $stream = $zipEntry.Open()
                                    try {
                                        $buffer = New-Object byte[] 81920
                                        while ($stream.Read($buffer, 0, $buffer.Length) -gt 0) { }
                                    }
                                    finally { $stream.Dispose() }
                                }
                            }
                        }
                        finally { $zip.Dispose() }
                    }
                    catch {
                        Add-Issue ERROR $platformScope "无法读取 zip：$($_.Exception.Message)"
                        $status = "FAIL"
                    }
                }
            }

            if (($status -eq "OK") -and ($entry -and $entry.Contains("\"))) { $status = "WARN" }

            $rows += [pscustomobject]@{
                Platform = $platformScope
                Size = $actualSizeText
                Sha256 = $actualHash
                Status = $status
            }
        }

        if ($capHosts.Keys.Count -gt 1) {
            Add-Issue WARN $scope ("同一能力混用了多个源主机：" + (($capHosts.Keys | Sort-Object) -join ", ") + "；本地/正式源不要混用")
        }
    }

    Write-Host ("{0,-44} {1,10}  {2}  {3}" -f "platform", "size", "sha256", "status")
    foreach ($row in $rows) {
        Write-Host ("{0,-44} {1,10}  {2}  {3}" -f $row.Platform, $row.Size, $row.Sha256, $row.Status)
    }
    Write-Host ""

    if (Test-Path -LiteralPath $outDir) {
        $referenced = @{}
        foreach ($path in $expectedFiles.Keys) { $referenced[$path] = $true }
        Get-ChildItem -LiteralPath $outDir -Recurse -File -Filter "*.zip" -ErrorAction SilentlyContinue | ForEach-Object {
            $full = [IO.Path]::GetFullPath($_.FullName).ToLowerInvariant()
            if (-not $referenced.ContainsKey($full)) {
                Add-Issue WARN "orphan" "未被 manifest 引用的 zip：$($_.FullName)"
            }
        }
    }

    $coveredTags = @($presentTags.Keys | Sort-Object)
    $missingTags = @($knownTags | Where-Object { -not $presentTags.ContainsKey($_) })
    Write-Host ("平台覆盖：{0}" -f $($coveredTags -join ", "))
    if ($missingTags.Count -gt 0) {
        Write-Host ("未包含：{0}（构建时用 -Platforms all 可强制齐全）" -f ($missingTags -join ", ")) -ForegroundColor DarkYellow
    }
    Write-Host ("校验完成：{0} 个平台，{1} 个错误，{2} 个警告" -f $platformCount, $script:Errors, $script:Warnings)
    if ($script:Errors -gt 0) { exit 1 }
    if ($StrictVerify -and $script:Warnings -gt 0) { exit 2 }
    exit 0
}

if ($PSCmdlet.ParameterSetName -eq "Verify") {
    Invoke-Verify -ManifestPath $Manifest -StrictVerify:$Strict
}
else {
    Invoke-Build
}
