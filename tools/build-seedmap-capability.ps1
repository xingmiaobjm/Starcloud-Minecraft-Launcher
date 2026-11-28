# 打包种子地图能力模块（Android 原生引擎）并生成能力清单。
# 上传目标：RainS3 公共桶 starcloud 的 capabilities/ 前缀（见 docs/SEEDMAP.md）。
param(
    [string]$Version = "0.1.0",
    [string]$BaseUrl = "https://starcloud.cn-nb1.rains3.com/capabilities",
    [string]$Out = "releases/capabilities"
)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$outDir = Join-Path $root $Out
$versionDir = Join-Path $outDir "seedmap/$Version"
New-Item -ItemType Directory -Force -Path $versionDir | Out-Null

$targets = @(
    @{ Tag = "android-x86_64"; Abi = "x86_64"; Dir = "build/seedmap-android-x86_64" },
    @{ Tag = "android-arm64"; Abi = "arm64-v8a"; Dir = "build/seedmap-android-arm64-v8a" }
)

$platforms = [ordered]@{}
foreach ($t in $targets) {
    $so = Join-Path $root "$($t.Dir)/libseedmap.so"
    if (-not (Test-Path $so)) { throw "缺少 $so；请先按 docs/SEEDMAP.md 构建 Android 原生库" }

    $stage = Join-Path $env:TEMP "seedmap-cap-$($t.Tag)"
    if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
    $libDir = Join-Path $stage "lib/$($t.Abi)"
    New-Item -ItemType Directory -Force -Path $libDir | Out-Null
    Copy-Item $so $libDir

    $zip = Join-Path $versionDir "seedmap-$($t.Tag).zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Compress-Archive -Path (Join-Path $stage "*") -DestinationPath $zip

    $hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    $size = (Get-Item $zip).Length
    $url = "$BaseUrl/seedmap/$Version/seedmap-$($t.Tag).zip"
    $platforms[$t.Tag] = [ordered]@{
        url = $url
        sha256 = $hash
        size = $size
        archive = "zip"
        entry = "lib/$($t.Abi)/libseedmap.so"
    }
    Write-Host "built $zip ($size bytes)"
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
$manifestPath = Join-Path $outDir "manifest.json"
$manifest | ConvertTo-Json -Depth 8 | Set-Content $manifestPath -Encoding UTF8
Write-Host "manifest: $manifestPath"
Write-Host "upload: $($manifestPath -replace [regex]::Escape($root), '') + seedmap/$Version/*.zip -> $BaseUrl/"
