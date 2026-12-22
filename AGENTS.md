# Starcloud 开发规范

本文件是**硬约束**，适用于所有对本仓库的改动（人或 Agent）。与 `CONTRIBUTING.md`（分支/提交/PR 流程）互补：本文件管「代码怎么写、怎么验证」，`CONTRIBUTING.md` 管「怎么合入」。

> **开发工具禁令**：禁止使用 Claude Code 及任何 Claude 家族产品（含 Claude 模型、Anthropic 后端/代理的编辑器、CLI、Agent 与自动化工具）进行本项目的开发、代码生成/修改/审查、文档撰写、Issue/PR 处理或 CI 自动化。本项目采用 MIT + NO CLAUDE License (MITNC-1.0)，详见 `LICENSE` 与 `README.md`。

## 1. 真实接线，不造假

- 不允许为了让界面「看起来能用」而写假数据、假回调、假状态。数据来源必须是真实服务/真实文件/真实接口。
- 不允许用 `Task.CompletedTask`、空 `catch`、`// TODO` 占位掉生产路径上的真实逻辑。
- 不允许为了让测试通过而放宽生产代码（例如加 `if (IsTest)`、跳过校验）。
- 做不到的部分如实说明，给出验证路径，不粉饰。

## 2. 最小改动与影响面

- 只改与目标直接相关的代码；不顺手重构、不统一风格、不删除无关代码。
- 修改共享代码前先确认谁在依赖它（`Grep` 调用点），列出影响面。
- 破坏性操作（删除文件、覆盖配置、发布、push）先确认。
- 每完成一个可验证的改动就 `git add` 对应文件；**不 push、不 commit 无关改动、不还原别人的工作区改动**。

## 3. 动效规范（本项目最常踩的坑）

### 3.1 只准动画这几类属性

| 允许 | 说明 |
|---|---|
| `RenderTransform`（`TransformOperationsTransition`） | 位移/缩放，只走渲染 |
| `Opacity`（`DoubleTransition`） | 合成层 |
| 颜色 / 画刷 | 重绘成本可控 |

**禁止**动画 `Width`、`Height`、`Margin`、`Padding`、`Grid.Column/Row` 等布局属性：每一帧都会让整棵窗口重新测量/排布，表现为「切换卡、条抽搐」。需要位移就用 `RenderTransform`，需要尺寸变化就换思路（缩放、裁剪、`Clip`）。

### 3.2 页面切换

- 页面实例**常驻** `PageStage`，切换只改 `IsVisible`；**禁止**每次切页重新给 `ContentControl.Content` 赋值（整棵页面子树重新 attach，实测单次同步阻塞 45–155ms）。
- 页面生命周期靠 `Loaded`/`Unloaded`：首次挂载由视觉树发，之后由 `MainWindow.Navigation.cs` 手动补发，语义必须与「重新挂载」一致（刷新、停表、释放）。
- 整页过渡只做 `translateY` + 轻透明度，时长 320ms/220ms、位移 ≥48px。**位移小于 ~48px 或整页从全透明淡入，用户会认为「没有动画」**。
- **禁止**用 `RenderTargetBitmap` 给整页拍快照做过渡（每次 5–43ms + 千像素位图分配）。

### 3.3 时长与缓动基准

| 场景 | 时长 | 缓动 |
|---|---|---|
| 导航条挤压 / 伸展 | 170ms / 300ms | `CubicEaseIn` / `CubicEaseOut` |
| 页面切换入场 / 出场 | 320ms / 220ms | `CubicEaseOut` / `CubicEaseIn` |
| 内容逐行羽化（`ListReveal`） | 见实现 | 分段延迟 + 淡入 |
| Modal / 提示滑入 | 见实现 | `CubicEaseOut` |

- 位移**不要**用 `BackEase*` / `ElasticEase*` 做过冲：Avalonia 12 的这些缓动没有 `Amplitude`，固定公式的过冲在跨列表位移上会甩出几十像素。
- 程序化改动选中项（`RestoreCommittedSelection`）必须**不**驱动导航条动画，否则条会「过去→弹回→再过去」。

### 3.4 性能预算

- 单次导航的 UI 线程同步工作 **≤16ms（一帧）**；超过就必须优化，不允许把卡顿归因于「机器慢」。
- 动画期间不允许触发全窗布局；不允许在动画帧里做 I/O、反射建页、模板应用。
- 大列表必须虚拟化，禁止一次性实例化全部行。

## 4. 代码组织

- `MainWindow` 按职责拆 partial：`MainWindow.xaml.cs`（外壳/导航条）、`MainWindow.Navigation.cs`（路由与切页）。
- 页面放 `src/Starcloud.App/Views/`；外壳服务放 `src/Starcloud.App/Shell/`；可复用控件放 `Views/Controls/`。
- 动效常量集中在使用处顶部（如 `PageSlideOffset`、`PageEnterDuration`），不要散落魔法数字。
- 路由表来自 `BuiltinShellPlugin.PageDefinitions` / 内核贡献点，**不要**在 `MainWindow` 里硬编码页面类型。

## 5. 验证闭环

任何改动必须走完：

```powershell
# 1. 客户端在跑会锁住 exe
Stop-Process -Name Starcloud.App -Force -ErrorAction SilentlyContinue

# 2. 构建
dotnet build src/Starcloud.App/Starcloud.App.csproj -c Debug -v q --nologo

# 3. 相关测试
dotnet test tests/Starcloud.App.Tests/Starcloud.App.Tests.csproj --filter "FullyQualifiedName~<相关测试>" --nologo -v q

# 4. 全量测试（提交前必跑）
dotnet test tests/Starcloud.App.Tests/Starcloud.App.Tests.csproj --nologo -v q

# 5. 启动开发版给用户验证
Start-Process "src\Starcloud.App\bin\Debug\net10.0\Starcloud.App.exe"
```

- 每个缺陷修复都要有**回归测试**守卫（`tests/Starcloud.App.Tests/`）。
- **动画测试必须用 `window.CaptureRenderedFrame()` 推进时钟**；`AvaloniaHeadlessPlatform.ForceRenderTimerTick()` 单独调用不足以推进窗口内控件的过渡动画（实测位移停在中间值不动）。
- 已知偶发：`ContentDownloadDialogFlowTests` 在整轮并发下偶发失败，单独复跑通过即可，不要为它改生产代码。
- headless 测试只能证明「动画被接线并插值」，**不能**证明「肉眼可见」。动效类改动必须启动客户端由用户确认。
- 用户反馈「还是不行」时，先回到证据（探针/测量），不要连续盲改参数。

## 6. 与用户协作

- 回复中文，直接给结论与改动清单，不写客套话。
- 报告失败时给原始错误与下一步，不隐藏、不美化。
- 未经允许不操作鼠标键盘（可启动客户端）；不代替用户点击界面验证。
- 一次只推进一件事；跨模块的大改先给方案与影响面，等确认。
