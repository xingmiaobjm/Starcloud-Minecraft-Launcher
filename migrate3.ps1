# 第三轮：更深层次的类型替换

$rootPath = "C:\Users\xingmiao\Documents\trae_projects\Stellaria\samples\Starcloud.Launcher\src\Starcloud.App"

# 更多类型映射
$replacements = @{
    # 布局相关
    "Microsoft.UI.Xaml.Thickness" = "Avalonia.Thickness"
    "Microsoft.UI.Xaml.CornerRadius" = "Avalonia.CornerRadius"
    "Microsoft.UI.Xaml.GridLength" = "Avalonia.Controls.GridLength"
    
    # 画刷和颜色
    "Microsoft.UI.Xaml.Media.SolidColorBrush" = "Avalonia.Media.SolidColorBrush"
    "Microsoft.UI.Xaml.Media.Brush" = "Avalonia.Media.IBrush"
    "Microsoft.UI.Xaml.Media.ImageBrush" = "Avalonia.Media.ImageBrush"
    "Microsoft.UI.Xaml.Media.LinearGradientBrush" = "Avalonia.Media.LinearGradientBrush"
    "Windows.UI.Color" = "Avalonia.Media.Color"
    
    # 输入相关
    "Microsoft.UI.Xaml.Input.KeyboardAccelerator" = "Avalonia.Input.KeyGesture"
    "Microsoft.UI.Xaml.Input.Pointer" = "Avalonia.Input.Pointer"
    
    # 导航
    "Microsoft.UI.Xaml.Navigation.NavigationEventArgs" = "Avalonia.Interactivity.RoutedEventArgs"
    
    # 数据
    "Microsoft.UI.Xaml.Data.Binding" = "Avalonia.Data.Binding"
    
    # Visibility
    "Microsoft.UI.Xaml.Visibility" = "bool"
    "Visibility.Visible" = "true"
    "Visibility.Collapsed" = "false"
}

$files = Get-ChildItem -Path $rootPath -Recurse -Include "*.cs" | Where-Object { 
    $_.Name -notlike "*.g.cs" -and $_.Name -notlike "*.g.i.cs" -and 
    $_.FullName -notlike "*\obj\*" -and $_.FullName -notlike "*\bin\*"
}

Write-Host "第三轮迁移：深层类型替换"
Write-Host "找到 $($files.Count) 个文件"

$count = 0
foreach ($file in $files) {
    $count++
    Write-Progress -Activity "迁移中" -Status "$count/$($files.Count)" -PercentComplete ($count * 100 / $files.Count)
    
    try {
        $content = [System.IO.File]::ReadAllText($file.FullName, [System.Text.Encoding]::UTF8)
        $originalContent = $content
        
        foreach ($kvp in $replacements.GetEnumerator()) {
            $content = $content -replace [regex]::Escape($kvp.Key), $kvp.Value
        }
        
        if ($content -ne $originalContent) {
            [System.IO.File]::WriteAllText($file.FullName, $content, [System.Text.UTF8Encoding]::new($true))
        }
    }
    catch {
        Write-Host "错误: $($file.Name) - $_" -ForegroundColor Red
    }
}

Write-Host "完成第三轮迁移" -ForegroundColor Green