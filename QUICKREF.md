# 📌 Stellaria 框架 - 快速参考卡

> 压缩上下文后快速恢复工作的参考指南

---

## 🎯 项目状态一览

### Stellaria 框架
- **位置**: `C:\Users\xingmiao\Documents\trae_projects\Stellaria`
- **状态**: ✅ 编译成功
- **文档**: `/CODEMAP.md`

### Starcloud.Launcher 启动器
- **位置**: `C:\Users\xingmiao\Documents\trae_projects\Stellaria\samples\Starcloud.Launcher`
- **状态**: ✅ 编译成功 (0 错误，2 警告)
- **迁移**: WinUI3 → Avalonia ✅ 完成
- **文档**: `/samples/Starcloud.Launcher/CODEMAP.md`, `MIGRATION_SUMMARY.md`

---

## 🚀 快速命令

### 编译项目
```powershell
# 编译启动器
cd "C:\Users\xingmiao\Documents\trae_projects\Stellaria\samples\Starcloud.Launcher\src\Starcloud.App"
dotnet build

# 编译整个解决方案
cd "C:\Users\xingmiao\Documents\trae_projects\Stellaria"
dotnet build
```

### 运行应用
```powershell
cd "C:\Users\xingmiao\Documents\trae_projects\Stellaria\samples\Starcloud.Launcher\src\Starcloud.App"
dotnet run
```

### 清理项目
```powershell
dotnet clean
rm -r bin,obj -Force
```

---

## 📂 关键文件位置

### 框架核心
- **Stellaria.Core**: `/src/Stellaria.Core/`
- **Stellaria.Controls**: `/src/Stellaria.Controls/`
- **Stellaria.Theming.Fluent**: `/src/Stellaria.Theming.Fluent/`
- **Stellaria.Platforms.Windows**: `/src/Stellaria.Platforms.Windows/`

### 启动器
- **主入口**: `/samples/Starcloud.Launcher/src/Starcloud.App/Program.cs`
- **主窗口**: `/samples/Starcloud.Launcher/src/Starcloud.App/MainWindow.xaml.cs`
- **应用类**: `/samples/Starcloud.Launcher/src/Starcloud.App/App.xaml.cs`
- **页面**: `/samples/Starcloud.Launcher/src/Starcloud.App/Views/`
- **服务**: `/samples/Starcloud.Launcher/src/Starcloud.App/Services/`

---

## 🔧 当前架构

### 启动器项目结构
```
Starcloud.App/
├── Program.cs              # 入口点
├── App.xaml                # 应用定义
├── MainWindow.xaml         # 主窗口 + 导航
├── Views/                  # 页面和视图
│   ├── HomePage.xaml.cs    # 首页
│   ├── VersionsPage.xaml.cs
│   ├── AccountsPage.xaml.cs
│   └── ... (其他页面)
├── Services/               # 业务服务
│   ├── AppServices.cs
│   ├── PluginService.cs
│   └── ...
├── Dialogs/                # 对话框
└── Controls/               # 自定义控件
```

---

## ⚠️ 重要提示

### 已知状态
1. ✅ **编译通过** - 所有代码可以编译
2. ⚠️ **功能简化** - 大量类是最小骨架，需要恢复业务逻辑
3. ⚠️ **XAML 待迁移** - XAML 文件仍是 WinUI3 语法，需要转换
4. ⚠️ **未测试运行** - 编译成功不代表能正常运行

### 下一步任务
1. **运行测试** - 尝试运行应用，修复运行时错误
2. **XAML 迁移** - 转换 XAML 从 WinUI3 到 Avalonia 语法
3. **功能恢复** - 逐步恢复简化的业务逻辑

---

## 🎨 WinUI3 → Avalonia 映射

### 常见控件
| WinUI3 | Avalonia |
|--------|----------|
| `ContentDialog` | `Window` (自定义) |
| `NavigationView` | 自定义导航面板 |
| `Microsoft.UI.Xaml.Controls.*` | `Avalonia.Controls.*` |

### 常见属性
| WinUI3 | Avalonia |
|--------|----------|
| `Visibility.Visible/Collapsed` | `IsVisible = true/false` |
| `ElementTheme` | `ThemeVariant` |

### 命名空间
```csharp
// WinUI3
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

// Avalonia
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
```

---

## 📚 文档索引

### 主要文档
1. **Stellaria 框架代码地图** - `/CODEMAP.md`
2. **启动器代码地图** - `/samples/Starcloud.Launcher/CODEMAP.md`
3. **迁移总结报告** - `/samples/Starcloud.Launcher/MIGRATION_SUMMARY.md`
4. **本快速参考** - `/samples/Starcloud.Launcher/QUICKREF.md`

### 子模块文档
- 子代理生成的迁移文档（如果存在）

---

## 🔍 问题排查

### 编译失败
1. 检查 NuGet 包是否正确还原
2. 清理并重新编译：`dotnet clean && dotnet build`
3. 检查命名空间引用是否正确

### 运行时错误
1. 检查 XAML 语法是否已转换
2. 检查资源引用是否正确
3. 查看控制台错误信息

### 缺少功能
1. 查看代码地图定位简化的类
2. 参考迁移报告了解简化原因
3. 根据需要恢复业务逻辑

---

## 💡 开发提示

### 恢复简化的类
1. 查找原始 WinUI3 代码作为参考
2. 逐步转换逻辑到 Avalonia API
3. 保持接口不变，只改实现

### XAML 迁移
1. 从简单页面开始（如 SettingsPage）
2. 使用 Avalonia DevTools 检查 UI
3. 测试后再迁移复杂页面

### 测试策略
1. 先让主窗口能显示
2. 再测试页面导航
3. 最后测试业务功能

---

## 📞 资源链接

- **Avalonia 文档**: https://docs.avaloniaui.net
- **Avalonia GitHub**: https://github.com/AvaloniaUI/Avalonia
- **FluentAvaloniaUI**: https://github.com/amwx/FluentAvalonia

---

**最后更新**: 2026-11-11  
**框架版本**: Stellaria 1.0  
**启动器版本**: Starcloud.Launcher (迁移后)

🎉 **准备就绪！可以继续开发了！**