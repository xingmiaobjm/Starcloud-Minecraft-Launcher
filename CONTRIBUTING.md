# 参与 Starcloud 开发

## 环境

- .NET SDK 10.0.100+（见 `global.json`，允许 `latestFeature` 前滚）
- Windows 10/11 为当前主要开发平台；macOS / Linux 构建见 CI
- 克隆后无需同级 Stellaria 源码：`NuGet.Config` 已把 `packages/` 作为本地源

```powershell
dotnet build Starcloud.slnx -c Debug
dotnet test Starcloud.slnx -c Debug
dotnet run --project src/Starcloud.App
```

## 分支

- `main`：可发布历史，只接受 PR
- `alpha`：日常集成分支
- 功能与修复用短分支：`feat/<topic>`、`fix/<topic>`、`refactor/<topic>`、`docs/<topic>`、`chore/<topic>`

## 提交信息

采用 [Conventional Commits](https://www.conventionalcommits.org/)：

```
<type>(<scope>): <subject>
```

| type | 用途 |
|---|---|
| `feat` | 新功能 |
| `fix` | 缺陷修复 |
| `docs` | 文档 |
| `style` | 格式调整（不改行为） |
| `refactor` | 重构（不改行为） |
| `perf` | 性能优化 |
| `test` | 测试 |
| `build` | 构建系统 / 依赖 |
| `ci` | CI 配置 |
| `chore` | 杂项 |
| `revert` | 回滚 |

示例：

```
feat(kernel): 新增依赖循环检测
fix(app): 修复版本列表空引用
docs: 补充插件签名与权限说明
```

- 第一行写“做了什么”，正文写“为什么”；一个提交只做一件事
- 不在提交信息里粘贴密钥、token、个人路径
- 不直接向 `main` 强推

启用本地模板与钩子：

```powershell
git config --local commit.template .gitmessage
git config --local core.hooksPath .githooks
```

## PR

- 标题同样使用 Conventional Commits（squash 后作为提交标题）
- 说明改了什么、为什么改、怎么验证；UI 改动附截图
- 提交前跑 `dotnet test Starcloud.slnx -c Debug`，CI 必须通过
- 不混入无关格式化或重构

## 代码规范

- 遵循根目录 `.editorconfig`；C# 使用 4 空格、文件级 namespace、nullable 开启
- **避免上帝类**：一个类只承担一类职责。文件超过约 600 行或公开成员超过 30 个时，优先按职责拆分；`partial` 只是拆文件，不算拆分职责
- 组合根（`AppServices`、Bridge 启动）只做装配，业务逻辑放到 Core 服务或独立处理器
- 不新增静态可变全局状态；优先构造函数注入与 `Starcloud.Kernel` 契约
- `Starcloud.Kernel` 不引入平台或具体功能代码，保持 `net10.0` 零平台依赖
- 下载、启动、渲染、账户等功能通过插件 / 服务实现，不写进内核
- 公共 API 与行为变更同步更新 `docs/` 和测试
