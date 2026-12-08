# Starcloud 跨端插件规范 v1

> 目标：**一份插件包在 Windows / HarmonyOS / Android 三端可用**。
> 设计原则：声明式、无动态代码；能力显式声明、默认拒绝；平台/版本不兼容时
> 可安装但不可运行，并在界面上说明原因。

## 1. 包格式

- 扩展名：`.scplug`（zip）。各端读取时兼容 `.hmplug`、`.mclplug` / `.zip`。
- 根布局：

```
hello.scplug
├─ manifest.json        # 必须位于根下；兼容“唯一顶层目录”的旧包
├─ assets/              # 可选：图标、图片等静态资源（只读）
└─ README.md            # 可选
```

- 禁止：符号链接、绝对路径、`..` 路径段；单文件 ≤ 16 MB，解压总量 ≤ 64 MB，
  条目数 ≤ 2000，`manifest.json` ≤ 256 KB。
- 插件可变状态**不写回包目录**：宿主放在 `<data>/plugin-data/<id>/state.json`
  （旧版写在包目录 `state.json` 的，首次读取时迁移）。

## 2. manifest.json

字段采用 camelCase；读取器同时接受 snake_case 别名（`spec_version` 等）以兼容早期实现。

```json
{
  "specVersion": 1,
  "apiVersion": 1,
  "id": "com.example.hello",
  "name": "Hello",
  "version": "1.0.0",
  "author": "Example",
  "description": "Declarative panel only.",
  "homepage": "https://example.com",
  "license": "MIT",
  "icon": "assets/icon.png",
  "minLauncherVersion": "0.1.0",
  "platforms": ["windows", "harmonyos", "android"],
  "permissions": ["ui.panel", "ui.toast", "link.open", "state.write"],
  "entries": [
    {
      "id": "main",
      "type": "panel",
      "title": "Hello",
      "widgets": [
        { "id": "intro", "type": "text", "text": "Hello from one package." },
        { "id": "notify", "type": "button", "text": "Say hi",
          "action": { "type": "toast", "message": "Hi!" } },
        { "id": "site", "type": "link", "text": "Open homepage", "url": "https://example.com" },
        { "id": "enable", "type": "switch", "text": "Enable", "key": "enabled", "default": false }
      ]
    }
  ]
}
```

### 2.1 必填与校验

| 字段 | 规则 |
|---|---|
| `specVersion` | 必须为 `1`（未来 v2 由宿主决定是否支持） |
| `apiVersion` | 必须为正整数，宿主支持 `1` |
| `id` | `^[a-z][a-z0-9._-]{0,63}$`；安装目录名 = id |
| `name` | 非空，≤ 80 字符 |
| `version` | 严格 semver（`x.y.z`，可带 `-pre`/`+build`） |
| `author` / `description` | 作者必填；描述 ≤ 1000 字符 |
| `platforms` | 可省略（= 全平台）；元素 ∈ `windows` / `harmonyos` / `android` |
| `minLauncherVersion` | 可省略；宿主 semver 比较 |
| `permissions` | 可省略（= 无）；元素 ∈ 第 3 节白名单 |
| `entries` | 至少 1 个 panel；`entries[].id` 同包内唯一 |

### 2.2 控件

| type | 字段 | 行为 |
|---|---|---|
| `text` | `text` | 只读文本 |
| `button` | `text`、`action` | 执行动作；无权限/未知动作 → 禁用并提示 |
| `link` | `text`、`url` | 仅 `https`；需要 `link.open` |
| `switch` | `text`、`key`、`default` | 布尔状态，需要 `state.write` |

- `widgets[].id` 可省略（回退索引）；用于稳定渲染 key 与状态键。
- 未知 `type`：按 `text` 渲染，不报错（前向兼容）。
- 文本内不做 Markdown/HTML 渲染。

### 2.3 动作

字符串形式（旧包兼容）：`"action": "toast"` + `"message"`。
对象形式（推荐）：

```json
{ "type": "toast", "message": "Hi" }
```

| type | 权限 | 说明 |
|---|---|---|
| `toast` | `ui.toast` | 宿主轻提示 |
| `copy` | `clipboard.write` | 复制 `text`/`message` 到剪贴板 |
| `openUrl` | `link.open` | 打开 `https` 链接 |
| `setState` | `state.write` | 写布尔状态（`key` + `value`） |

未知动作 → 按钮禁用；缺失权限 → 按钮禁用并显示“缺少权限 …”。

## 3. 权限（默认拒绝）

| 权限 | 允许的操作 |
|---|---|
| `ui.panel` | 渲染 entries/widgets（必须声明，否则面板不显示） |
| `ui.toast` | `toast` 动作 |
| `link.open` | `link` 控件、`openUrl` 动作（仅 https） |
| `state.write` | `switch` 控件、`setState` 动作（仅插件自身状态） |
| `clipboard.write` | `copy` 动作 |

宿主必须 fail-closed：未声明权限的控件/动作一律不执行。

## 4. 平台与版本兼容

- 宿主 id：`windows` / `harmonyos` / `android`。
- `platforms` 不含当前宿主 → 插件可安装，但标记**不兼容当前平台**、不可运行。
- `minLauncherVersion` 高于当前启动器 → 可安装，标记**需要更新启动器**。
- `apiVersion` 或 `specVersion` 不支持 → 标记不兼容（不尝试降级执行）。

## 5. 存储与生命周期

- 包内容：`<data>/plugins/<id>/`（只读；升级原子替换）。
- 可变状态：`<data>/plugin-data/<id>/state.json`（键 → 布尔/字符串）。
- 启用状态由宿主记录（不要求插件自管）；卸载删除两处目录。
- 安装来源：本地文件选择、URL 直链（各端至少支持一种；Win/HarmonyOS/Android
  当前分别支持文件选择、URL、URL）。

## 6. 与代码插件（`.mclplug` / Win 专用）的关系

- 本文规范只覆盖**声明式跨端插件**。Windows 仍保留现有代码插件体系
  （JS/Python/声明式 v2），两者在插件页分区展示。
- 一份 `.scplug` 不应携带可执行代码；带代码的包按平台专属插件处理，不属于本规范。

## 7. 参考实现

| 端 | 解析/安装 | 渲染 |
|---|---|---|
| Windows | `Starcloud.Core/Plugins/Portable/*` | `Starcloud.App/Views/PortablePluginsPanel.axaml` + `PortablePluginsModel.cs` |
| HarmonyOS | `entry/src/main/ets/mc/service/PluginHost.ets` | `mc/view/PluginsView.ets` |
| Android | `Starcloud.Mobile.Kernel/Plugins/*` | `Starcloud.Mobile.Ui/Views/PluginsPage.axaml` |

共享样例：`docs/samples/hello.scplug`（text / button / link / switch + 权限）。
