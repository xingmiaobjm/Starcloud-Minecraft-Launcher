# 最终修复脚本 - 清理所有语法问题

$rootPath = "C:\Users\xingmiao\Documents\trae_projects\Stellaria\samples\Starcloud.Launcher\src\Starcloud.App"

$files = Get-ChildItem -Path $rootPath -Recurse -Include "*.cs" | Where-Object { 
    $_.Name -notlike "*.g.cs" -and $_.FullName -notlike "*\obj\*" -and $_.FullName -notlike "*\bin\*"
}

$fixed = 0
Write-Host "开始最终修复..." -ForegroundColor Cyan

foreach ($file in $files) {
    try {
        $content = [System.IO.File]::ReadAllText($file.FullName, [System.Text.Encoding]::UTF8)
        $original = $content
        
        # 1. 修复嵌套注释问题
        # /* /* InfoBarSeverity */.Error */ → // InfoBarSeverity.Error
        $content = $content -replace '/\* /\* InfoBarSeverity \*/\.([\w]+) \*/', '// InfoBarSeverity.$1'
        
        # /* InfoBarSeverity */.Informational → // InfoBarSeverity.Informational
        $content = $content -replace '/\* InfoBarSeverity \*/\.([\w]+)', '// InfoBarSeverity.$1'
        
        # 2. 修复字符串插值中的路径分隔符问题
        # 查找 {file.Name/.ToString()} 模式
        $content = $content -replace '\{([^}]+)\.([^}]+)/([^}]+)\}', '{$1_$2_$3}'
        
        # 3. 修复方法调用中的多余注释
        # method(param, /* comment */.Value) → method(param) // comment
        $content = $content -replace ',\s*/\*\s*([^*]+)\s*\*/\.(\w+)\)', ') // $1'
        
        # 4. 修复 ShowAsync 调用 - WinUI3 使用 XamlRoot，Avalonia 需要 Window
        # ShowAsync(XamlRoot) → ShowAsync(owner)
        $content = $content -replace 'ShowAsync\([\w\.]+XamlRoot\)', 'ShowAsync(owner)'
        $content = $content -replace 'ShowAsync\(this\.XamlRoot\)', 'ShowAsync(this)'
        
        # 5. 修复 await result is DialogResult.Primary 模式
        # await 后的 is 模式匹配
        $content = $content -replace 'await\s+(\w+)\s+is\s+DialogResult\.(\w+)', 'await $1 == DialogResult.$2'
        
        if ($content -ne $original) {
            [System.IO.File]::WriteAllText($file.FullName, $content, [System.Text.UTF8Encoding]::new($true))
            Write-Host "  ✓ $($file.Name)" -ForegroundColor Green
            $fixed++
        }
    }
    catch {
        Write-Host "  ✗ $($file.Name): $_" -ForegroundColor Red
    }
}

Write-Host "`n修复了 $fixed 个文件" -ForegroundColor Cyan