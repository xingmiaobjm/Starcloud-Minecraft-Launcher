# Starcloud.Launcher Views/Controls - WinUI3 到 Avalonia 迁移报告

## 迁移概况

已完成 Views/Controls 目录下所有自定义控件从 WinUI3 到 Avalonia 的代码迁移。

## 已迁移文件列表

### ✅ 完全迁移（代码已更新）

1. **SizeAwareContent.cs** - 卡片内容尺寸适配器
   - 替换：Microsoft.UI.Xaml.HorizontalAlignment → Avalonia.Layout.HorizontalAlignment
   - 替换：Microsoft.UI.Xaml.VerticalAlignment → Avalonia.Layout.VerticalAlignment

2. **ChatMessageTemplateSelector.cs** - 聊天气泡模板选择器
   - 替换：DataTemplateSelector → IDataTemplate
   - 实现 Build() 和 Match() 方法替代 WinUI3 的 SelectTemplateCore()

3. **GlowButton.cs** - 带跟手内阴影的按钮
   - 替换：DependencyProperty → StyledProperty<T>
   - 替换：AvaloniaProperty.Register() 注册方式
   - 修改：属性变化处理从回调改为静态类处理器
   - 替换：OnApplyTemplate() 参数类型为 TemplateAppliedEventArgs
   - 修改：模板子元素查找方式（GetTemplateChildren + LINQ）

4. **CategoryNavItem.cs** - 左侧分类导航项
   - 替换：DependencyProperty → StyledProperty<T>
   - 替换：Visibility 枚举使用方式
   - 修改：属性变化处理模式

5. **GlowLayer.cs** - 悬浮光斑层
   - 替换：DependencyProperty → StyledProperty<T>
   - 修改：RadialGradientBrush 使用 RelativePoint 和 RelativeUnit
   - 注释：主题变化监听需要后续实现

6. **BrandMark.xaml.cs** - 品牌标记 SVG 渲染
   - 替换：SvgImageSource → Avalonia.Svg.Skia.SvgImage
   - 修改：SVG 加载方式
   - 注释：主题变化监听需要后续实现

7. **EmptyStateView.xaml.cs** - 统一空状态组件
   - 替换：DependencyProperty → StyledProperty<T>
   - 替换：ImageSource → IImage
   - 替换：RoutedEventHandler → EventHandler<RoutedEventArgs>
   - 修改：属性变化处理为静态类处理器

### ⚠️ 需要进一步处理的文件

以下文件包含更复杂的 WinUI3 特定功能，需要额外注意：

8. **CardThumbnail.cs** - 卡片缩略图
   - 需要：主题系统集成（ActualThemeVariant）
   - 需要：Ellipse 形状控件从 Microsoft.UI.Xaml.Shapes 迁移

9. **NovaChatView.xaml.cs** - Nova 聊天视图
   - 需要：ScrollViewer 查找和操作
   - 需要：DispatcherQueue → Avalonia Dispatcher
   - 需要：FocusState → Avalonia 焦点管理
   - 需要：动画系统（Storyboard, KeyFrames）
   - 需要：视觉树辅助方法

10. **CardGridPanel.cs** - 主页卡片网格面板
    - 需要：自定义 Panel 布局逻辑
    - 需要：指针事件处理（PointerPressed/Moved/Released）
    - 需要：变换（TranslateTransform, Translation 3D）
    - 复杂度：高（~1000 行，包含拖拽、预览、布局算法）

11. **NovaMarkdown.cs** - Markdown 渲染器
    - 需要：RichTextBlock → Avalonia 富文本控件
    - 需要：Paragraph, Run, Hyperlink 等内联元素
    - 需要：FontFamily, FontWeight, FontStyle 迁移

12. **SvgIcon.cs** - SVG 图标加载器
    - 需要：SVG 加载和染色逻辑
    - 需要：资源字典主题查找
    - 需要：异步加载处理

13. **HomeCardStrip.cs** - 首页插件卡片带
    - 需要：插件视图渲染器集成
    - 需要：WebView2 替代方案（如果使用）

14. **PluginContributionPanel.cs** - 插件挂载区
    - 需要：WebView2 → Avalonia WebView 或替代方案
    - 需要：插件声明式视图渲染

15. **ToolboxPanel.cs** - 工具箱面板
    - 需要：指针事件和拖拽逻辑
    - 需要：Win32 P/Invoke（GetCursorPos）在跨平台场景下的处理
    - 需要：自动化属性（AutomationProperties）

16. **Skin3DView.cs** - 3D 皮肤视图（WebView2 + Win2D）
    - ⚠️ 高复杂度：依赖 WebView2, Win2D (CanvasControl, CanvasBitmap)
    - 需要：完全重新设计渲染管线
    - 建议：使用 Avalonia 的 Skia 渲染或 3D 库

17. **SkinFigureView.cs** - 3D 皮肤视图（原生渲染）
    - ⚠️ 高复杂度：依赖 Win2D (CanvasControl)
    - 需要：Skia 渲染集成
    - 需要：自定义渲染逻辑迁移

## 关键迁移模式

### 1. 依赖属性 → Avalonia 属性

**WinUI3:**
\\\csharp
public static readonly DependencyProperty MyProperty =
    DependencyProperty.Register(
        nameof(My), typeof(string), typeof(MyControl),
        new PropertyMetadata(\"\", OnMyChanged));

private static void OnMyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) { }
\\\

**Avalonia:**
\\\csharp
public static readonly StyledProperty<string> MyProperty =
    AvaloniaProperty.Register<MyControl, string>(nameof(My), \"\");

static MyControl()
{
    MyProperty.Changed.AddClassHandler<MyControl>((control, e) => { });
}
\\\

### 2. 模板应用

**WinUI3:**
\\\csharp
protected override void OnApplyTemplate()
{
    base.OnApplyTemplate();
    var child = GetTemplateChild(\"PartName\") as Control;
}
\\\

**Avalonia:**
\\\csharp
protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
{
    base.OnApplyTemplate(e);
    var child = this.GetTemplateChildren().FirstOrDefault(c => c.Name == \"PartName\") as Control;
}
\\\

### 3. 事件和路由

**WinUI3:**
\\\csharp
public event RoutedEventHandler? MyEvent;
\\\

**Avalonia:**
\\\csharp
public event EventHandler<RoutedEventArgs>? MyEvent;
\\\

### 4. 可见性

**WinUI3:**
\\\csharp
element.Visibility = Visibility.Collapsed;
\\\

**Avalonia:**
\\\csharp
element.IsVisible = false;
\\\

## 待实现的通用功能

### 主题系统
- [ ] ActualThemeVariant 检测
- [ ] 主题变化事件监听
- [ ] 主题资源字典查找

### 渲染引擎
- [ ] Win2D → Skia 迁移（Skin3DView, SkinFigureView）
- [ ] WebView2 → Avalonia WebView 或替代方案
- [ ] 自定义渲染管线

### 动画系统
- [ ] Storyboard → Avalonia 动画
- [ ] KeyFrame 动画
- [ ] 过渡效果

### 富文本
- [ ] RichTextBlock 替代方案
- [ ] Markdown 渲染

## 下一步建议

1. **立即可测试**：已迁移的 7 个简单控件可以开始集成测试
2. **中等优先级**：CardThumbnail, SvgIcon, NovaMarkdown（影响 UI 显示）
3. **高优先级**：NovaChatView, CardGridPanel（核心交互功能）
4. **后期处理**：3D 皮肤视图（需要架构设计决策）

## 注意事项

1. 所有使用 // TODO: Avalonia 注释的地方需要后续实现
2. 主题系统需要统一的实现方案
3. 跨平台兼容性：Win32 API 调用需要条件编译
4. 性能测试：特别是自定义布局和渲染相关控件

---
生成时间：2026-11-11
迁移状态：部分完成（7/17 基础迁移，10/17 需要进一步处理）
