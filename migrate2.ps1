# WinUI3 到 Avalonia 迁移脚本 - 第二轮

$rootPath = "C:\Users\xingmiao\Documents\trae_projects\Stellaria\samples\Starcloud.Launcher\src\Starcloud.App"

# 需要删除或注释的 Windows 特定命名空间
$windowsSpecificNamespaces = @(
    "using WinRT;",
    "using Windows.Foundation;",
    "using Windows.Foundation.Collections;",
    "using Windows.Graphics;",
    "using Windows.Graphics.Capture;",
    "using Windows.Graphics.DirectX;",
    "using Windows.Storage;",
    "using Windows.Storage.Pickers;",
    "using Windows.Storage.Streams;",
    "using Windows.System;",
    "using Windows.UI;",
    "using Windows.UI.Core;",
    "using Windows.Devices.Input;",
    "using Microsoft.UI;",
    "using Microsoft.UI.Composition;",
    "using Microsoft.UI.Composition.SystemBackdrops;",
    "using Microsoft.UI.Dispatching;",
    "using Microsoft.UI.Input;",
    "using Microsoft.UI.Text;",
    "using Microsoft.UI.Windowing;",
    "using Microsoft.Graphics.Canvas;",
    "using Microsoft.Graphics.Canvas.UI.Xaml;",
    "using Microsoft.Web.WebView2.Core;"
)

# 获取所有 .cs 文件
$files = Get-ChildItem -Path $rootPath -Recurse -Include "*.cs" | Where-Object { 
    $_.Name -notlike "*.g.cs" -and $_.Name -notlike "*.g.i.cs" -and $_.FullName -notlike "*\obj\*" -and $_.FullName -notlike "*\bin\*"
}

$totalFiles = $files.Count
$processedFiles = 0

Write-Host "第二轮迁移：处理 Windows 特定命名空间"
Write-Host "找到 $totalFiles 个 C# 文件"

foreach ($file in $files) {
    $processedFiles++
    Write-Host "[$processedFiles/$totalFiles] 处理: $($file.Name)"
    
    try {
        $content = [System.IO.File]::ReadAllText($file.FullName, [System.Text.Encoding]::UTF8)
        $originalContent = $content
        
        # 注释掉 Windows 特定的命名空间
        foreach ($ns in $windowsSpecificNamespaces) {
            if ($content -match [regex]::Escape($ns)) {
                $content = $content -replace [regex]::Escape($ns), "// $ns // TODO: Avalonia 迁移 - 需要替换或移除"
            }
        }
        
        # 如果内容有变化，写回文件
        if ($content -ne $originalContent) {
            [System.IO.File]::WriteAllText($file.FullName, $content, [System.Text.UTF8Encoding]::new($true))
            Write-Host "  ✓ 已更新" -ForegroundColor Green
        } else {
            Write-Host "  - 无需更改" -ForegroundColor Gray
        }
    }
    catch {
        Write-Host "  ✗ 错误: $_" -ForegroundColor Red
    }
}

Write-Host "`n完成！处理了 $processedFiles 个文件" -ForegroundColor Cyan