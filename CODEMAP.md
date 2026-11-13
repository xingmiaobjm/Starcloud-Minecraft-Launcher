# Starcloud.Launcher 代码地图

## 📋 项目概览

**Starcloud.Launcher** 正在将现有 .NET WinUI3 启动器迁移到 Avalonia + Stellaria。真实业务已恢复多项，但页面、材质、插件集成和跨平台验收仍未完成，不能视为迁移完成。

当前恢复状态、真实实现入口、验证报告和已知缺口以仓库根目录 `CODEMAP.md` 的 “Verified recovery update — 2026-11-12” 为准。以下内容是历史结构索引，不能据此判断功能已完成或已接入主窗口。

本轮首页编辑入口：`Views/HomePage.xaml[.cs]`、`Controls/CardGridPanel.cs`、`CardEditOverlay.cs`、`ToolboxPanel.cs`、`CardThumbnail.cs`、`HomeOptionalCardFactory.cs`、`Dialogs/ToolboxWindow.xaml[.cs]`。版本行缩放在 `Controls/LocalVersionRow.xaml[.cs]`。Windows App 回归目前为 **100 通过，0 失败，0 跳过**；报告位于根目录 `tests/Starcloud.App.Tests/TestResults/windows-home-parity-final.trx`。无界面测试通过不代表各平台视觉一致。

### 项目结构
```
Starcloud.Launcher/
├── src/
│   ├── Starcloud.App/          # 主应用程序
│   └── Starcloud.Core/         # 核心业务逻辑
```

---

## 🏗️ Starcloud.App 架构

### 核心入口点

**Program.cs**
```csharp
// 应用程序入口
public static void Main(string[] args) 
    => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
```

**App.xaml.cs**
- 应用程序生命周期管理
- 初始化 MainWindow

**MainWindow.xaml.cs**
- 主窗口
- 导航管理
- 页面切换逻辑

---

## 📁 目录结构详解

### `/Views` - 视图层

#### 主要页面
- **HomePage.xaml.cs** - 首页（启动游戏、快速访问）
- **VersionsPage.xaml.cs** - 版本管理页面
- **AccountsPage.xaml.cs** - 账号管理页面
- **DownloadPage.xaml.cs** - 下载管理页面
- **SettingsPage.xaml.cs** - 设置页面
- **FriendsPage.xaml.cs** - 好友系统
- **RoomsPage.xaml.cs** - 房间/多人游戏
- **SavesPage.xaml.cs** - 存档管理
- **LogsPage.xaml.cs** - 日志查看器
- **NovaPage.xaml.cs** - Nova AI 助手
- **LabPage.xaml.cs** - 实验性功能

#### 子目录

**`/Views/Dialogs`** - 对话框
- `ThemedDialog.cs` - 对话框基类
- `ContentDownloadDialog.xaml.cs` - 内容下载
- `ModPackDialogs.cs` - 模组包操作
- `AuthDialogs.cs` - 认证对话框
- `OnboardingWindow.cs` - 新手引导
- `ToolboxWindow.xaml.cs` - 工具箱
- `UpdateDialog.cs` - 更新提示

**`/Views/Controls`** - 自定义控件
- `CardThumbnail.cs` - 卡片缩略图
- `GlowButton.cs` - 发光按钮
- `HomeCardStrip.cs` - 首页卡片条
- `EmptyStateView.xaml.cs` - 空状态视图
- `SkinFigureView.cs` - 皮肤模型显示
- `Skin3DView.cs` - 3D 皮肤预览
- `NovaChatView.xaml.cs` - Nova 聊天界面

**`/Views/Behaviors`** - 交互行为
- `PointerLightBehavior.cs` - 指针光效
- `CardHoverBehavior.cs` - 卡片悬浮效果
- `RowHoverBehavior.cs` - 行悬浮效果
- `ExpandBehavior.cs` - 展开/折叠行为
- `TextOutlineBehavior.cs` - 文字描边

**`/Views/Shared`** - 共享组件
- `InstanceActions.cs` - 实例操作
- `AccountFlows.cs` - 账号流程
- `RemoteImageHelpers.cs` - 远程图片加载
- `SkinThumbnails.cs` - 皮肤缩略图

---

### `/Services` - 服务层

#### 核心服务
- **AppServices.cs** - 应用服务容器
- **AppearanceService.cs** - 外观/主题管理
- **PluginService.cs** - 插件系统
- **UpdateStartup.cs** - 更新检查
- **RecordingService.cs** - 录屏服务

#### 业务服务
- **GameCaptureService.cs** - 游戏截图
- **FrameProbe.cs** - 帧率监测
- **MotionService.cs** - 动画服务
- **MotionFx.cs** - 动画特效
- **NoticeFx.cs** - 通知特效

#### Nova AI 相关
- **NovaRuntime.cs** - Nova 运行时
- **NovaHostActions.cs** - Nova 主机操作

#### 房间/多人
- **RoomRuntime.cs** - 房间运行时
- **PluginHostActions.cs** - 插件主机操作

#### 系统集成
- **SystemSaveFileDialog.cs** - 系统文件对话框
- **AcrylicBackdropHost.cs** - 亚克力背景
- **DxgiNative.cs** - DirectX 原生调用

---

### `/Localization` - 本地化

**Loc.cs**
```csharp
public static string T(string key, params object?[] args)
// 翻译函数，简化版实现
```

---

## 🔧 迁移状态

### ✅ 已完成迁移
- 项目配置（Avalonia 包引用）
- 所有页面类结构
- 所有对话框基础
- 服务层架构
- 行为系统骨架
- 控件基础结构

### ⚠️ 简化实现（需要后续完善）
以下文件已简化为最小骨架，保留了类结构但移除了复杂实现：
- 大部分 Views 的具体逻辑
- Service 的业务实现细节
- Behavior 的交互逻辑
- 复杂的 UI 控件

### 📝 待完成
1. **XAML 迁移** - 将所有 .xaml 从 WinUI3 转换为 Avalonia 语法
2. **数据绑定** - 恢复 ViewModel 和数据绑定
3. **依赖注入** - 实现完整的 DI 容器
4. **业务逻辑** - 恢复各个服务的实际功能
5. **平台特性** - 实现 Windows 特定功能（亚克力、阴影等）

---

## 🎯 关键 API 映射

### WinUI3 → Avalonia

| WinUI3 | Avalonia | 说明 |
|--------|----------|------|
| `ContentDialog` | `Window` | 对话框基类改为 Window |
| `NavigationView` | 自定义导航 | 需要手动实现导航 |
| `Microsoft.UI.Xaml.Controls` | `Avalonia.Controls` | 命名空间变化 |
| `ElementTheme` | `ThemeVariant` | 主题枚举 |
| `Visibility.Visible/Collapsed` | `IsVisible = true/false` | 可见性改为布尔值 |
| `TemplateAppliedEventArgs` | `TemplateAppliedEventArgs` | 保持不变 |
| `AvaloniaObject` 需要 `using Avalonia;` | | 命名空间要求 |

---

## 🚀 快速导航

### 关键文件位置
- **应用入口**: `src/Starcloud.App/Program.cs`
- **主窗口**: `src/Starcloud.App/MainWindow.xaml.cs`
- **首页**: `src/Starcloud.App/Views/HomePage.xaml.cs`
- **服务容器**: `src/Starcloud.App/Services/AppServices.cs`
- **主题服务**: `src/Starcloud.App/Services/AppearanceService.cs`

### 功能模块定位
- **游戏启动** → HomePage, InstanceActions
- **版本管理** → VersionsPage, VersionDetailPage
- **账号系统** → AccountsPage, AccountDetailPage, AuthDialogs
- **下载管理** → DownloadPage, ContentDownloadDialog
- **模组管理** → ModPackDialogs
- **多人游戏** → RoomsPage, RoomRuntime
- **好友系统** → FriendsPage, FriendsDialogs
- **AI 助手** → NovaPage, NovaRuntime

---

## 📊 编译状态

**当前状态**: ✅ 编译成功 (0 错误, 2 警告)

**警告**:
- NU1510: PackageReference System.Text.Encoding.CodePages 可能不需要

**下一步**:
1. 运行应用测试基本功能
2. 开始 XAML 迁移
3. 逐步恢复业务逻辑

---

## 🔍 技术债务

1. **过度简化的类** - 很多类只有空实现
2. **缺失的 XAML 绑定** - UI 和代码尚未连接
3. **缺失的依赖注入** - 服务需要 DI 容器
4. **平台特性缺失** - 亚克力、阴影等效果需要实现
5. **错误处理** - 需要添加完善的错误处理机制

---

生成时间: 2026-11-11
版本: 迁移后 v1.0
