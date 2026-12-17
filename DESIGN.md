---
name: Starcloud Minecraft Launcher
description: 航标控制台：亚克力表面上的单点航标黄，克制、精密、可信的 Minecraft 启动器界面。
colors:
  brand-accent: "#FFB900"
  brand-accent-border: "#E6A700"
  brand-accent-subtle: "#FFB90015"
  brand-mark-yellow: "#FFD322"
  brand-mark-ink: "#111418"
  on-accent: "#171717"
  on-accent-muted: "#2B2300"
  text-primary: "#1B1B1B"
  text-primary-dark: "#FFFFFFF2"
  text-secondary: "#606060"
  text-secondary-dark: "#FFFFFFB3"
  text-tertiary: "#797979"
  text-tertiary-dark: "#FFFFFFB3"
  surface-pane: "#F6F6F6"
  surface-pane-dark: "#161616"
  surface-card: "#FFFFFFB8"
  surface-card-dark: "#2B2B2BBF"
  surface-card-opaque: "#FAFAFA"
  surface-card-opaque-dark: "#1F1F1F"
  surface-dialog: "#FFFFFF"
  surface-dialog-dark: "#2B2B2B"
  surface-dialog-footer: "#FAFAFA"
  surface-dialog-footer-dark: "#202020"
  surface-plugin-page: "#FFFFFF"
  surface-plugin-page-dark: "#1E1E1E"
  surface-plugin-card: "#F5F6F8"
  surface-plugin-card-dark: "#2B2B2B"
  surface-plugin-card-hover: "#ECEEF1"
  surface-plugin-card-hover-dark: "#353535"
  surface-plugin-chip: "#E9EBEE"
  surface-plugin-chip-dark: "#3A3A3A"
  border: "#00000014"
  border-dark: "#FFFFFF18"
  fill-subtle: "#00000008"
  status-error: "#D92D20"
  status-error-bg: "#FFE9E4"
  status-error-border: "#C43D2850"
  status-danger: "#C42B1C"
  status-success: "#1F7A45"
  status-success-bg: "#E7F6EC"
  status-warning: "#BD392E"
  scrim: "#00000045"
typography:
  display:
    fontFamily: "HarmonyOS Sans SC, PingFang SC, Microsoft YaHei, sans-serif"
    fontSize: "32px"
    fontWeight: 700
    lineHeight: "44px"
  headline:
    fontFamily: "HarmonyOS Sans SC, PingFang SC, Microsoft YaHei, sans-serif"
    fontSize: "22px"
    fontWeight: 600
    lineHeight: "30px"
  title:
    fontFamily: "HarmonyOS Sans SC, PingFang SC, Microsoft YaHei, sans-serif"
    fontSize: "20px"
    fontWeight: 600
    lineHeight: "28px"
  subtitle:
    fontFamily: "HarmonyOS Sans SC, PingFang SC, Microsoft YaHei, sans-serif"
    fontSize: "16px"
    fontWeight: 500
    lineHeight: "22px"
  body:
    fontFamily: "HarmonyOS Sans SC, PingFang SC, Microsoft YaHei, sans-serif"
    fontSize: "14px"
    fontWeight: 500
    lineHeight: "20px"
  body-sm:
    fontFamily: "HarmonyOS Sans SC, PingFang SC, Microsoft YaHei, sans-serif"
    fontSize: "13px"
    fontWeight: 500
    lineHeight: "20px"
  label:
    fontFamily: "HarmonyOS Sans SC, PingFang SC, Microsoft YaHei, sans-serif"
    fontSize: "12px"
    fontWeight: 500
    lineHeight: "16px"
  caption:
    fontFamily: "HarmonyOS Sans SC, PingFang SC, Microsoft YaHei, sans-serif"
    fontSize: "11px"
    fontWeight: 500
    lineHeight: "16px"
  micro:
    fontFamily: "HarmonyOS Sans SC, PingFang SC, Microsoft YaHei, sans-serif"
    fontSize: "10px"
    fontWeight: 500
    lineHeight: "14px"
  metric:
    fontFamily: "Cascadia Code, Consolas, Menlo, monospace"
    fontSize: "30px"
    fontWeight: 600
    lineHeight: "40px"
rounded:
  chip: "4px"
  micro: "5px"
  small: "6px"
  control: "8px"
  nav: "9px"
  button: "10px"
  tile: "12px"
  card: "16px"
  pill: "999px"
spacing:
  space-2: "2px"
  space-4: "4px"
  space-6: "6px"
  space-8: "8px"
  space-10: "10px"
  space-12: "12px"
  space-16: "16px"
  space-20: "20px"
  space-24: "24px"
  space-32: "32px"
  space-40: "40px"
  space-48: "48px"
  space-64: "64px"
components:
  button-accent:
    backgroundColor: "{colors.brand-accent}"
    textColor: "{colors.on-accent}"
    typography: "{typography.body-sm}"
    rounded: "{rounded.button}"
  button-launch:
    backgroundColor: "{colors.brand-accent}"
    textColor: "{colors.on-accent}"
    typography: "{typography.subtitle}"
    rounded: "{rounded.tile}"
    height: "60px"
  button-primary-solid:
    backgroundColor: "{colors.text-primary}"
    textColor: "{colors.surface-dialog}"
    typography: "{typography.body-sm}"
    rounded: "{rounded.button}"
    padding: "8px 14px"
    height: "36px"
  button-toolbar:
    backgroundColor: "{colors.surface-card}"
    textColor: "{colors.text-primary}"
    rounded: "{rounded.button}"
    padding: "6px 12px"
    height: "36px"
  button-quiet:
    backgroundColor: "transparent"
    textColor: "{colors.text-secondary}"
    rounded: "{rounded.control}"
    size: "28px"
  button-icon-ghost:
    backgroundColor: "transparent"
    textColor: "{colors.text-primary}"
    rounded: "{rounded.button}"
    size: "36px"
  card:
    backgroundColor: "{colors.surface-card}"
    textColor: "{colors.text-primary}"
    rounded: "{rounded.card}"
    padding: "16px"
  card-small:
    backgroundColor: "{colors.surface-card}"
    textColor: "{colors.text-primary}"
    rounded: "{rounded.tile}"
    padding: "14px"
  dialog-panel:
    backgroundColor: "{colors.surface-dialog}"
    textColor: "{colors.text-primary}"
    rounded: "{rounded.card}"
    padding: "24px"
  dialog-frame:
    backgroundColor: "{colors.surface-dialog}"
    textColor: "{colors.text-primary}"
    rounded: "{rounded.tile}"
  chip:
    backgroundColor: "{colors.fill-subtle}"
    textColor: "{colors.text-secondary}"
    typography: "{typography.caption}"
    rounded: "{rounded.chip}"
    padding: "1px 6px"
  category-nav-item:
    backgroundColor: "transparent"
    textColor: "{colors.text-secondary}"
    typography: "{typography.body}"
    rounded: "{rounded.nav}"
    height: "40px"
  list-row:
    backgroundColor: "transparent"
    textColor: "{colors.text-primary}"
    rounded: "{rounded.control}"
    padding: "8px 10px"
---

# Design System: Starcloud Minecraft Launcher

## Overview

**Creative North Star: "航标控制台 (Beacon Console)"**

Starcloud Launcher 的界面是一间航标控制台：深色或浅色的亚克力舱室里，只有一盏航标黄在发信号——主行动、当前选中、键盘焦点、品牌标。其余一切由中性表面、1px 细描边、字重与留白分层。窗口背景是 DWM 亚克力（降级顺序 `AcrylicBlur → Blur → Transparent`）或用户壁纸 + 遮罩，卡片是半透明表面；标题栏与左侧导航轨保持实心，保证任何背景下文字都可读。

密度偏紧凑、节奏稳定：一级页面统一 24px 外边距与 1280 最大内容宽，4/8px 间距节奏；静态卡片 16 圆角 + 1px 边、不投影；只有下拉、对话框、右键菜单、Toast 这些「浮起来」的层才带阴影。动效只回答「从哪里来、去了哪里、什么变了」：整页位移 + 轻透明度、列表逐行羽化、弹层轻微上浮，时长 130–320ms，默认 `CubicEaseOut`，不使用过冲缓动。

语气直接、具体、不卖萌。按钮用动词开头（「开始下载」「添加插件」「永久删除」），错误说清发生了什么、为什么、下一步怎么办。界面不引入第二种强调色，不靠彩色插画或重阴影制造「高级感」。

**Key Characteristics:**
- 唯一强调色：航标黄 `brand-accent` (#FFB900) 只用于主行动、选中条、焦点与品牌标，单屏可见面积 ≤5%。
- 细描边代替重阴影：静态卡片 = 半透明表面 + 1px 边；阴影只属于浮层与悬停反馈。
- 默认字重 Medium (500)：层级靠 SemiBold/Bold 与颜色建立，而不是无限加字号。
- 4/8px 节奏 + 固定圆角语义：4（标签）/ 6（菜单项）/ 8（控件）/ 9（导航项）/ 10（按钮）/ 12（图标底板）/ 16（卡片）/ 999（胶囊）。
- 动效克制：130–320ms，`CubicEaseOut` 为主，只动 `RenderTransform` / `Opacity` / 颜色。

## Colors

单一品牌黄 + 浅/深两套中性表面 + 语义状态色；所有页面颜色都来自 `App.xaml` 的 `ThemeDictionaries`，页面通过语义资源键引用，不写死浅色字面量。frontmatter 里的颜色值采用 CSS 的 `#RRGGBBAA` 顺序，对应 XAML 中 `#AARRGGBB` 的同一颜色；带 `-dark` 后缀的是 Dark 主题字典的值。

### Primary
- **品牌黄（`brand-accent`，`AppAccentBrush`）** (#FFB900)：全应用唯一强调色。用于主行动实心按钮（`Button.accent`）、列表选中条（3px）、选中文字/图标、进度与焦点、Toast 左侧色条。
- **品牌黄描边（`brand-accent-border`）** (#E6A700)：`Button.accent` 的 1px 描边，只在需要额外边界时出现。
- **品牌黄弱底（`brand-accent-subtle`，`AppAccentSubtleBrush`）** (#FFB90015)：约 8% 品牌黄。用于选中行底、提示卡、图标底板（`iconTile`）、运行中徽标、计数徽标。
- **品牌标黄（`brand-mark-yellow`）** (#FFD322)：仅用于品牌标内部右上角方块；不用于 UI 强调或选中条（历史遗留的 `#FFD322` 选中色属于待迁移项）。
- **品牌标墨色（`brand-mark-ink`）** (#111418)：品牌标线稿与星形镂空。
- **强调色上文字（`on-accent`，`TextOnAccentFillColorPrimaryBrush`）** (#171717)：品牌黄底上的文字与图标，对比度约 10.7:1。
- **强调色上次级文字（`on-accent-muted`）** (#2B2300)：黄底上的次级小字（如下载页「已选」徽标）。

### Neutral
- **主文字（`text-primary`，`AppTextBrush`）** (#1B1B1B / 深色 #FFFFFFF2)：标题、正文、按钮文字。
- **次文字（`text-secondary`，`AppSecondaryTextBrush`）** (#606060 / 深色 #FFFFFFB3)：说明、元信息、占位符、图标默认色。
- **三级文字（`text-tertiary`，`AppDialogSecondaryTextBrush`）** (#797979 / 深色 #FFFFFFB3)：对话框说明、弱元信息；12px 正文不要使用（对比度约 4.3:1）。
- **窗格表面（`surface-pane`，`AppPaneBackgroundBrush`）** (#F6F6F6 / 深色 #161616)：标题栏、导航轨、实心弹窗底。
- **卡片表面（`surface-card`，`AppSurfaceBrush`）** (#FFFFFFB8 / 深色 #2B2B2BBF)：页面卡片、列表容器，半透明亚克力表面；受「卡片不透明度」设置（0.4–1.0）动态改写 alpha。
- **不透明卡片表面（`surface-card-opaque`，`AppOpaqueSurfaceBrush`）** (#FAFAFA / 深色 #1F1F1F)：需要压住壁纸光斑、保证文字对比度的整块卡片（如账户列表）。
- **对话框表面（`surface-dialog`，`AppDialogBackgroundBrush`）** (#FFFFFF / 深色 #2B2B2B)：对话框、独立弹层（右键菜单 / Flyout / ToolTip）背景。
- **对话框底栏（`surface-dialog-footer`，`AppDialogFooterBrush`）** (#FAFAFA / 深色 #202020)：对话框按钮区。
- **描边（`border`，`AppBorderBrush`）** (#00000014 / 深色 #FFFFFF18)：卡片、输入、对话框的 1px 细线；也用作标签底（账户页）。
- **轻填充（`fill-subtle`）** (#00000008)：浅色下的悬停行、标签、图标底（代码中写作 `#08000000`）；深色请改用主题画刷 `ControlFillColorSecondaryBrush` / `SubtleFillColorSecondaryBrush`。
- **遮罩（`scrim`）** (#00000045)：页面内联模态/弹层背后的遮罩。
- **插件页专用表面（`surface-plugin-page` / `surface-plugin-card` / `surface-plugin-card-hover` / `surface-plugin-chip`）** (#FFFFFF / #F5F6F8 / #ECEEF1 / #E9EBEE；深色 #1E1E1E / #2B2B2B / #353535 / #3A3A3A)：插件页不依赖亚克力/壁纸的实色表面体系，保证任何主题下对比度可用。
- **主题提供的 Fluent/Stellaria 画刷**：`ControlFillColorDefaultBrush`（按钮/输入默认底）、`ControlFillColorSecondaryBrush`（悬停/次要填充）、`ControlStrokeColorDefaultBrush`（控件描边）、`CardStrokeColorDefaultBrush`（弹窗描边）、`SubtleFillColorSecondaryBrush`（导航选中底/徽标底）、`LayerFillColorDefaultBrush`（内容区轻纱）、`CardBackgroundFillColorSecondaryBrush`（头像底）。

### Status
- **错误（`status-error`）** (#D92D20)：表单错误、失败提示、错误 Toast 色条、未读计数。
- **错误底（`status-error-bg`）** (#FFE9E4)：错误提示条背景。
- **错误描边（`status-error-border`）** (#C43D2850)：错误提示条 1px 描边。
- **危险行动（`status-danger`）** (#C42B1C)：永久删除、结束进程。
- **成功（`status-success`）** (#1F7A45)：推荐/已完成文字。
- **成功底（`status-success-bg`）** (#E7F6EC)：推荐徽标、成功提示。
- **警告/危险文字（`status-warning`）** (#BD392E)：结束进程、运行异常、任务失败横幅（横幅底 `#14BD392E`、描边 `#40BD392E`）。

### Named Rules
- **The One Signal Rule.** 航标黄是唯一强调色：一屏只允许一个 `accent` 实心主行动；黄色可见面积 ≤5%；状态色只出现在对应状态区域，不做装饰。
- **The On-Accent Rule.** 品牌黄上的文字/图标一律用 `on-accent` (#171717)，禁止白色（对比度约 1.9:1）。
- **The Hairline Rule.** 卡片、输入、弹层的边界用 1px 语义描边；不要用 2px 描边表达「选中」，选中用 3px 选中条 + 弱底/文字色。
- **The Theme Token Rule.** 页面只引用语义资源（`App*` / `Control*` / `Subtle*` / `Text*`）；不写死 `#FAFAFA`、`#F4F4F4`、`#08000000` 这类浅色字面量，否则深色主题会出现亮块。

## Typography

**Display Font:** HarmonyOS Sans SC（随应用打包，`ScUiFontFamily`；回退 PingFang SC / Microsoft YaHei / sans-serif）
**Body Font:** HarmonyOS Sans SC（同上）
**Icon Font:** HarmonyOS Icons（`ScIconFont`，单色字形，通过 `Foreground` 染色）
**Mono Font:** Cascadia Code, Consolas, Menlo, monospace（指标数字、路径、日志、版本号、设备码）

**Character:** 单一字族、全局默认 Medium (500)；层级由字号、字重（Medium → SemiBold → Bold）与颜色三轴共同建立。中文小字不用 Regular，避免发虚。

### Hierarchy
- **Display** (Bold 700, 32px / 44px)：版本详情页英雄标题；一屏最多一个。
- **Headline** (SemiBold 600, 22px / 30px)：一级页面标题（投影管理、服务与后端、「缺少前置模组」对话框）；插件页标题用 26px Bold。
- **Title** (SemiBold 600, 20px / 28px)：对话框标题、账户详情标题、登录面板标题。
- **Subtitle** (Medium 500, 16px / 22px)：卡片内主标题、首页启动按钮文字；账户名 17px Medium。
- **Body** (Medium 500, 14px / 20px)：导航标签、列表主标题、正文；区块标题 14px SemiBold。
- **Body Small** (Medium 500, 13px / 20px)：表单标签、设置项、列表次行、行内按钮。
- **Label** (Medium 500, 12px / 16px)：说明、元信息、占位符、表单 hint；全仓库使用最多（约 119 处）。
- **Caption** (Medium 500, 11px / 16px)：标签/chip、版本徽标、弱元信息。
- **Micro** (Medium 500, 10px / 14px)：时间戳、未读计数、极弱信息。
- **Metric** (SemiBold 600, 30px mono)：运行状态/任务中心的指标数字；等宽字体保证纵向对齐。

### Named Rules
- **The Medium-by-Default Rule.** 全局默认 Medium (500)；强调用 SemiBold/Bold 或颜色/字号，不要用 Regular 写中文小字。
- **The Four-Sizes Rule.** 一个页面最多 4 个字号层级；正文不小于 12px，10–11px 只用于徽标、时间戳、计数。
- **The Mono-for-Facts Rule.** 数字指标、路径、日志、版本号、设备码使用等宽字体；行高：标题 1.25–1.35，正文 1.4–1.5。

## Layout

窗口固定 1280×800（最小 920×620，不可缩放/最大化，标题栏拖动移动）。外壳三件套：48px 标题栏、48px 导航轨（展开 232px）、剩余区域为页面宿主。页面根统一 `Margin="24"`、`MaxWidth="1280"`；例外：好友页 1500、Nova 1080，必须显式声明。

- **主页栅格**：`CardGridPanel` 12 列 × 6 行，`ColumnGap=24`、`RowGap=16`；版本卡 8 列 × 6 行，账户卡 4 列 × 6 行；卡片内边距 12。
- **侧栏页**：设置 / 实验室 / 下载 = `180,24,*`；版本页左栏 `260,24,*`；版本详情 `180,*` + `ColumnSpacing=16`；好友聊天 `300,12,*`；任务中心 `264,20,*`。侧栏容器 8 圆角、8 内边距、8 顶距。
- **标准内容页**：标题行（22–26 SemiBold + 12px 说明 + 右侧唯一主行动）→ 状态条 → 工具条（高 32–36）→ 内容卡（16 圆角 + 12–16 内边距）。区块间距 16，卡片内字段间距 12，行内间距 8。
- **表单行**：标签固定宽 86、13px；控件左对齐；说明文字 12px 次文字，与控件左缘对齐（`Margin="94,0,0,0"`）。
- **间距刻度**：2 / 4 / 6 / 8 / 10 / 12 / 16 / 20 / 24 / 32 / 40 / 48 / 64（4px 基线、8px 节奏；10/14 仅用于图标与徽标微调）。
- **常用尺寸**：按钮高 28（行内）/ 32（紧凑）/ 36（默认）/ 40（大）/ 60（首页启动）；输入 32–36；列表行 44–72；对话框宽 420 / 470 / 480（最大 620 高）、ErrorDialog 460–640。
- **图标**：24×24 网格、核心图形 20×20、线宽 1.3–1.6、圆头圆角；导航图标 18、按钮内图标 14、列表图标底板 18（32×32 底板）/ 20（40×40 底板）、空态图标 26–36（透明度 0.45–0.7）。点击区最小 32×32，图标按钮优先 36×36。

### Named Rules
- **The 24/1280 Rule.** 一级页面统一 `Margin="24"` + `MaxWidth="1280"`；例外页必须显式声明。
- **The 8px Rhythm Rule.** 间距只用 4/8 节奏，不要 13/17/19 这类随手值。
- **The One Primary Action Rule.** 每屏只有一个 `accent` 实心主行动（首页是「启动游戏」，下载页是「开始下载」），其余动作为默认 / 安静 / 图标按钮。

## Elevation & Depth

混合策略：**静态平面 + 浮层投影 + 悬停跟手光斑**。页面卡片、列表容器、设置卡在静止状态没有任何阴影，只用「半透明表面 + 1px 描边」建立边界；阴影只属于真正浮起来的层（下拉、对话框、右键菜单、Toast）以及悬停反馈。窗口本身是透明亚克力（`AcrylicBackdrop`，`AcrylicBlur → Blur → Transparent` 降级），壁纸遮罩默认浅色 0.25 / 深色 0.45，卡片 `TintOpacity` 浅色 0.35 / 深色 1。

### Shadow Vocabulary
- **卡片悬停光晕** (`BoxShadow="0 0 18 0 #44808080"`，`Border.card:pointerover`)：单层中性灰光晕，深浅主题同值；导航面板卡片（`Border.card.navPanel`）悬停不投影。
- **跟手光斑**（`HoverSurface` + `GlowBorder`）：指针驱动的光斑，`GlowRadius=0`、`GlowIntensity=0.55–0.65`（`Stellaria.Controls`）；`GlowBorder` 是径向渐变描边，`GlowColor=#48000000`、`GlowRadius=120`（下载页构建项）。仅在「均衡 / 全部」动效等级启用。
- **浮层 e2** (`BoxShadow="0 8 24 0 #40000000"`)：`Border.dialogFrame`（无边框对话框外框，12 圆角）、ComboBox 下拉弹层（10 圆角）、ContextMenu。
- **模态 e3** (`BoxShadow="0 16 32 0 #33000000, 0 2 6 0 #14000000"`)：页面内联模态面板（16 圆角，宽 420/470，最大高 620）。
- **Toast**（`Blur=18, OffsetY=4, #28000000`）：外壳左上角提示条，40 高、10 圆角。
- **壁纸 / 亚克力**：`ContentVeil` 使用 `LayerFillColorDefaultBrush` 轻纱；有壁纸时由 `WallpaperMask` 承担遮罩；`AppLaunchBorderBrush` 是首页启动按钮的 1px 渐变描边（上白下黑）。

### Named Rules
- **The Flat-at-Rest Rule.** 静态表面不投影；阴影只属于浮层与悬停反馈；同一屏最多两层阴影（一个下拉 + 一个对话框）。
- **The Glow Rule.** 悬停反馈是单层中性灰光晕或跟手光斑，不是整行重底色；`HoverSurface` 的跟手光斑只在动效等级为「均衡 / 全部」时启用。
- **The Acrylic Hairline Rule.** 亚克力/半透明卡片必须保留 1px 描边，否则在浅色壁纸上边界会消失。

## Shapes

圆角语义固定，按「元素尺寸」而不是「审美」选取：标签 4、极小徽标 5、菜单项/行内操作 6、控件/输入/列表行/侧栏容器 8、页内导航项 9、按钮/导航项/下拉弹层 10、图标底板/对话框外框/任务卡 12、页面卡片/模态面板 16、头像与胶囊 999（32px 头像用 16，36 用 18，38 用 19，40 用 20）。

- **描边**：所有静态边界 1px `AppBorderBrush`；需要更强边界时用主题 `ControlStrokeColorDefaultBrush` / `CardStrokeColorDefaultBrush`，不使用 2px 以上描边。
- **选中条**：宽 3、圆角 2、高 14（区块标题竖条）/ 16（导航项）/ 30（版本目录）/ 32（首页列表选择条），品牌黄；跨行滑动，不用静态色块。
- **区块标题**：3×14 品牌黄竖条 + 8px 间距 + 14px SemiBold 标题（`spine` + `sectionTitle`）。
- **图标底板**：32×32 圆角 8（版本行/标题栏快捷入口）；40×40 圆角 12（插件行 `iconTile`）；42×42 圆角 12（文档约定）；72×72 圆角 12（首页账户头像）。
- **品牌标**：四个圆角方块（半径 34/150 ≈ 23%），右上角缩放 1.08、旋转 12°、填充 `brand-mark-yellow`，中心镂空五角星 `brand-mark-ink`；只作识别锚点，不做页面装饰（好友页空态水印 190×190、透明度 0.12 是唯一例外）。
- **滚动条**：列表滚动条默认隐藏（Opacity 0），列表悬停时显现。

### Named Rules
- **The Nested Radius Rule.** 16 圆角卡片里放 8/10 圆角控件，控件离卡片边缘 ≥8px；不要在 16 圆角卡片里再放一个 16 圆角大块。
- **The Three-Pixel Bar Rule.** 选中与区块标题只用 3px 宽的品牌黄条表达，不用加粗边框。

## Components

### Buttons
- **Shape:** 默认 8 圆角（`Button`）；主行动 `accent` 10 圆角；图标幽灵 10 圆角；行内小按钮 6 圆角；首页启动 12 圆角。
- **Primary (`accent`):** 背景 `brand-accent`、文字 `on-accent`、1px `brand-accent-border` 描边；一屏唯一。
- **Default:** `ControlFillColorDefaultBrush` 底 + `ControlStrokeColorDefaultBrush` 1px 边 + 8 圆角；内容居中（全局覆盖了 Stellaria 的 Stretch 对齐）。
- **Hover / Pressed:** 背景 150ms `BrushTransition`、位移/缩放 150ms `CubicEaseOut`；按下再深一级；图标按钮悬停 `ControlFillColorSecondaryBrush`。
- **Variants:** `quiet`（透明、无边框、28×28 起、8 圆角，工具条/卡片头）、`subtle`（安静文字按钮）、`iconGhost`（36×36、10 圆角、透明底、悬停 `ControlFillColorSecondaryBrush`）、`rowAction`（28×28、6 圆角、次文字色）、`toolbar`（高 36、10 圆角、卡片表面 + 1px 边、内边距 12,6）、`savesToolbar`（高 32、8 圆角、内边距 10,4）、`primarySolid`（`AppTextBrush` 底 + `surface-dialog` 字、10 圆角、内边距 14,8、最小高 36）、`glow`（Stellaria 光晕按钮，版本详情快捷操作）、`action`（最小宽 148、最小高 40、内边距 16,6）、`launch`（首页 60 高、12 圆角、文字 16 Medium + 12px 副标题 0.72 透明度）。
- **Icon-only:** 必须配 `ToolTip.Tip` 与 `AutomationProperties.Name`；点击区 ≥32×32（标题栏快捷入口 44×36 命中区、32×32 视觉）。

### Inputs
- **Style:** TextBox / ComboBox 8 圆角，高 32–36；默认底 `ControlFillColorDefaultBrush`、边 `ControlStrokeColorDefaultBrush`；版本工具条内输入改用 `surface-card` + `AppBorderBrush`。占位符用 `AppSecondaryTextBrush`，不使用占位符代替标签。
- **ComboBox:** `MinHeight=36`、`Padding="12,0"`、最大下拉高 420；箭头 `9×4.5`、描边 1.5、次文字色，展开时旋转 180°；聚焦/展开时边框变 `brand-accent`；弹层 10 圆角、内边距 4、外边距 `8,4,8,12`、`BoxShadow="0 8 24 0 #40000000"`、宽随输入框、160ms 淡入；条目 `Padding="12,7"`、6 圆角、整行可点，悬停 `ControlFillColorSecondaryBrush`，选中 3px 品牌黄竖条 + `brand-accent-subtle` 底。
- **Form:** 标签 86 宽 13px；说明 12px 次文字；错误 12px `status-error` 紧跟字段下方。

### Cards / Containers
- **Corner Style:** 页面卡 16；任务卡/小卡 12；侧栏容器 8。
- **Background:** `surface-card`（半透明亚克力）或 `surface-card-opaque`（不透明）；对话框面板 `surface-dialog`。
- **Shadow Strategy:** 静止无阴影；`Border.card:pointerover` 单层 `0 0 18 0 #44808080`（见 Elevation & Depth）。
- **Border:** 1px `AppBorderBrush`；不叠加粗边。
- **Internal Padding:** 12（主页卡）/ 14（任务卡）/ 16（标准卡）/ 20（账户卡、英雄卡）/ 24（对话框）。
- **Title row:** 3×14 品牌黄竖条 + 8px 间距 + 14px SemiBold 标题（设置卡、版本详情卡、任务中心统计卡）。

### Lists / Rows
- **Row height:** 44（版本行最小高）/ 60（首页、下载、插件行）/ 64（版本页）/ 72（存档行）。
- **Padding:** `10,8`（版本行）、`12,8`（存档行）、`10,6`（插件行）、`13,7,8,7`（投影行）；行圆角 8–12。
- **Hover:** `fill-subtle`（`#08000000`）或 `ControlFillColorSecondaryBrush`，150ms `BrushTransition`；无表格线，靠留白与悬停分组。
- **Selected:** 3px 品牌黄选中条（`ListSelectionBar` 或 `StellariaList` 覆盖层）+ 可选弱黄底（`brand-accent-subtle` / `#10FFD322`）；选中条跨行滑动（列表项 180ms，`ListSelectionBar` 220ms `CubicEaseOut`），滚动/换源时直接落位。
- **Row actions:** 28×28 图标按钮，圆角 6，默认透明，悬停显现；详细模式才常驻（版本行）。
- **Scrollbar:** 默认隐藏，列表悬停显现；大列表必须虚拟化（`VirtualizingStackPanel`）。

### Navigation
- **Title bar:** 48 高、实心 `surface-pane`；左侧品牌标 22 + 「Starcloud」14px + 版本徽标（6 圆角、内边距 6,2、11px、`ControlFillColorSecondaryBrush` 底）；右侧快捷入口（Nova、任务中心）32×32 视觉、8 圆角、`#40FFFFFF` 底 + 1px 边，账户头像 32 圆形；窗口按钮 46×48 命中区、32×32 悬停 8 圆角。
- **Nav rail:** 48 宽（展开 232），`surface-pane` 实心；条目最小高 36、10 圆角、图标 18、标签 14px、间距 10；选中 = 3px `#FFB900` 选中条（跨行滑动 180ms）+ `SubtleFillColorSecondaryBrush` 底；分组分隔线 1px `AppBorderBrush` + 顶部 11px 间距；底部区固定放「启动器日志」「设置」。
- **Page sidebar:** 180 宽 + 24 间距；容器 8 圆角、8 内边距；`category-nav` 条目最小高 40、9 圆角、内边距 10,0、行距 1、图标与文字 12；选中 = 3px×16 品牌黄竖条，条目本身不铺底色；悬停由跟手光斑负责。
- **Tabs / segmented:** `ListBox.segmented` 选中字重 Bold；账户类型分段条高 52、内边距 8,6，选中胶囊 7 圆角、品牌黄底（文字应为 `on-accent`）；内容分类 5 列 `UniformGrid`。

### Dialogs
- **ThemedDialog:** 无边框透明窗口，`Border.dialogFrame` 外框：12 圆角、1px `CardStrokeColorDefaultBrush`、`BoxShadow="0 8 24 0 #40000000"`、外边距 24 留给投影；标题 14 SemiBold，关闭按钮 32×32；按钮栏右对齐、间距 8、外边距 `20,12`、按钮最小宽 96；主按钮带 `accent`；入场 `PopCenter`（0.96→1 + 轻微上移，受 `UiMotion.Scale` 缩放）；Esc 关闭。
- **In-page modal:** 遮罩 `scrim` (#00000045)；面板 16 圆角、`surface-dialog`、1px `AppBorderBrush`、`Padding=24`、宽 420/470、最大高 620、`BoxShadow="0 16 32 0 #33000000, 0 2 6 0 #14000000"`；底栏 `surface-dialog-footer`、底部 16 圆角、顶部 1px 分隔线。
- **ErrorDialog:** 460–640 宽，标题 + 「错误详情」12px 次文字 + 只读 12px 细节区（最大高 280）+ 「重试 / 关闭」。

### Chips, Badges & Notices
- **Chip:** 4 圆角、内边距 `6,1`、11px 次文字色；底色 `#09000000` / `#08000000`、`AppBorderBrush`（账户页）或 `PluginsChipBrush`；只装一个短词（≤8 字）。
- **Accent chip:** 品牌黄底 + 白字（「首选」）——历史写法，新代码应改 `on-accent`。
- **Success badge:** `status-success-bg` 底 + `status-success` 字（「推荐」）。
- **Count badge:** 插件页 8 圆角、最小宽 18、高 16、内边距 `5,0`、10px；任务中心 6 圆角、内边距 `8,3`、`brand-accent-subtle` 底、12px。
- **Notice / banner:** 8–10 圆角、内边距 `12,8`–`12,10`、1px 边；错误横幅 `#14BD392E` 底 + `#40BD392E` 边 + `status-warning` 文字 + 「!」前缀；运行中提示 `brand-accent-subtle` 底、6 圆角、内边距 12。

### Empty States
- **Structure:** 居中 `StackPanel`（Spacing 8、MaxWidth 420、Margin 20）：图标 30（字体）/ 32（图片）→ 标题 15 Medium → 说明 12 次文字 → 可选 `accent` 行动按钮。
- 页面内联空态：图标 26–32、透明度 0.45；标题 15–18；说明 12 次文字，最大宽 320–420，居中。
- 必须回答「为什么空」与「下一步做什么」，行动按钮唯一。

### Loading & Progress
- **Top indeterminate:** 2px 高 `ProgressBar` 贴内容区顶部，保留已有内容，不清空列表。
- **In-card progress:** 启动卡 4px 进度条 + 步骤/状态 12px 文字；下载按钮可取消。
- **Metric sparkline:** 44 高 Canvas、1.5px `brand-accent` 折线；指标数字 30px SemiBold 等宽。

### Feedback (Toast)
- **Layout:** 页面宿主左上角（Margin 16,12），纵向堆叠 Spacing 8，最多 3 条，超出挤掉最旧；高 40、最小宽 180、最大宽 520、内边距 `12,0,16,0`、10 圆角。
- **Style:** `surface-card` 底 + 1px `AppBorderBrush` + `BoxShadow`（Blur 18、OffsetY 4、#28000000）；左侧 3×16 圆角 2 色条：正常 `brand-accent`、错误 `status-error`；文字 12.5px 主文字，单行省略。
- **Motion:** 入场 220ms（translateX -32 → 0、scale 0.96 → 1、CubicEaseOut）+ 180ms 淡入；默认停留 3.2s；淡出 160ms CubicEaseIn；`UiMotion` 速度倍率不作用于 Toast。

### Motion（动效基准）
> 依据 `AGENTS.md §3` 硬约束 + 当前 `Shell/` 实现。硬约束优先于现状实现。

| 场景 | 时长 | 缓动 | 说明 |
|---|---|---|---|
| 导航条挤压 / 伸展 | 170ms / 300ms | `CubicEaseIn` / `CubicEaseOut` | AGENTS.md §3.3 基准 |
| 页面切换入场 / 出场 | 320ms / 220ms | `CubicEaseOut` / `CubicEaseIn` | 整页只做 `translateY` + 轻透明度，位移 ≥48px |
| 内容逐行羽化（`ListReveal`） | 300ms/行，错峰 20ms，揭示前 40ms | `ListFeatherLeft`（左移 16px） | 页面入场完成后播放；选择条随后 240ms `CubicEaseOut` 滑入 |
| 节段切换（`SectionTransition`） | 离场 130ms / 入场 220ms | `PageExit` / `PageEnter` | 位移 24px，方向随前进/返回 |
| 右键菜单（`ContextMenuMotion`） | 170ms | `CubicEaseOut` | 自上方 8px 滑入 + 羽化；「极少」档不播 |
| 下拉弹层 | 160ms | 淡入 | `App.xaml` ComboBox 模板 |
| 按钮 / 背景悬停 | 150ms | `CubicEaseOut` | `BrushTransition` + `TransformOperationsTransition` |
| 列表选择条滑动 | 180ms（`StellariaList`）/ 220ms（`ListSelectionBar`） | `CubicEaseOut` | 只写 `RenderTransform`，不碰布局属性 |
| 对话框入场 | `PopCenter` 预设 | — | 0.96→1 + 轻微上移 |
| Toast | 入场 220ms / 淡入 180ms / 淡出 160ms | `CubicEaseOut` / `CubicEaseIn` | 停留 3.2s |

- **动效等级**：`minimal`（极少）/ `lite`（较少）/ `balanced`（均衡，默认）/ `full`（全部）；速度倍率 1×–5×（`UiMotion.Speed`），只拉长时长、不改曲线。当前代码里「极少」档关闭右键菜单入场动画与跟手光斑（`ContextMenuMotion`、`HoverSurface.SetIsGlowEnabled` 门控）；新增动效必须继续尊重该档位，只保留必要的透明度过渡。
- **硬约束（AGENTS.md §3）**：只允许动画 `RenderTransform`、`Opacity`、颜色/画刷；禁止动画 `Width`、`Height`、`Margin`、`Padding`、`Grid.Column/Row`；位移不使用 `BackEase*` / `ElasticEase*`；程序化恢复选中（`RestoreCommittedSelection`）不得驱动导航条动画；单次导航的 UI 线程同步工作 ≤16ms（一帧）；动画期间不触发全窗布局、不做 I/O/反射建页；大列表必须虚拟化。
- **现状偏差（待迁移）**：`Shell/PageTransitionAnimator.cs` 仍使用 `RenderTargetBitmap` 整页快照 + 重新赋值 `ContentControl.Content`（纵向 160/240ms、位移 28px；内容页 130/320ms、位移 96px/24px）；`MainWindow.xaml` 仍对 `NavigationPane.Width` 做 250ms `CubicEaseInOut` 过渡；`Animations/GlobalAnimations.axaml` 未被引用（旧样式残留），`ListItemAnimations.axaml` 仅动画演示页使用。以上与 AGENTS.md §3 冲突，新页面与新动效一律按上表硬约束执行，不复制旧写法。

## Do's and Don'ts

### Do:
- **Do** 用 `brand-accent` 做每屏唯一主行动；其余操作降级为默认 / `quiet` / `subtle` / 图标按钮。
- **Do** 品牌黄上的文字与图标用 `on-accent` (#171717)。
- **Do** 静态卡片 = `surface-card`（或 `surface-card-opaque`）+ 1px `border` + 16 圆角 + 16/20 内边距，不投影。
- **Do** 页面根 `Margin="24" MaxWidth="1280"`；侧栏页用 `180,24,*`；区块间距 16、卡片内 12、行内 8。
- **Do** 按语义选圆角：标签 4、菜单项 6、控件 8、页内导航 9、按钮/弹层 10、图标底板 12、卡片 16、头像 999。
- **Do** 选中与区块标题用 3px 品牌黄条；列表选中条跨行滑动；不画表格线。
- **Do** 单色图标（`ScIconFont` 或 24 网格、1.3–1.6 线宽线性 SVG），图标按钮 ≥32×32 点击区，配 `ToolTip.Tip` 与 `AutomationProperties.Name`。
- **Do** 空态给「为什么空 + 下一步」，行动唯一；加载保留内容 + 顶部 2px 不确定进度条。
- **Do** 错误给原因与下一步；危险操作写清后果（「永久删除」「结束进程」）并用 `status-danger`。
- **Do** 页面只引用语义资源（`App*` / `Control*` / `Subtle*` / `Text*`）；深浅主题同时成立。
- **Do** 动效只动 `RenderTransform` / `Opacity` / 颜色，130–320ms，默认 `CubicEaseOut`；尊重 `UiMotion` 等级与倍率。
- **Do** 大列表用 `VirtualizingStackPanel`，保留虚拟化。

### Don't:
- **Don't** 引入第二种强调色，或用品牌黄做大面积背景（单屏 ≤5%）。
- **Don't** 在品牌黄上使用白色文字/图标（对比度约 1.9:1）。首页启动按钮、账户「首选」徽标、部分头像目前仍是白字，属待迁移历史写法，新代码不得复制。
- **Don't** 给静态卡片加阴影或 2px 以上描边；不要阴影 + 重描边叠加。
- **Don't** 用 2px 描边表达「选中」；不要用 `#FFD322` 做选中条（品牌标内部除外）。
- **Don't** 在页面里写死浅色字面量（`#FAFAFA`、`#F4F4F4`、`#F7F7F7`、`#08000000` 等）；深色主题会出现亮块。
- **Don't** 用 `#797979` 写 12px 关键正文（对比度约 4.3:1）；12px 说明用 `text-secondary`。
- **Don't** 动画 `Width`、`Height`、`Margin`、`Padding`、`Grid.Column/Row` 等布局属性；不要用 `BackEase*` / `ElasticEase*` 做过冲。
- **Don't** 用 `RenderTargetBitmap` 给整页拍快照做过渡；不要每次切页重新给 `ContentControl.Content` 赋值（AGENTS.md §3.2）。
- **Don't** 让单次导航的 UI 线程同步工作超过 16ms；不要在动画帧里做 I/O、反射建页或一次性实例化全部列表行。
- **Don't** 只用颜色表达错误/成功；必须配文字或图标。
- **Don't** 用 Placeholder 代替可见标签；错误提示放在字段旁，不要只堆在页顶。
- **Don't** 在 16 圆角卡片里再嵌 16 圆角大块；不要在 16 圆角卡片里把控件贴边（留 ≥8px）。
- **Don't** 一屏放多个 22px+ 大标题；不要在同一个页面混用 3 种以上圆角语义。
- **Don't** 用彩色插画或表情包式装饰；语气不卖萌、不玩梗、不用感叹号堆情绪。
