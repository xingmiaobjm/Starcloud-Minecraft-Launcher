# WinUI3 到 Avalonia 迁移脚本

$rootPath = "C:\Users\xingmiao\Documents\trae_projects\Stellaria\samples\Starcloud.Launcher\src\Starcloud.App"

# 命名空间映射
$namespaceMap = @{
    "using Microsoft.UI.Xaml;" = "using Avalonia.Controls;"
    "using Microsoft.UI.Xaml.Controls;" = "using Avalonia.Controls;"
    "using Microsoft.UI.Xaml.Input;" = "using Avalonia.Input;"
    "using Microsoft.UI.Xaml.Media;" = "using Avalonia.Media;"
    "using Microsoft.UI.Xaml.Media.Imaging;" = "using Avalonia.Media.Imaging;"
    "using Microsoft.UI.Xaml.Navigation;" = "using Avalonia.Controls;"
    "using Microsoft.UI.Xaml.Data;" = "using Avalonia.Data;"
    "using Microsoft.UI.Windowing;" = "using Avalonia.Controls;"
    "using Microsoft.UI.Composition;" = "using Avalonia.Media;"
    "using Microsoft.UI.Composition.SystemBackdrops;" = "using Avalonia.Media;"
    "using Microsoft.UI.Dispatching;" = "using Avalonia.Threading;"
    "using Microsoft.UI;" = "using Avalonia;"
    "using Windows.UI;" = "using Avalonia.Media;"
    "using Windows.Graphics;" = "using Avalonia;"
    "using Microsoft.UI.Text;" = "using Avalonia.Media;"
}

# 类型映射
$typeMap = @{
    ": Page" = ": UserControl"
    ": Window" = ": Window"
    "DependencyObject" = "AvaloniaObject"
    "DependencyProperty" = "AvaloniaProperty"
    "FrameworkElement" = "Control"
    "UIElement" = "Control"
    "RoutedEventArgs" = "RoutedEventArgs"
    "SelectionChangedEventArgs" = "SelectionChangedEventArgs"
    "TextChangedEventArgs" = "TextChangedEventArgs"
    "KeyRoutedEventArgs" = "KeyEventArgs"
    "PointerRoutedEventArgs" = "PointerEventArgs"
    "TappedRoutedEventArgs" = "TappedEventArgs"
    "RightTappedRoutedEventArgs" = "PointerPressedEventArgs"
    "DoubleTappedRoutedEventArgs" = "TappedEventArgs"
    "ItemClickEventArgs" = "RoutedEventArgs"
    "WindowActivatedEventArgs" = "EventArgs"
    "ElementTheme" = "ThemeVariant"
    "ListViewBase" = "ListBox"
    "ContainerContentChangingEventArgs" = "EventArgs"
}

# 获取所有 .cs 文件（排除生成的文件）
$files = Get-ChildItem -Path $rootPath -Recurse -Include "*.cs" | Where-Object { 
    $_.Name -notlike "*.g.cs" -and $_.Name -notlike "*.g.i.cs" -and $_.FullName -notlike "*\obj\*" -and $_.FullName -notlike "*\bin\*"
}

$totalFiles = $files.Count
$processedFiles = 0

Write-Host "找到 $totalFiles 个 C# 文件需要迁移"

foreach ($file in $files) {
    $processedFiles++
    Write-Host "[$processedFiles/$totalFiles] 处理: $($file.Name)"
    
    try {
        $content = [System.IO.File]::ReadAllText($file.FullName, [System.Text.Encoding]::UTF8)
        $originalContent = $content
        
        # 替换命名空间
        foreach ($kvp in $namespaceMap.GetEnumerator()) {
            $content = $content -replace [regex]::Escape($kvp.Key), $kvp.Value
        }
        
        # 替换类型
        foreach ($kvp in $typeMap.GetEnumerator()) {
            $content = $content -replace [regex]::Escape($kvp.Key), $kvp.Value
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