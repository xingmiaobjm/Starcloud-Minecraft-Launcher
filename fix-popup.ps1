# 修复 Popup 初始化器中的注释问题

$files = @(
    "C:\Users\xingmiao\Documents\trae_projects\Stellaria\samples\Starcloud.Launcher\src\Starcloud.App\Views\Dialogs\UpdateDialog.cs",
    "C:\Users\xingmiao\Documents\trae_projects\Stellaria\samples\Starcloud.Launcher\src\Starcloud.App\Views\Dialogs\AnnouncementOverlay.cs"
)

foreach ($file in $files) {
    if (Test-Path $file) {
        $content = [System.IO.File]::ReadAllText($file, [System.Text.Encoding]::UTF8)
        
        # 修复 Popup 初始化器中的注释
        # 模式：new Popup { Child = mask, // 注释 };
        # 改为：new Popup { Child = mask }; // 注释
        $content = $content -replace 'new Popup \{ Child = (\w+), // ([^\}]+)\}', 'new Popup { Child = $1 }; // $2'
        
        # 修复空的 Popup 初始化器
        # new Popup { // 注释 };
        $content = $content -replace 'new Popup \{ // ([^\}]+)\}', 'new Popup(); // $1'
        
        [System.IO.File]::WriteAllText($file, $content, [System.Text.UTF8Encoding]::new($true))
        Write-Host "✓ Fixed: $([System.IO.Path]::GetFileName($file))" -ForegroundColor Green
    }
}

Write-Host "`n完成 Popup 语法修复" -ForegroundColor Cyan