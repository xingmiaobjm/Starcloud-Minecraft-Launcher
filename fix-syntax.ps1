# 修复自动替换导致的语法错误

$rootPath = "C:\Users\xingmiao\Documents\trae_projects\Stellaria\samples\Starcloud.Launcher\src\Starcloud.App"

$files = Get-ChildItem -Path $rootPath -Recurse -Include "*.cs" | Where-Object { 
    $_.Name -notlike "*.g.cs" -and $_.FullName -notlike "*\obj\*" -and $_.FullName -notlike "*\bin\*"
}

Write-Host "修复语法错误"
$fixed = 0

foreach ($file in $files) {
    try {
        $content = [System.IO.File]::ReadAllText($file.FullName, [System.Text.Encoding]::UTF8)
        $original = $content
        
        # 修复分离的 using 语句
        $content = $content -replace "using ([A-Za-z\.]+);\s+\.\s*([A-Za-z\.]+);", "using `$1.`$2;"
        
        # 修复重复的 using Avalonia.Controls
        $content = $content -replace "using Avalonia\.Controls;\s+using Avalonia\.Controls;", "using Avalonia.Controls;"
        
        # 修复 await 表达式的问题（可能的模式）
        # 注意：这可能需要更细致的处理
        
        if ($content -ne $original) {
            [System.IO.File]::WriteAllText($file.FullName, $content, [System.Text.UTF8Encoding]::new($true))
            Write-Host "✓ $($file.Name)" -ForegroundColor Green
            $fixed++
        }
    }
    catch {
        Write-Host "✗ $($file.Name): $_" -ForegroundColor Red
    }
}

Write-Host "`n修复了 $fixed 个文件" -ForegroundColor Cyan