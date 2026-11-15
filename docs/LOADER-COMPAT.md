# Minecraft 加载器安装、识别与启动实现手册

> 本文只描述协议、文件格式、算法和命令行，不绑定任何具体启动器代码库。  
> 记号：`<gameDir>` 游戏根目录；`<mc>` 原版版本号；`<id>` 实例版本 id；`<loaderVer>` 加载器版本；`<libs>` 库目录。  
> 路径分隔符：Windows `;`，macOS/Linux `:`。下文用 `<sep>` 表示。

---

## 目录

1. 通用数据模型
2. 继承与合并
3. 安装器协议
4. 各加载器安装
5. 加载器识别
6. 启动实现
7. 按 MC 小版本矩阵
8. 边界情况
9. 测试与验收
10. 参考来源

---

# 1. 通用数据模型

## 1.1 目录布局

```
<gameDir>/
  versions/
    <id>/
      <id>.json
      <id>.jar              # 只有原版或自带 jar 的实例才有
  libraries/
    <group.path>/<artifact>/<version>/<artifact>-<version>[-classifier].<ext>
  assets/
    indexes/<indexId>.json
    objects/<hash[0:2]>/<hash>
    virtual/<indexId>/...    # 旧版本资源
  natives/<id>/...           # 运行时解压
  launcher_profiles.json
  mods/
  config/
  logs/
```

规则：

- 加载器版本通常**没有**自己的 `<id>.jar`，通过 `inheritsFrom` 使用父版本 jar。
- `versions/<id>/<id>.json` 是唯一权威描述；不要用目录名猜加载器。
- `libraries` 使用 Maven 目录结构；加载器安装器可能把 jar 内嵌在 `maven/` 目录中，需要复制到 `libraries`。
- `natives` 目录应在每次启动前清理或按版本隔离，避免旧 DLL/so 残留。

## 1.2 版本 JSON 字段

| 字段 | 类型 | 含义 | 继承/合并 | 启动用途 |
|---|---|---|---|---|
| `id` | string | 版本 id | 叶子优先 | `--version`、日志、实例标识 |
| `inheritsFrom` | string | 父版本 id | 不合并 | 解析链 |
| `mainClass` | string | Java 主类 | 子覆盖父 | 启动入口 |
| `arguments` | object | 现代参数 `{game:[],jvm:[]}` | 父 + 子追加 | 生成命令行 |
| `minecraftArguments` | string | 旧版单一参数字符串 | 子覆盖父 | 旧版启动；与 `arguments` 互斥 |
| `libraries` | array | 依赖库 | 合并、去重 | classpath、natives、模块路径 |
| `jar` | string | 使用哪个版本的客户端 jar | 子覆盖父 | 旧版继承常用 |
| `assetIndex` | object | 资源索引 | 子覆盖父 | `--assetIndex`、下载资源 |
| `assets` | string | 旧版资源版本名 | 子覆盖父 | 旧版 `--assetsDir`/虚拟资源 |
| `downloads` | object | 客户端/服务端下载信息 | 按 key 合并 | 下载 client jar |
| `javaVersion` | object | `{component, majorVersion}` | 子覆盖父 | 选 Java |
| `logging` | object | 日志配置 | 子覆盖父 | `-Dlog4j.configurationFile` |
| `type` | string | release/snapshot/old_beta/old_alpha | 子覆盖父 | `--versionType` |
| `time`/`releaseTime` | string | 时间戳 | 子覆盖父 | 排序/展示 |
| `minimumLauncherVersion` | int | 最低启动器版本 | 子覆盖父 | 兼容性提示 |
| `clientVersion` | string | 非标准：实例对应的原版版本 | 不合并 | 识别/补全父版本 |
| `legacyClassPath` | array | 非标准：附加 classpath 条目 | 合并 | 追加到 classpath |
| `complianceLevel` | int | 旧版合规级别 | 子覆盖父 | 旧版本资源行为 |

注意：

- 现代版本（1.13+）通常只有 `arguments`，旧版本只有 `minecraftArguments`。两者同时存在时，优先 `arguments`，但要把 `minecraftArguments` 作为回退。
- `assets` 与 `assetIndex.id` 可能不同；旧版用 `assets`，现代用 `assetIndex.id`。
- 加载器生成的 JSON 可能包含非标准字段（`clientVersion`、`legacyClassPath`、`inheritsFrom` 之外的平台字段）；未知字段应保留，不要重写时丢弃。

## 1.3 Library 对象

```json
{
  "name": "net.minecraftforge:forge:1.20.1-47.4.0",
  "downloads": {
    "artifact": {
      "path": "net/minecraftforge/forge/1.20.1-47.4.0/forge-1.20.1-47.4.0.jar",
      "url": "https://maven.minecraftforge.net/...",
      "sha1": "...",
      "size": 123
    },
    "classifiers": {
      "natives-windows": {
        "path": "...",
        "url": "...",
        "sha1": "..."
      }
    }
  },
  "natives": { "windows": "natives-windows", "linux": "natives-linux", "osx": "natives-macos" },
  "extract": { "exclude": ["META-INF/"] },
  "rules": [ { "action": "allow", "os": { "name": "windows" } } ],
  "url": "https://libraries.minecraft.net/"
}
```

### 1.3.1 Maven 坐标解析

格式：

```
<group>:<artifact>:<version>[:<classifier>][@<extension>]
```

算法：

1. 先按最后一个 `@` 拆出扩展名；没有则为 `jar`。
2. 按 `:` 拆分，至少 3 段：`group`、`artifact`、`version`；第 4 段为 `classifier`。
3. 路径：
   ```
   group.Replace('.', '/') + "/" + artifact + "/" + version + "/" +
   artifact + "-" + version + (classifier ? "-" + classifier : "") + "." + extension
   ```
4. 文件名与路径中的版本、classifier 必须原样保留，包括 `+`、`-`、`.`。

示例：

```
net.minecraftforge:forge:1.12.2-14.23.5.2859
→ net/minecraftforge/forge/1.12.2-14.23.5.2859/forge-1.12.2-14.23.5.2859.jar

de.oceanlabs.mcp:mcp_config:1.12.2-20200226.224830@zip
→ de/oceanlabs/mcp/mcp_config/1.12.2-20200226.224830/mcp_config-1.12.2-20200226.224830.zip

net.minecraftforge:mergetool:1.1.5:api
→ net/minecraftforge/mergetool/1.1.5/mergetool-1.1.5-api.jar
```

### 1.3.2 下载 URL 解析

优先级：

1. `downloads.artifact.url` 非空 → 直接用。
2. `library.url` 非空 → `url.TrimEnd('/') + "/" + path`。
3. 否则用默认 Maven：
   - Mojang：`https://libraries.minecraft.net/`
   - Forge：`https://maven.minecraftforge.net/`
   - NeoForge：`https://maven.neoforged.net/releases/`
   - Fabric：`https://maven.fabricmc.net/`
   - Quilt：`https://maven.quiltmc.org/repository/release/`
   - Legacy Fabric：`https://maven.fabricmc.net/`（intermediary 也可能在 `https://maven.legacyfabric.net/`）
   - Ornithe：`https://maven.ornithemc.net/releases/`
   - Cleanroom：`https://repo.cleanroommc.com/releases/`

特殊情况：

- `url` 为空字符串（Forge 1.12.2 的 universal jar 常见）：不能下载，必须从安装器 jar 的 `maven/` 目录复制，或由安装器生成。
- `downloads.artifact` 缺失但 `name` 存在：用默认 Maven + 坐标路径。
- `natives` 库没有普通 artifact 时，只处理 `classifiers`，不要把主 artifact 加入 classpath。
- `rules` 不通过时，整条库跳过（包括 natives）。

### 1.3.3 Natives

1. 读取 `natives` 映射：`windows`、`osx`、`linux`；也接受 `windows-arm64` 等扩展键（如果有）。
2. 取对应 classifier 的 `downloads.classifiers[classifier]`；没有则跳过。
3. 下载后解压到 `natives/<id>/`。
4. `extract.exclude` 中的前缀不复制；常见 `META-INF/`。
5. 解压时保留目录结构，覆盖旧文件；启动前清理该目录可避免 DLL 锁定问题（Windows 需先退出游戏）。
6. JVM 参数加 `-Djava.library.path=<natives>`。

旧版 LWJGL 2 的 classifier 常见：

```
natives-windows
natives-linux
natives-macos
```

新版 LWJGL 3 的 natives 也可能是普通库（带 classifier），按 `rules` 和 `natives` 处理。

## 1.4 rules 求值

```json
{
  "action": "allow",
  "os": { "name": "windows", "version": "^10\\.", "arch": "x86_64" },
  "features": { "has_custom_resolution": true }
}
```

求值算法（与官方行为一致）：

```text
Allowed(rules, ctx):
  if rules is empty or null: return true
  allowed = false
  for rule in rules:
      if Matches(rule, ctx):
          allowed = (rule.action == "allow")
  return allowed
```

- `os.name`：`windows` / `osx` / `linux`。
- `os.arch`：`x86` / `x86_64` / `arm64`；注意 JVM 的 `os.arch` 可能是 `amd64`、`aarch64`，需要归一化。
- `os.version`：正则匹配；不要做字符串相等。
- `features`：每个键都必须等于上下文值；未提供的 feature 视为 `false`。
- 一条规则同时有 `os` 和 `features` 时，全部满足才算匹配。
- 最后一条匹配规则决定结果；没有匹配规则时为 `false`。
- 没有 `rules` 的库/参数默认允许。

常见 features：

```
is_demo_user
has_custom_resolution
has_quick_plays_support
is_quick_play_singleplayer
is_quick_play_multiplayer
is_quick_play_realms
```

## 1.5 参数变量

现代 `arguments` 和旧版 `minecraftArguments` 都使用 `${name}` 占位符。启动前做字符串替换；替换值按“单个 argv 元素”处理，绝不能再按空格拆分。

| 变量 | 值 |
|---|---|
| `${auth_player_name}` | 玩家名 |
| `${version_name}` | 版本 id |
| `${game_directory}` | 游戏根目录绝对路径 |
| `${assets_root}` | `assets` 目录绝对路径 |
| `${assets_index_name}` | `assetIndex.id` 或 `assets` |
| `${auth_uuid}` | 账号 UUID（按账号系统原样；离线模式可生成） |
| `${auth_access_token}` | 访问令牌；离线模式可用任意非空串 |
| `${clientid}` | 客户端 id；没有则空串或省略 |
| `${auth_xuid}` | Xbox 用户 id；没有则空串 |
| `${user_type}` | `msa` / `legacy` / `mojang` |
| `${user_properties}` | 旧版用户属性 JSON；没有则 `{}` |
| `${version_type}` | `release` / `snapshot` / `old_beta` / `old_alpha` |
| `${natives_directory}` | natives 目录 |
| `${launcher_name}` | 启动器名 |
| `${launcher_version}` | 启动器版本 |
| `${classpath}` | 完整 classpath |
| `${classpath_separator}` | `;` 或 `:` |
| `${library_directory}` | `<gameDir>/libraries` |
| `${resolution_width}` | 窗口宽；仅在启用自定义分辨率时提供 |
| `${resolution_height}` | 窗口高 |
| `${quickPlayPath}` | 快速游玩日志路径；可选 |
| `${quickPlaySingleplayer}` | 单人世界名；可选 |
| `${quickPlayMultiplayer}` | 服务器地址；可选 |
| `${quickPlayRealms}` | Realms id；可选 |

实现要点：

- 先替换变量，再判断参数是否为空；空值参数是否保留由加载器/版本决定，通常保留。
- 路径变量使用绝对路径，避免工作目录变化。
- 不要对替换后的值做 shell 转义；直接构造 argv。
- 如果参数本身包含 `${` 但不是已知变量，保留原文，避免误伤。

## 1.6 旧版参数分词

`minecraftArguments` 是单个字符串，例如：

```
--username ${auth_player_name} --version ${version_name} --gameDir ${game_directory} \
--assetsDir ${assets_root} --assetIndex ${assets_index_name} --uuid ${auth_uuid} \
--accessToken ${auth_access_token} --userType ${user_type} \
--tweakClass net.minecraftforge.fml.common.launcher.FMLTweaker
```

分词规则：

1. 空格/Tab 分隔参数，引号内的空格不分割。
2. 支持单引号和双引号；引号本身不进入结果。
3. 支持反斜杠转义引号/空格（按加载器 JSON 的实际写法处理）。
4. `${...}` 内部不分割。
5. 空字符串参数（`""`）保留为空 argv。
6. 不要用 `sh -c` 或 `cmd /c` 执行整串。

伪代码：

```text
SplitLegacy(s):
  args = [], cur = "", quote = 0, escape = false
  for ch in s:
    if escape: cur += ch; escape = false; continue
    if ch == '\\': escape = true; continue
    if quote != 0:
      if ch == quote: quote = 0
      else: cur += ch
    else if ch == '"' or ch == '\'': quote = ch
    else if ch is space/tab:
      if cur != "": args += cur; cur = ""
    else: cur += ch
  if cur != "" or last was quote: args += cur
  return args
```

---

# 2. 继承与合并

## 2.1 解析链

```text
Resolve(id):
  chain = []
  cur = id
  seen = set()
  while cur != null:
    if cur in seen: error "inheritsFrom cycle"
    if len(chain) >= 32: error "inheritsFrom too deep"
    json = read("<gameDir>/versions/" + cur + "/" + cur + ".json")
    if json == null: error "missing parent " + cur
    seen.add(cur)
    chain.append(json)
    cur = json.inheritsFrom
  return chain   # [leaf, ..., root]
```

如果实例是“合并式”整合包（没有 `inheritsFrom`，但字段完整），链只有一层，直接使用。

## 2.2 合并顺序

从根到叶合并：

```text
effective = clone(chain.last)          # root
for child in reverse(chain[0..last-1]): # 从父到子
    Merge(effective, child)
effective.id = chain.first.id
```

### 2.2.1 标量

子存在则覆盖父：

```
mainClass, type, time, releaseTime, minimumLauncherVersion,
jar, assets, assetIndex, downloads, javaVersion, logging, clientVersion
```

`id` 始终使用叶子 id，不使用父 id。

### 2.2.2 libraries

推荐算法：

```text
result = []
index = map<key, position>
for lib in parent.libraries:
    key = Key(lib)          # group:artifact[:classifier]，忽略 version
    index[key] = len(result)
    result.append(lib)
for lib in child.libraries:
    key = Key(lib)
    if key in index:
        result[index[key]] = lib   # 子覆盖父，保持父位置
    else:
        index[key] = len(result)
        result.append(lib)
```

要点：

- 去重键用 `group:artifact:classifier`，**不要**把 version 放进去；否则同库不同版本会同时进入 classpath。
- 子版本覆盖父版本，但保持父列表中的位置，避免 classpath 顺序大幅变化。
- 如果同一 key 在子列表出现多次，以最后一次为准。
- 不要删除带 `natives` 的库；它们可能不在 classpath，但仍需下载/解压。
- `rules` 在最终 classpath 构建时求值，不在合并时删除。

### 2.2.3 arguments

现代：

```text
effective.arguments.game = parent.arguments.game + child.arguments.game
effective.arguments.jvm  = parent.arguments.jvm  + child.arguments.jvm
```

- 父参数在前，子参数在后；保持顺序。
- 不要对重复的 `--add-opens`、`--add-exports` 去重；JVM 允许重复，去重可能改变语义。
- 如果子 JSON 的 `arguments` 缺失，保留父。
- 如果子 JSON 想完全替换父参数，它通常会写成合并式实例（不带 `inheritsFrom`），此时不会走这条路径。

旧版：

```text
effective.minecraftArguments = child.minecraftArguments ?? parent.minecraftArguments
```

- `minecraftArguments` 是完整命令行，子版本存在时**覆盖**，不拼接。
- 如果子版本同时有 `arguments`，优先现代 `arguments`；否则用 `minecraftArguments`。

### 2.2.4 legacyClassPath

```text
if child.legacyClassPath != null:
    effective.legacyClassPath = (parent.legacyClassPath ?? []) + child.legacyClassPath
```

- 这些条目通常是相对 `libraries` 的路径或 Maven 坐标；按加载器 JSON 的实际格式处理。
- 追加到普通 classpath 之后；不要替换普通 classpath。

### 2.2.5 downloads

按 key 合并：`client`、`server`、`client_mappings`、`server_mappings` 等；子覆盖同名 key。

## 2.3 合并后的校验

启动前检查：

- `mainClass` 非空。
- `libraries` 至少包含一个可加入 classpath 的库，或客户端 jar 存在。
- `assetIndex`/`assets` 存在（除非实例明确不需要资源）。
- `javaVersion.majorVersion` 与所选 Java 匹配。
- 旧版 `minecraftArguments` 至少包含 `--username`/`--gameDir` 等必要参数（按版本）。
- 子版本 `inheritsFrom` 的父 JSON 存在；缺失时报告具体 id，不要静默当成原版。

---

# 3. 安装器协议

## 3.1 外部安装器通用流程

很多加载器只提供官方 installer jar。最稳妥的实现是调用官方安装器，而不是复刻其全部逻辑。

```text
InstallWithInstaller(installerJar, gameDir, java, args):
  1. 确保 <gameDir>/launcher_profiles.json 存在；不存在则写入 {"profiles":{}}
  2. 确保目标原版 versions/<mc>/<mc>.json 和 <mc>.jar 存在
  3. 选择 Java（见 1.8/7.1）
  4. 启动：
       java -jar <installerJar> <args> <gameDir>
     常见 args：
       Forge/NeoForge/Cleanroom: --installClient <gameDir>
       Ornithe: install client <mc> OFFICIAL FABRIC --install-dir=<gameDir>
  5. 捕获 stdout/stderr，设置超时（10–30 分钟）
  6. 检查退出码
  7. 验证 versions/<id>/<id>.json 出现且 JSON 可解析
  8. 验证 mainClass、libraries 文件存在
  9. 把版本注册到 launcher_profiles.json（可选）
```

注意：

- 安装器可能修改 `launcher_profiles.json`；先备份，失败时恢复。
- 安装器可能需要 GUI（老版 Forge/LiteLoader/OptiFine）；无头环境要检测并给出明确错误。
- 安装器可能从网络下载；设置代理/镜像时要传环境变量或 JVM 参数，不要假设它读取启动器配置。
- 安装器输出目录可能不是 `--installDir` 参数；以实际写出的 JSON 为准。
- 安装器可能要求以特定 Java 运行（Forge 1.12.2 installer 用 Java 8 最稳；1.20.1 用 Java 17；Cleanroom 用 Java 21）。

## 3.2 `install_profile.json`

Forge 系安装器的核心文件。存在多种代际：

### 3.2.1 旧代：`install` + `versionInfo`

适用于 Forge 1.6.4–1.8.9（以及部分 1.9–1.11 构建）：

```json
{
  "install": {
    "profileName": "Forge",
    "target": "1.7.10-Forge10.13.4.1614-1.7.10",
    "path": "net.minecraftforge:forge:1.7.10-10.13.4.1614-1.7.10",
    "version": "Forge 10.13.4.1614-1.7.10",
    "filePath": "forge-1.7.10-10.13.4.1614-1.7.10-universal.jar",
    "minecraft": "1.7.10"
  },
  "versionInfo": {
    "id": "1.7.10-Forge10.13.4.1614-1.7.10",
    "inheritsFrom": "1.7.10",
    "mainClass": "net.minecraft.launchwrapper.Launch",
    "minecraftArguments": "... --tweakClass cpw.mods.fml.common.launcher.FMLTweaker",
    "libraries": [ ... ]
  }
}
```

安装算法：

1. 从 installer jar 根目录读取 `install.filePath` 指向的 universal jar。
2. 用 `install.path` 解析 Maven 坐标，复制到 `libraries/<maven path>`。
3. 把 `versionInfo` 写入 `versions/<install.target>/<install.target>.json`。
4. 如果 `versionInfo.id` 与 `install.target` 不同，把 `id` 改为 `install.target`，或同时保留别名；实例目录以 `install.target` 为准。
5. 下载 `versionInfo.libraries` 中所有有 URL 的库；无 URL 的库从 installer 的 `maven/` 目录复制。
6. 写入 `launcher_profiles.json`（可选）。

### 3.2.2 过渡代：`spec: 0` + `json` + `maven/`

适用于 Forge 1.12.2 等：

```json
{
  "spec": 0,
  "profile": "forge",
  "version": "1.12.2-forge-14.23.5.2859",
  "path": "net.minecraftforge:forge:1.12.2-14.23.5.2859",
  "minecraft": "1.12.2",
  "json": "/version.json",
  "libraries": [ ... ],
  "processors": []
}
```

特点：

- 没有 `install` 字段；`version.json` 是 installer jar 根目录的独立文件。
- installer jar 内含 `maven/net/minecraftforge/forge/<ver>/forge-<ver>.jar`，即 universal jar。
- `version.json` 中该 Forge 库的 `downloads.artifact.url` 是空字符串，必须复制内嵌 jar。

安装算法：

1. 读取 `install_profile.json`。
2. 读取 installer 内 `json` 指向的 `version.json`，写入 `versions/<profile.version>/<profile.version>.json`。
3. 把 installer 内 `maven/**` 全部复制到 `libraries/**`（保留相对路径）。
4. 下载 `install_profile.libraries` 和 `version.json.libraries` 中有 URL 的库。
5. 不要运行 processors（通常为空）。
6. 校验 `mainClass`、`minecraftArguments`、`--tweakClass`。

### 3.2.3 现代代：`spec: 0/1` + `processors`

适用于 Forge 1.13+、NeoForge、Cleanroom：

```json
{
  "spec": 1,
  "version": "1.20.1-forge-47.4.0",
  "minecraft": "1.20.1",
  "json": "/version.json",
  "data": {
    "MAPPINGS": { "client": "[de.oceanlabs.mcp:mcp_config:1.20.1-...:mappings@txt]" },
    "MC_SLIM": { "client": "[net.minecraft:client:1.20.1-...:slim]" },
    "PATCHED": { "client": "[net.minecraftforge:forge:1.20.1-47.4.0:client]" }
  },
  "processors": [
    {
      "sides": ["client"],
      "jar": "net.minecraftforge:installertools:1.4.1",
      "classpath": ["..."],
      "args": ["--task", "...", "{MINECRAFT_JAR}", "{MC_SLIM}"],
      "outputs": { "{MC_SLIM}": "{MC_SLIM_SHA}" }
    }
  ],
  "libraries": [ ... ]
}
```

安装算法（手动复刻）：

```text
1. 解析 install_profile：
   - spec、version、minecraft、json
   - data、processors、libraries
2. 建立目录：
   - versions/<version>/
   - libraries/
   - <gameDir>/<minecraft>/ 或临时工作目录
3. 写入 version.json：
   - 从 installer 根目录读取 json 指向的文件
   - 写到 versions/<version>/<version>.json
4. 下载 libraries：
   - 有 downloads.artifact.url 的直接下载
   - 无 URL 的从 installer 的 maven/ 目录复制
   - 校验 sha1/size
5. 解析 data：
   - 每项可能是字符串，或 {client,server}
   - 按当前 side 取值
   - 去掉首尾单引号
   - 若形如 [group:artifact:version[:classifier][@ext]]：
       解析为 Maven 坐标，映射到 libraries 下的绝对路径
   - 若是 {KEY}：保留占位，后续替换
   - 否则按字面值
6. 替换内置变量：
   - {INSTALLER} -> installer jar 绝对路径
   - {MINECRAFT_JAR} -> 原版 client jar 绝对路径
   - {ROOT} -> gameDir 绝对路径
   - {LIBRARY_DIR} -> libraries 绝对路径
   - 其他 {KEY} -> data 中的值
7. 按顺序执行 processors：
   - 若 sides 存在且不含 client，跳过
   - 下载 processor.jar 与 classpath 库
   - classpath = processor.jar + classpath 库
   - 从 processor.jar 的 META-INF/MANIFEST.MF 读取 Main-Class
   - 执行 java -cp <classpath> <Main-Class> <args...>
   - 工作目录为 gameDir 或临时目录
   - 检查退出码
   - 对 outputs 中每个 {path: sha1}：
       校验文件存在且 sha1 匹配
8. 安装完成后再次校验 version.json 和 libraries。
```

要点：

- `data` 中的 `[maven]` 是“解析为本地路径”，不是下载指令；对应库必须在 `libraries` 或 installer 的 `maven/` 中。
- `data` 值可能带单引号（如 `'045d...'`），要去掉。
- `processors[].args` 中的 `[maven]` 也要解析为本地路径。
- processor 的 `jar` 本身可能不在 `libraries` 中；需要下载。
- processor 的输出路径可能指向 `libraries` 内的 patched jar；不要写到错误目录。
- `spec: 1` 与 `spec: 0` 的主要差异是数据/处理器细节，按字段处理即可；不要按版本号硬编码。
- 某些 processor 的 `outputs` 为空；仍然要执行。
- 某些 processor 的 `sides` 只有 `server`；客户端安装跳过。
- 手动复刻容易出错；优先运行官方 installer，把上述算法作为 fallback/诊断。

## 3.3 安装器网络与镜像

- Maven 下载：
  - 先 HEAD/GET，支持 302；校验 `sha1`（若提供）和 `size`。
  - 临时文件 `.part`，完成后原子重命名。
  - 失败重试 2–3 次；对 404 不要无限重试。
- 镜像：
  - Forge：`https://maven.minecraftforge.net/`；镜像列表在 installer 的 `mirrorList`，但不要盲目信任，需用户确认。
  - NeoForge：`https://maven.neoforged.net/releases/`。
  - Fabric/Quilt/Legacy：各自 meta 返回的 `url`。
  - Ornithe：`https://maven.ornithemc.net/releases/`。
- 代理：通过 JVM `-Dhttp.proxyHost` 等参数传给安装器；下载器自己也要支持系统代理。
- 并发：库下载可并发 4–8；安装器进程不要并发。
- 完整性：SHA1 校验失败时删除并重试；不要保留损坏文件。

## 3.4 `launcher_profiles.json`

Forge/NeoForge 安装器通常要求该文件存在。最小内容：

```json
{
  "profiles": {}
}
```

安装后可追加：

```json
{
  "profiles": {
    "<profileId>": {
      "name": "<显示名>",
      "type": "custom",
      "created": "2026-01-01T00:00:00.000Z",
      "lastUsed": "2026-01-01T00:00:00.000Z",
      "icon": "data:image/png;base64,...",
      "gameDir": "<gameDir>",
      "lastVersionId": "<id>",
      "javaArgs": "-Xmx4G"
    }
  }
}
```

注意：

- 不要覆盖用户已有的 profiles；读-改-写，保留未知字段。
- 写入前备份；JSON 损坏时不要把整个文件清空。
- 官方启动器可能同时写这个文件；文件锁冲突时重试。

---

# 4. 各加载器安装

## 4.1 Vanilla

安装步骤：

1. 下载 version manifest：`https://launchermeta.mojang.com/mc/game/version_manifest_v2.json`（或官方当前地址）。
2. 选择版本，下载 version JSON。
3. 写入 `versions/<id>/<id>.json`。
4. 下载 `downloads.client` 到 `versions/<id>/<id>.jar`。
5. 下载 `libraries`（含 natives）。
6. 下载 `assetIndex`，再按 index 下载 objects。
7. 旧版本处理 `virtual`/`map_to_resources`。
8. 下载 `logging.client.file`（若有）。

不需要安装器；Java 版本按 7.1。

## 4.2 Forge 旧代（1.6.4–1.8.9）

- 安装器：`forge-<mc>-<ver>-installer.jar`。
- `install_profile.json`：`install` + `versionInfo`，无 processors。
- 安装：见 3.2.1。
- 关键文件：
  - universal jar 在 installer 根目录，文件名由 `install.filePath` 指定。
  - `install.path` 决定 libraries 目标。
  - `versionInfo.inheritsFrom` 通常是 `<mc>`。
- 启动：
  - `mainClass: net.minecraft.launchwrapper.Launch`
  - `--tweakClass cpw.mods.fml.common.launcher.FMLTweaker`（1.7.10）
  - `--tweakClass net.minecraftforge.fml.common.launcher.FMLTweaker`（1.8.9+）
  - Java 8。

## 4.3 Forge 1.12.2

- 安装器：`forge-1.12.2-<ver>-installer.jar`。
- `install_profile.json`：`spec: 0`，`json: "/version.json"`，`processors: []`，无 `install`。
- installer 内 `maven/net/minecraftforge/forge/<ver>/forge-<ver>.jar` 是 universal jar。
- 安装：见 3.2.2。
- `version.json` 特点：
  - `id: 1.12.2-forge-<ver>`
  - `inheritsFrom: 1.12.2`
  - `mainClass: net.minecraft.launchwrapper.Launch`
  - `minecraftArguments` 包含 `--tweakClass net.minecraftforge.fml.common.launcher.FMLTweaker`
  - Forge 库的 `downloads.artifact.url` 为空，必须复制。
- 启动：launchwrapper + FMLTweaker；Java 8。

## 4.4 Forge 1.13–1.16.5

- 安装器：`forge-<mc>-<ver>-installer.jar`。
- `install_profile.json`：`spec: 0`，有 `processors`、`data`、`libraries`、`json`。
- `version.json`：
  - `inheritsFrom: <mc>`
  - `mainClass: cpw.mods.modlauncher.Launcher`
  - `arguments.game`: `--launchTarget fmlclient`, `--fml.forgeVersion`, `--fml.mcVersion`, `--fml.forgeGroup`, `--fml.mcpVersion`
  - `arguments.jvm`：1.13–1.15 可能为 `null`；1.16.5 可能只有 `--add-exports` 等，**没有** `-p`/`-DlibraryDirectory`。以 JSON 为准，不要自行添加模块路径。
- 安装：运行官方 installer `--installClient`，或按 3.2.3 手动执行 processors。
- Java 8。

## 4.5 Forge 1.17+

- 安装器：`forge-<mc>-<ver>-installer.jar`。
- `install_profile.json`：`spec: 1`，processors 更多。
- `version.json`：
  - `mainClass: cpw.mods.bootstraplauncher.BootstrapLauncher`
  - `arguments.game`: `--launchTarget forgeclient`, `--fml.forgeVersion`, `--fml.mcVersion`, `--fml.forgeGroup`, `--fml.mcpVersion`
  - `arguments.jvm` 含：
    - `-DignoreList=...`
    - `-DmergeModules=...`
    - `-DlibraryDirectory=${library_directory}`
    - `-p <module path>`，用 `${classpath_separator}` 连接
    - `--add-modules ALL-MODULE-PATH`
    - `--add-opens` / `--add-exports`
- 安装：官方 installer `--installClient`；Java 16（1.17）、17（1.18–1.20.4）、21（1.20.5+）。
- 启动：BootstrapLauncher；**不要**把 `-p` 的内容放进 `-cp`，也不要重复添加 `--add-modules`。

## 4.6 NeoForge

### 4.6.1 1.20.1 分叉

- Maven 坐标：`net.neoforged:forge:1.20.1-47.1.x`。
- installer jar：`forge-1.20.1-47.1.x-installer.jar`。
- 结构与 Forge 1.20.1 相同：`spec: 1`、processors、BootstrapLauncher、`--launchTarget forgeclient`。
- 版本 JSON 的库组是 `net.neoforged`，不是 `net.minecraftforge`。
- Java 17。

### 4.6.2 1.20.2+

- Maven 坐标：`net.neoforged:neoforge:<20.x>`。
- installer jar：`neoforge-<ver>-installer.jar`。
- 安装：官方 installer `--installClient`。
- `version.json`：BootstrapLauncher、`--launchTarget forgeclient`、`--fml.*`。
- Java 17（1.20.2–1.20.4）、21（1.20.5+）。
- 版本号与 MC 对应：
  - 20.2.x → 1.20.2
  - 20.4.x → 1.20.4
  - 20.6.x → 1.20.6
  - 21.0.x → 1.21
  - 21.1.x → 1.21.1
  - 21.3.x → 1.21.3
  - 21.4.x → 1.21.4
  - 21.5+ → 1.21.5+
  - 更高版本以 Maven metadata 为准。

## 4.7 Fabric

### 4.7.1 Meta API

```
GET https://meta.fabricmc.net/v2/versions/loader
GET https://meta.fabricmc.net/v2/versions/loader/{mc}
GET https://meta.fabricmc.net/v2/versions/loader/{mc}/{loaderVer}/profile/json
```

`/v2/versions/loader/{mc}` 返回数组，元素包含：

```json
{
  "loader": { "maven": "net.fabricmc:fabric-loader:0.15.11", "version": "0.15.11", "stable": true },
  "intermediary": { "maven": "net.fabricmc:intermediary:1.20.1", "version": "1.20.1" },
  "launcherMeta": { "version": 2, "min_java_version": 17, "libraries": { "client": [], "common": [] } }
}
```

profile JSON 示例（实际字段以返回为准）：

```json
{
  "id": "fabric-loader-0.15.11-1.20.1",
  "inheritsFrom": "1.20.1",
  "releaseTime": "...",
  "time": "...",
  "type": "release",
  "mainClass": "net.fabricmc.loader.impl.launch.knot.KnotClient",
  "arguments": {
    "game": [],
    "jvm": ["-DFabricMcEmu= net.minecraft.client.main.Main "]
  },
  "libraries": [
    { "name": "org.ow2.asm:asm:9.6", "url": "https://maven.fabricmc.net/" },
    { "name": "net.fabricmc:intermediary:1.20.1", "url": "https://maven.fabricmc.net/" },
    { "name": "net.fabricmc:fabric-loader:0.15.11", "url": "https://maven.fabricmc.net/" }
  ]
}
```

安装：

1. 选择 loader 版本（稳定版优先）。
2. 下载 profile JSON。
3. 写入 `versions/<profile.id>/<profile.id>.json`。
4. 按 `libraries` 下载所有库。
5. 不需要 processors。
6. 注册 `launcher_profiles.json`（可选）。

启动：

- `mainClass` 直接用 profile 的 `KnotClient`。
- `arguments.jvm` 原样使用，包括 `-DFabricMcEmu= net.minecraft.client.main.Main ` 中的空格；它是一个 argv，不要拆分。
- 不需要模块路径。
- Java 按 MC：1.14–1.16 → 8；1.17 → 16；1.18–1.20.4 → 17；1.20.5+ → 21。

## 4.8 Quilt

### 4.8.1 Meta API

```
GET https://meta.quiltmc.org/v3/versions/loader
GET https://meta.quiltmc.org/v3/versions/loader/{mc}
GET https://meta.quiltmc.org/v3/versions/loader/{mc}/{loaderVer}/profile/json
```

profile 示例：

```json
{
  "id": "quilt-loader-0.20.0-beta.9-1.20.1",
  "inheritsFrom": "1.20.1",
  "mainClass": "org.quiltmc.loader.impl.launch.knot.KnotClient",
  "arguments": { "game": [] },
  "libraries": [
    { "name": "org.quiltmc:quilt-loader:0.20.0-beta.9", "url": "https://maven.quiltmc.org/repository/release/" },
    { "name": "net.fabricmc:intermediary:1.20.1", "url": "..." }
  ]
}
```

安装/启动与 Fabric 相同：

- 写 profile、下载库。
- `mainClass` 用 Quilt 的 KnotClient。
- Quilt 可以加载 Fabric 模组；不要因为看到 `net.fabricmc` 库就判定为 Fabric，先看 `org.quiltmc:quilt-loader`。
- Java 17/21（按 MC）。

## 4.9 Legacy Fabric

- Meta API 与 Fabric v2 同构：
  ```
  https://meta.legacyfabric.net/v2/versions/loader/{mc}
  https://meta.legacyfabric.net/v2/versions/loader/{mc}/{loaderVer}/profile/json
  ```
- profile 示例（1.8.9）：
  - `id: fabric-loader-0.20.1-1.8.9`
  - `inheritsFrom: 1.8.9`
  - `mainClass: net.fabricmc.loader.impl.launch.knot.KnotClient`
  - `arguments: null`
  - 库包含：
    - `net.legacyfabric:intermediary:1.8.9`
    - `net.fabricmc:fabric-loader:0.20.1`
    - `org.lwjgl.lwjgl:lwjgl:2.9.4+legacyfabric.x`
    - `org.lwjgl.lwjgl:lwjgl_util:...`
    - `org.lwjgl.lwjgl:lwjgl-platform:...`
- 安装：写 profile、下载库；无 processors。
- 启动：KnotClient；Java 8。
- 注意：
  - id 可能仍是 `fabric-loader-...`，不要靠 id 前缀识别；靠 `net.legacyfabric` 库。
  - 它替换 LWJGL 2 为 Legacy Fabric 构建；不要再用原版 LWJGL 覆盖。
  - 支持版本以 meta 实际返回为准（常见 1.7.10、1.8.9、1.9.4、1.10.2、1.11.2、1.12.2、1.13.2）。

## 4.10 Ornithe

- 官方 meta：`https://meta.ornithemc.net/v3/versions`。
- 该端点返回的不是 Fabric 标准 `/loader/{game}` 结构，而是：
  - `installer`：安装器版本列表
  - `nests`、`raven`、`sparrow`：映射/中间层工件
  - `intermediaryGenerations`
- 官方安装器：
  - Maven：`net.ornithemc:ornithe-installer:<ver>`
  - URL 示例：`https://maven.ornithemc.net/releases/net/ornithemc/ornithe-installer/<ver>/ornithe-installer-<ver>.jar`
  - 该安装器基于 Quilt 安装器代码，包名仍是 `org.quiltmc.installer`。
- CLI（从安装器字节码可见，实际以 `help` 为准）：
  ```
  java -jar ornithe-installer.jar install <side> <mc> <launcherType> <loaderType> [options]
  ```
  - `side`: `client` / `server`
  - `launcherType`: `OFFICIAL` / `MULTIMC`
  - `loaderType`: `FABRIC` / `QUILT`
  - 选项：
    - `--install-dir=<path>`
    - `--intermediary-generation=<n>`
    - `--no-profile`
    - `--copy-profile-path`
- 推荐：直接运行官方安装器，不要自己拼 Ornithe 的 mappings/nests。
- 安装后：
  - 版本 JSON 的 `mainClass` 可能是 Fabric/Quilt 系 Knot 客户端；
  - 库组包含 `net.ornithemc`（`calamus`、`raven`、`sparrow`、`nests` 等）；
  - 不要假设 id 一定含 `ornithe`。
- Java 8（目标旧版本）。

## 4.11 Babric

- 目标：Beta 1.7.3 的 Fabric 分支。
- 没有稳定的公开 meta 端点可直接套用 Fabric v2（截至 2026-11，常见候选域名无法解析）。
- 安装：
  - 使用 Babric 官方/社区安装器或现成实例；
  - 或从现成实例复制 `versions/<id>/<id>.json` 与 `libraries`。
- 启动：
  - 结构通常与 Fabric 系一致（KnotClient 或 Babric 自己的启动类）；
  - 以版本 JSON 的 `mainClass`/`libraries` 为准；
  - Java 8。
- 识别：库坐标、mainClass、mmc 组件或 id 中包含 `babric`。

## 4.12 LiteLoader

- 官方只提供 GUI installer，没有稳定的无头安装参数。
- 手工安装布局（以版本 JSON 为准）：
  ```
  versions/<mc>-LiteLoader<ver>/<mc>-LiteLoader<ver>.json
  libraries/com/mumfrey/liteloader/<mc>-<ver>/liteloader-<mc>-<ver>.jar
  ```
- 版本 JSON：
  - `inheritsFrom: <mc>`
  - `mainClass: net.minecraft.launchwrapper.Launch`
  - `minecraftArguments` 追加：
    ```
    --tweakClass com.mumfrey.liteloader.launch.LiteLoaderTweaker
    ```
  - `libraries` 包含 `com.mumfrey:liteloader:<ver>` 和 launchwrapper。
- 启动：launchwrapper + LiteLoaderTweaker；Java 8。
- 与 Forge 组合：
  - 版本 JSON 可能同时有多个 `--tweakClass`；
  - 保留安装器写出的顺序，不要重排；
  - 常见顺序是 LiteLoader 在前、Forge 在后，但以实际 JSON 为准。

## 4.13 OptiFine

- 官方只提供 GUI installer；它会修改/生成版本文件，且可能改写原版 jar。
- 不建议自动下载/静默安装；实现应：
  - 检测已有 OptiFine 版本并启动；
  - 或引导用户运行官方 installer。
- 版本 JSON 的两种形态：
  1. 旧代（约 1.7.10–1.16.5）：
     - `mainClass: net.minecraft.launchwrapper.Launch`
     - `--tweakClass optifine.OptiFineTweaker`
     - 库：`optifine:OptiFine:<mc>_HD_U_<x>`、`optifine:launchwrapper-of:<ver>`
  2. 新代（1.17+）：
     - 可能走 ModLauncher/BootstrapLauncher；
     - 使用 `optifine.OptiFineTransformationService` 或安装器生成的启动目标；
     - 以版本 JSON 为准，不要硬编码。
- 启动：
  - 旧代 launchwrapper + OptiFineTweaker；
  - 新代按 JSON 的 mainClass/args；
  - Java：旧代通常 Java 8；1.16.5 可 8/11；新代按 MC。
- 与 Forge 组合：
  - 常见做法是把 OptiFine 作为 mod 放进 `mods/`，此时不需要额外 tweak；
  - 独立 OptiFine 版本才有 tweak/转换服务。

## 4.14 Cleanroom

- 目标：1.12.2；Forge 分支，支持现代 Java（0.4+ 需要 Java 21）。
- 官方 installer：从 `https://repo.cleanroommc.com/releases/` 获取 `com.cleanroommc` 相关 installer。
- 安装：
  - 运行官方 installer（Forge 风格，通常支持 `--installClient`）；
  - 或按 3.2.3 执行 processors；
  - 需要原版 1.12.2 JSON/jar。
- 版本 JSON：
  - `mainClass`/`arguments` 以 installer 产出为准；
  - 库组 `com.cleanroommc:*`；
  - 不要按 Forge 1.12.2 的 launchwrapper 假设，Cleanroom 可能使用不同的启动层。
- 启动：按 JSON；Java 21（0.4+）。

## 4.15 Rift

- 目标：1.13/1.13.2；已停止维护。
- 没有稳定的官方 installer；通过手工版本 JSON 或现成实例安装。
- 版本 JSON：
  - `mainClass: org.dimdev.riftloader.RiftLoader`
  - `libraries` 含 `org.dimdev:rift` / Rift 依赖
  - `inheritsFrom: 1.13.2`（或 1.13）
- 启动：直接按 JSON；Java 8。
- 识别：mainClass 或库坐标；id 可能不含 `rift`。

## 4.16 整合包清单里的加载器

### CurseForge manifest

```json
{
  "minecraft": {
    "version": "1.20.1",
    "modLoaders": [
      { "id": "forge-47.4.0", "primary": true }
    ]
  }
}
```

`id` 前缀：

```
forge-<ver>
fabric-<ver>
quilt-<ver>
neoforge-<ver>
```

安装：

1. 按 `minecraft.version` 安装原版。
2. 按 `id` 选择加载器并安装。
3. 解压 overrides。
4. 下载 manifest 中的 mods（CurseForge CDN）。

### Modrinth `.mrpack`

`modrinth.index.json`：

```json
{
  "dependencies": {
    "minecraft": "1.20.1",
    "fabric-loader": "0.15.11",
    "quilt-loader": "0.20.0",
    "forge": "47.4.0",
    "neoforge": "20.4.237"
  }
}
```

安装：按 dependencies 安装原版 + 加载器；下载 files；解压 overrides。

### MultiMC / Prism

- `mmc-pack.json`：

```json
{
  "components": [
    { "uid": "net.minecraft", "version": "1.20.1" },
    { "uid": "net.minecraftforge", "version": "47.4.0" },
    { "uid": "net.fabricmc.fabric-loader", "version": "0.15.11" }
  ]
}
```

- `patches/*.json` 可能是加载器补丁；实例 JSON 可能是合并式或带 `inheritsFrom`。
- 识别时优先读 `mmc-pack.json` 的组件；`net.minecraft` 给出 MC 版本。

### Technic

- `bin/modpack.jar` 内通常有 `version.json`；解压读取。
- 也可能是 Solder 清单；按清单下载。

---

# 5. 加载器识别

## 5.1 证据来源与优先级

强证据：

1. 版本 JSON 的 `libraries` 坐标。
2. `mainClass`、`arguments.jvm/game`、`minecraftArguments` 中的 tweakClass/launchTarget。
3. `mmc-pack.json` 组件 uid。
4. 安装器产出的 `install_profile.json`（如果实例旁有）。

中证据：

5. 版本 id 前缀。
6. `clientVersion`、`inheritsFrom`、`jar`。
7. CurseForge/Modrinth 清单的 loader id。

弱证据：

8. 目录名、`mods/` 内容、`config/` 文件名。
9. `releaseTime`/`time`。

原则：**id 可以被用户重命名，不能作为唯一依据**；优先库坐标和 mainClass。

## 5.2 签名表

| 加载器 | 库坐标 | mainClass | 参数/其他 |
|---|---|---|---|
| Vanilla | 无加载器库 | `net.minecraft.client.main.Main` | 无 tweak/launchTarget |
| Forge 旧代 | `net.minecraftforge:forge`、`net.minecraftforge:fml`、`net.minecraft:launchwrapper` | `net.minecraft.launchwrapper.Launch` | `--tweakClass cpw.mods.fml.common.launcher.FMLTweaker`（1.7.10）或 `net.minecraftforge.fml.common.launcher.FMLTweaker`（1.8.9+） |
| Forge 现代 | `net.minecraftforge:forge`、`cpw.mods:modlauncher` | `cpw.mods.modlauncher.Launcher` | `--launchTarget fmlclient`；`--fml.forgeVersion` |
| Forge Bootstrap | `net.minecraftforge:forge`、`net.minecraftforge:fmlloader`、`cpw.mods:bootstraplauncher` | `cpw.mods.bootstraplauncher.BootstrapLauncher` | `--launchTarget forgeclient`；`-p` |
| NeoForge 1.20.1 | `net.neoforged:forge:1.20.1-*` | BootstrapLauncher | `--launchTarget forgeclient`；库组 `net.neoforged` |
| NeoForge 1.20.2+ | `net.neoforged:neoforge`、`net.neoforged:fmlloader`、`net.neoforged:bus`、`net.neoforged.fancymodloader:*` | BootstrapLauncher | `--launchTarget forgeclient`；新版（26.x）用 `net.neoforged.fml.startup.Client` + `--fml.neoForgeVersion` |
| Fabric | `net.fabricmc:fabric-loader` | `net.fabricmc.loader.impl.launch.knot.KnotClient` | `-DFabricMcEmu= net.minecraft.client.main.Main `；id `fabric-loader-` |
| Quilt | `org.quiltmc:quilt-loader` | `org.quiltmc.loader.impl.launch.knot.KnotClient` | id `quilt-loader-`；可能同时有 `net.fabricmc` 库 |
| Legacy Fabric | `net.legacyfabric:intermediary`、`net.legacyfabric:*` | KnotClient | id 可能是 `fabric-loader-...`；Java 8 |
| Ornithe | `net.ornithemc:*`（`calamus`、`raven`、`sparrow`、`nests`） | 可能是 KnotClient 或 Ornithe 启动类 | 安装器 `ornithe-installer`；id 可能不含 ornithe |
| Babric | 含 `babric` 的坐标 | 含 babric 的启动类 | Beta 1.7.3 |
| LiteLoader | `com.mumfrey:liteloader` | launchwrapper | `--tweakClass com.mumfrey.liteloader.launch.LiteLoaderTweaker` |
| OptiFine | `optifine:OptiFine`、`optifine:launchwrapper-of` | launchwrapper 或 ModLauncher | `optifine.OptiFineTweaker` 或 `OptiFineTransformationService` |
| Cleanroom | `com.cleanroommc:*` | 以 JSON 为准 | id `cleanroom-`；Java 21 |
| Rift | `org.dimdev:rift` | `org.dimdev.riftloader.RiftLoader` | id 可能不含 rift |

## 5.3 优先级

当一个实例同时命中多个加载器时，选一个“主加载器”，同时保留全部：

```
Cleanroom
> NeoForge
> Forge
> Quilt
> Fabric
> Legacy Fabric
> Ornithe
> Babric
> LiteLoader
> OptiFine
> Rift
> Vanilla
```

理由：

- Cleanroom 是 Forge 分支，必须优先于 Forge。
- NeoForge 1.20.1 使用 `net.neoforged:forge`，必须先于 Forge 判断。
- Quilt 的库列表可能包含 Fabric 库，必须先于 Fabric。
- Legacy Fabric 使用 `net.fabricmc:fabric-loader`，但库中有 `net.legacyfabric`，必须先于 Fabric。
- Ornithe/Babric 是 Fabric 分支，必须先于 Fabric。
- Forge + OptiFine/LiteLoader 是混合实例；主加载器是 Forge，`allKinds` 包含两个。

## 5.4 MC 版本提取

按以下顺序取第一个可信值：

1. `--fml.mcVersion`（Forge/NeoForge 参数）。
2. `clientVersion` 字段。
3. `mmc-pack.json` 中 `uid == "net.minecraft"` 的 `version`。
4. `inheritsFrom` 链的根 id（若像版本号）。
5. 版本 id 中的版本号 token。
6. `jar` 字段。
7. `assetIndex.id`（仅作弱证据）。

注意：

- `id` 可能是 `1.20.1-forge-47.4.0`、`fabric-loader-0.15.11-1.20.1`、`1.7.10-Forge10.13.4.1614-1.7.10`；不能只取第一段。
- 对 `1.7.10-Forge...`，第一段是 `1.7.10`；对 `fabric-loader-...-1.20.1`，最后一段是 MC。
- 对 `neoforge-20.4.237`，版本号 20.4 映射到 MC 1.20.4，但优先用 `--fml.mcVersion`/JSON。
- 快照 id 可能含日期（`24w14a`）；不要用语义版本解析器。

## 5.5 加载器版本提取

1. 库坐标中的 version：
   - `net.minecraftforge:forge:<mc>-<forgeVer>` → `<forgeVer>`。
   - `net.neoforged:neoforge:<ver>` → `<ver>`。
   - `net.fabricmc:fabric-loader:<ver>` → `<ver>`。
   - `org.quiltmc:quilt-loader:<ver>` → `<ver>`。
   - `com.mumfrey:liteloader:<ver>` → `<ver>`。
2. `--fml.forgeVersion`。
3. mmc 组件 version。
4. id 前缀后的版本段。
5. 安装器 `install_profile.version`。

## 5.6 识别伪代码

```text
Detect(instanceDir, versionId):
  chain = ReadChain(instanceDir, versionId)       # leaf..root, may be empty
  docs = chain + ReadMmcPack(instanceDir)
  kinds = set()
  evidence = []

  libs = all library names in docs
  mains = all mainClass values
  gameArgs = all arguments.game + tokenized minecraftArguments
  jvmArgs = all arguments.jvm
  ids = [versionId] + [doc.id for doc in docs]
  mmcUids = components uids

  if any lib starts with "com.cleanroommc:" or id starts "cleanroom": add Cleanroom
  if any lib is "net.neoforged:forge" or starts "net.neoforged:neoforge" or "net.neoforged:fmlloader": add NeoForge
  if any lib starts "net.minecraftforge:forge" or "net.minecraftforge:fml" or main is launchwrapper with FMLTweaker: add Forge
  if any lib is "org.quiltmc:quilt-loader" or main contains "quilt": add Quilt
  if any lib is "net.legacyfabric:intermediary" or any lib starts "net.legacyfabric:": add LegacyFabric
  if any lib is "net.fabricmc:fabric-loader" or main is KnotClient: add Fabric
  if any lib contains "ornithemc" or "calamus": add Ornithe
  if any lib contains "babric": add Babric
  if any lib is "com.mumfrey:liteloader" or any arg contains "LiteLoaderTweaker": add LiteLoader
  if any lib is "optifine:OptiFine" or arg contains "OptiFineTweaker" or "OptiFineTransformationService": add OptiFine
  if any lib starts "org.dimdev:" or main is "org.dimdev.riftloader.RiftLoader": add Rift

  # 混合：保留所有；主加载器按优先级选
  primary = first(kinds, priority)
  mc = ExtractMc(...)
  loaderVer = ExtractLoaderVersion(primary, ...)
  return { primary, kinds, mc, loaderVer, evidence }
```

## 5.7 常见歧义

| 现象 | 判定 |
|---|---|
| `net.neoforged:forge` | NeoForge 1.20.1，不是 Forge |
| `net.minecraftforge:forge` + BootstrapLauncher | Forge 1.17+ |
| `net.minecraftforge:forge` + ModLauncher + `fmlclient` | Forge 1.13–1.16.5 |
| `net.minecraftforge:forge` + launchwrapper + FMLTweaker | Forge ≤1.12.2 |
| `net.legacyfabric:*` + Fabric loader | Legacy Fabric |
| `org.quiltmc:quilt-loader` + `net.fabricmc:intermediary` | Quilt |
| `net.ornithemc:*` | Ornithe |
| `com.cleanroommc:*` | Cleanroom |
| Forge + OptiFine 库/tweak | 混合；主 Forge |
| Forge + LiteLoader tweak | 混合；主 Forge |
| 只有 `mods/` 里有 OptiFine | 不能据此判定加载器；OptiFine 可能是 mod |
| 只有 id 含 `forge` | 弱证据；以库/mainClass 为准 |

---

# 6. 启动实现

## 6.1 构建有效版本

1. 读取实例 JSON。
2. 沿 `inheritsFrom` 解析链。
3. 按第 2 节合并。
4. 确定 `client jar`：
   - 若有效版本有 `jar`，用 `versions/<jar>/<jar>.jar`。
   - 否则用父版本/根版本的 `versions/<mc>/<mc>.jar`。
   - 加载器版本自己的 jar 不存在时，不要报错，使用父 jar。
5. 确定 `assetIndex`/`assets`。
6. 确定 Java。

## 6.2 classpath

```text
entries = []
for lib in effective.libraries:
    if not Allowed(lib.rules, ctx): continue
    if lib has natives mapping:
        # 只解压 natives，不加 classpath；除非同时有普通 artifact
        if lib.downloads.artifact != null: entries += lib.path
        continue
    if lib.downloads.artifact == null and lib.name == null: continue
    entries += ResolveLibraryPath(lib)
if effective.legacyClassPath:
    entries += ResolveLegacyClassPath(effective.legacyClassPath)
entries += clientJarPath
dedupe(entries, keep first/last)
classpath = join(entries, <sep>)
```

要点：

- 客户端 jar 通常放最后。
- 去重按绝对路径；不要按文件名。
- 加载器可能通过 `legacyClassPath` 追加 jar；不要忽略。
- 对 Forge 1.17+，Bootstrap 的 `-p` 模块路径是单独的，不要把模块路径塞进 `-cp`；`-cp` 仍要包含普通库和客户端 jar。
- 对 Fabric/Quilt，所有库（包括 loader、intermediary、ASM）都在 `-cp`。
- 对 Forge 1.12.2，universal jar 必须在 `-cp`，否则 FMLTweaker 找不到。

## 6.3 JVM 参数

推荐顺序：

```
java
  [用户内存/GC 参数]
  -Djava.library.path=<natives>
  -cp <classpath>
  [版本 JSON 的 arguments.jvm，按 rules 过滤并替换变量]
  [日志配置参数]
  <mainClass>
  [游戏参数]
```

注意：

- 某些加载器的 `arguments.jvm` 自带 `-cp` 或 `-p`；先检查，避免重复。
- Forge 1.17+ 的 `-p` 必须在 `--add-modules` 之前；按 JSON 原顺序。
- `-DignoreList`、`-DlibraryDirectory`、`-DmergeModules` 是 Forge/NeoForge 启动必需/常用项；不要丢弃。
- `-Djava.net.preferIPv4Stack=true` / `preferIPv6Addresses=system` 由 JSON 决定，不要强制覆盖。
- macOS + LWJGL3（1.13+）通常需要 `-XstartOnFirstThread`；如果 JSON 没写，启动器可补，但不要重复。
- 旧版 Forge 可加 `-Dfml.ignoreInvalidMinecraftCertificates=true -Dfml.ignorePatchDiscrepancies=true` 解决部分环境问题；不是必需项。
- 日志配置：
  - 下载 `logging.client.file`。
  - 取 `logging.client.argument`，把 `${path}` 替换为本地日志配置路径。
  - 作为 JVM 参数加入。
  - 没有 logging 的旧版本跳过。

## 6.4 游戏参数

```text
if effective.arguments != null:
    for arg in effective.arguments.game:
        if not Allowed(arg.rules, ctx): continue
        out += Substitute(arg.value)
else:
    out += SplitLegacy(Substitute(effective.minecraftArguments))
```

补充：

- 自定义分辨率：仅当 `features.has_custom_resolution` 为 true 时加入 `--width`/`--height`。
- 快速游玩：仅当版本支持且用户请求时加入 `--quickPlaySingleplayer` 等。
- 服务器直连：旧版用 `--server`/`--port`；新版可能用 quickPlay。
- Demo：`--demo`。
- 不要重复添加 JSON 已有的 `--username`、`--version` 等。
- 参数值中的空格不需要引号；argv 会保留。

## 6.5 natives 与资源

启动前：

1. 清理/准备 `natives/<id>`。
2. 解压所有匹配当前 OS 的 natives。
3. 确保 `assets/indexes/<index>.json` 存在。
4. 确保 `assets/objects` 中所需对象存在；缺失时按 index 下载。
5. 旧版本：
   - 若 index 有 `virtual`：把 objects 复制/链接到 `assets/virtual/<index>/`。
   - 若 `map_to_resources`：复制到 `resources/`。
   - 启动参数使用对应目录。
6. 设置 `--assetsDir`、`--assetIndex`。

## 6.6 进程启动

- 使用参数数组启动，不经过 shell。
- 工作目录：`<gameDir>`。
- 环境变量：继承系统环境；可注入 `JAVA_HOME`、代理。
- 标准输出/错误：合并到日志文件，实时读取最后 N 行用于错误提示。
- 退出码：0 正常；非 0 读取 `logs/latest.log`、`crash-reports/`。
- 超时：启动阶段 60–120 秒；游戏运行不设超时。
- Windows 文件锁：游戏运行时不要更新/删除 jar；安装器失败时提示先退出游戏。

## 6.7 各加载器启动配方

| 加载器 | mainClass | 必需游戏参数 | JVM/classpath 要点 | Java |
|---|---|---|---|---|
| Vanilla 旧版 | `net.minecraft.client.main.Main` | `minecraftArguments` | `-Djava.library.path`、`-cp` | 8 |
| Vanilla 现代 | `net.minecraft.client.main.Main` | `arguments.game` | `-cp`、logging | 8/16/17/21 |
| Forge ≤1.7.10 | `net.minecraft.launchwrapper.Launch` | `--tweakClass cpw.mods.fml.common.launcher.FMLTweaker` | universal jar 在 `-cp` | 8 |
| Forge 1.8.9–1.12.2 | launchwrapper | `--tweakClass net.minecraftforge.fml.common.launcher.FMLTweaker` | 同上 | 8 |
| Forge 1.13–1.16.5 | ModLauncher | `--launchTarget fmlclient` + `--fml.*` | 按 JSON 的 jvm；通常无 `-p` | 8 |
| Forge 1.17+ | BootstrapLauncher | `--launchTarget forgeclient` + `--fml.*` | `-p`、`--add-modules ALL-MODULE-PATH`、`-DignoreList` | 16/17/21 |
| NeoForge 1.20.1 | BootstrapLauncher | `--launchTarget forgeclient` + `--fml.*` | 同 Forge 1.17+ | 17 |
| NeoForge 1.20.2+ | BootstrapLauncher / `net.neoforged.fml.startup.Client`（26.x） | `--launchTarget forgeclient`；新版 `--fml.neoForgeVersion` | 新版不依赖 `forgeclient`，以 JSON 的 mainClass/args 为准 | 17/21 |
| Fabric | KnotClient | 无特殊 | `-DFabricMcEmu`、全部 loader 库在 `-cp` | 8/16/17/21 |
| Quilt | Quilt KnotClient | 无特殊 | 同 Fabric | 17/21 |
| Legacy Fabric | KnotClient | 无特殊 | `net.legacyfabric` 库、LWJGL2 替换 | 8 |
| Ornithe | 以 JSON 为准 | 无特殊 | 安装器产出的库 | 8 |
| Babric | 以 JSON 为准 | 无特殊 | 以 JSON 为准 | 8 |
| LiteLoader | launchwrapper | `--tweakClass com.mumfrey.liteloader.launch.LiteLoaderTweaker` | LiteLoader jar 在 `-cp` | 8 |
| OptiFine 旧代 | launchwrapper | `--tweakClass optifine.OptiFineTweaker` | OptiFine 库在 `-cp` | 8 |
| OptiFine 新代 | 以 JSON 为准 | 以 JSON 为准 | 转换服务/模块路径 | 按 MC |
| Cleanroom | 以 JSON 为准 | 以 JSON 为准 | 以 JSON 为准 | 21 |
| Rift | `org.dimdev.riftloader.RiftLoader` | 按 JSON | Rift 库在 `-cp` | 8 |
| Forge + LiteLoader | launchwrapper | 两个 `--tweakClass` | 保留顺序 | 8 |
| Forge + OptiFine | launchwrapper/ModLauncher | 按安装方式 | 保留 tweak/转换服务 | 8 |

## 6.8 启动前检查清单

- [ ] `versions/<id>/<id>.json` 可解析。
- [ ] `inheritsFrom` 链完整，无环。
- [ ] `mainClass` 非空。
- [ ] 客户端 jar 存在。
- [ ] 所有 classpath 条目对应文件存在。
- [ ] natives 已解压，`java.library.path` 指向正确目录。
- [ ] `assetIndex`/`assets` 与资源文件存在。
- [ ] Java 主版本匹配。
- [ ] 旧版 `--username`/`--uuid`/`--accessToken` 等参数完整。
- [ ] Forge/NeoForge 的 `--launchTarget` 与 mainClass 匹配。
- [ ] 没有把 `-p` 内容误放进 `-cp`，反之亦然。
- [ ] 多个 tweakClass 顺序与安装器一致。
- [ ] 日志目录可写。

---

# 7. 按 MC 小版本矩阵

> 版本号为示例，安装时以官方 maven/meta 为准；Java 以版本 JSON 的 `javaVersion` 优先。

| MC | Java | Forge 形态 | NeoForge | Fabric 系 | 其他加载器 | 关键备注 |
|---|---|---|---|---|---|---|
| 1.5.2 | 8 | 旧安装器/launchwrapper | — | — | LiteLoader、OptiFine | 旧 assets；`--userProperties` |
| 1.6.4 | 8 | 旧安装器/launchwrapper | — | — | LiteLoader、OptiFine | assets virtual |
| 1.7.10 | 8 | 旧安装器；`10.13.4.1614`；`cpw.mods.fml...FMLTweaker` | — | Legacy Fabric | LiteLoader、OptiFine、GTNH | 两段/三段 Forge 坐标；GTNH 可能用 Java 17/21 + lwjgl3ify |
| 1.8.9 | 8 | 旧安装器；`11.15.1.2318`；`net.minecraftforge.fml...FMLTweaker` | — | Legacy Fabric | LiteLoader、OptiFine | PvP 常用 |
| 1.9.4 | 8 | 旧安装器 | — | Legacy Fabric | LiteLoader、OptiFine |  |
| 1.10.2 | 8 | 旧安装器 | — | Legacy Fabric | LiteLoader、OptiFine |  |
| 1.11.2 | 8 | 旧安装器 | — | Legacy Fabric | LiteLoader、OptiFine |  |
| 1.12.2 | 8 | 过渡代；`spec:0` + `version.json` + 内嵌 universal | — | Legacy Fabric | Cleanroom（Java 21）、LiteLoader、OptiFine | `url` 为空的 Forge 库必须复制 |
| 1.13.2 | 8 | ModLauncher；`fmlclient`；`jvm` 可能为 null | — | Legacy Fabric（若 meta 有） | Rift、OptiFine | Rift 仅 1.13.x |
| 1.14.4 | 8 | ModLauncher；`fmlclient` | — | Fabric | OptiFine |  |
| 1.15.2 | 8 | ModLauncher；`fmlclient` | — | Fabric | OptiFine |  |
| 1.16.5 | 8 | ModLauncher；`fmlclient`；jvm 可能只有 add-exports | — | Fabric | OptiFine（8/11） | 不要自行加 `-p` |
| 1.17.1 | 16 | Bootstrap；`forgeclient`；`-p` | — | Fabric | OptiFine（按版本） | Forge 改模块路径 |
| 1.18.2 | 17 | Bootstrap；`forgeclient` | — | Fabric、Quilt | OptiFine | Quilt 主支持起点 |
| 1.19.2 | 17 | Bootstrap；`forgeclient` | — | Fabric、Quilt | OptiFine |  |
| 1.19.4 | 17 | Bootstrap；`forgeclient` | — | Fabric、Quilt | OptiFine |  |
| 1.20.1 | 17 | Bootstrap；`forgeclient`；47.x | 47.1.x（`net.neoforged:forge`） | Fabric、Quilt | OptiFine | NeoForge 分叉点 |
| 1.20.2 | 17 | Bootstrap；49.x | 20.2.x | Fabric、Quilt | OptiFine |  |
| 1.20.4 | 17 | Bootstrap；49.x | 20.4.x | Fabric、Quilt | OptiFine |  |
| 1.20.6 | 21 | Bootstrap；50.x | 20.6.x | Fabric、Quilt | — | MC 1.20.5+ 要求 Java 21 |
| 1.21 | 21 | Bootstrap；51.x | 21.0.x | Fabric、Quilt | — |  |
| 1.21.1 | 21 | Bootstrap；52.x | 21.1.x | Fabric、Quilt | — |  |
| 1.21.3 | 21 | Bootstrap；53.x | 21.3.x | Fabric、Quilt | — |  |
| 1.21.4 | 21 | Bootstrap；54.x | 21.4.x | Fabric、Quilt | — |  |
| 1.21.5 | 21 | Bootstrap；55.x | 21.5+ | Fabric、Quilt | — |  |
| 1.21.6–1.21.11 | 21 | Bootstrap；55–61.x | 对应 21.x | Fabric、Quilt | — | 以 maven 为准 |
| 26.x / 快照 | 21+ | 以 maven 为准 | 以 maven 为准 | 以 meta 为准 | — | 版本命名可能变化 |

补充：

- Java 版本以 `javaVersion.majorVersion` 为准；上表是回退规则。
- Forge 1.17 用 Java 16；1.18+ 用 17；1.20.5+ 用 21。
- NeoForge 1.20.2–1.20.4 用 17；1.20.5+ 用 21。
- Cleanroom 1.12.2 用 21（0.4+）。
- GTNH/旧整合包可能通过 lwjgl3ify 在 Java 17/21 上运行 1.7.10；不要只看 MC 版本。
- OptiFine 旧代对 Java 8 最稳；Java 17+ 可能失败。
- LiteLoader/Legacy Fabric/Ornithe/Babric/Rift 基本锁 Java 8。

---

# 8. 边界情况

## 8.1 GTNH 与 lwjgl3ify

- 形式：Forge 1.7.10 + 多层 `inheritsFrom` + `lwjgl3ify`/`UniMixins`。
- 识别：
  - 主加载器仍是 Forge；
  - 库中可能有 `me.eigenraven.lwjgl3ify`、`com.gtnewhorizons.retrofuturabootstrap` 等；
  - 不要因为出现非 Forge 库就改判。
- 启动：
  - 按 Forge 1.7.10 的 launchwrapper；
  - 使用整合包提供的 JVM 参数/Java 版本；
  - classpath 顺序敏感，不要随意去重/重排。
- Java：可能是 17/21，不是 8；以实例配置为准。

## 8.2 旧版 assets

- 1.6 以前：asset index 可能带 `virtual: true`；把 objects 复制到 `assets/virtual/<index>/`。
- 部分 1.7.10 包：`map_to_resources: true`；复制到 `resources/`。
- 启动参数仍用 `--assetsDir`；不要只下载 objects 就结束。

## 8.3 缺失父版本

- `inheritsFrom` 指向不存在的版本：报错并给出缺失 id。
- 不要静默把子 JSON 当完整版本；它会缺少客户端 jar、资源、参数。
- 修复：下载父版本，或使用整合包自带的合并式 JSON。

## 8.4 库 URL 为空

- Forge 1.12.2 universal jar：从 installer 的 `maven/` 复制。
- 某些加载器库：由安装器生成到 `libraries`。
- 不要跳过；classpath 缺 jar 会导致 `NoClassDefFoundError`。

## 8.5 重复库/多版本

- 去重键 `group:artifact:classifier`；子版本覆盖父版本。
- 不要按文件名去重；不同 classifier 是不同文件。
- 保留 `natives` classifier，不要误删。

## 8.6 rules 与 features

- 启动器必须提供 features 上下文，否则带 `features` 的参数永远不会被加入。
- 不要忽略 `rules` 直接加入所有 natives；会导致错误平台 DLL。
- `os.version` 用正则，不要字符串比较。

## 8.7 多 tweakClass

- launchwrapper 支持多个 `--tweakClass`。
- 顺序由安装器决定；不要排序/去重。
- Forge + LiteLoader + OptiFine 组合时，缺一个 tweak 会导致对应功能不加载。

## 8.8 Java 模块路径

- Forge 1.17+ / NeoForge：`-p` 是模块路径，`-cp` 是类路径；两者不能混。
- `--add-modules ALL-MODULE-PATH` 必须与 `-p` 配合。
- `-DignoreList` 中的 `${version_name}.jar` 要替换为实际 id。
- 不要把 `-p` 的 jar 同时放进 `-cp`，除非 JSON 明确要求。

## 8.9 壳版本与副本目录

- 壳版本（`1.20.1-forge`）可能 `inheritsFrom` 真实 Forge 版本，但自己的 `mainClass` 写成原版 `net.minecraft.client.main.Main`。
  合并时不能无条件用子层主类覆盖父层，否则 Forge/NeoForge 启动类被降级成原版。
- 壳版本的 `minecraftArguments` 也可能只是纯原版参数；父层已有 `--tweakClass` / `--launchTarget` 时不要被子层覆盖。
- 副本目录（`1.20.1-2`、`26.3-2`）的 `-2` 不是 MC 版本；识别时剥掉纯数字后缀，`-pre` / `-rc` 后缀保留。
- 客户端 jar 回退顺序：实例目录 jar → JSON id jar → `jar` 字段/父版本 id jar。

## 8.10 macOS / Linux / ARM

- macOS + LWJGL3：`-XstartOnFirstThread`；缺失会崩溃。
- macOS 旧版 LWJGL2：可能需要 `-XstartOnFirstThread` 或平台参数，按版本。
- Linux：`java.library.path` 指向 natives；Wayland/X11 与加载器无关。
- ARM64：natives classifier 必须匹配；没有对应 natives 时给出明确错误，不要回退 x86_64。
- 32 位：现代 MC 基本不支持；旧版需要 x86 natives。

## 8.11 路径与编码

- Windows 路径含空格/中文：argv 直接传，不要拼 shell。
- JSON 读写用 UTF-8；不要用系统默认编码。
- 版本 id 可含空格/Unicode；目录名原样保留。
- 日志文件用 UTF-8。

## 8.12 文件锁

- Windows 上游戏运行时会锁定 jar；安装/更新前检测进程并提示退出。
- 安装器失败后不要删除整个 `libraries`；只清理临时文件。

## 8.13 离线模式

- `auth_access_token` 用非空占位；`user_type` 用 `legacy`。
- UUID 可离线生成；确保格式符合版本要求。
- 不要调用需要在线验证的接口；加载器本身可能仍尝试联网，属于游戏行为。

---

# 9. 测试与验收

## 9.1 单元测试

为每个加载器准备最小 JSON fixture：

- 版本 JSON（含 `inheritsFrom`、libraries、mainClass、arguments）。
- mmc-pack.json。
- install_profile.json（旧代/过渡代/现代代）。
- Fabric/Quilt/Legacy profile。

断言：

- 识别出的 `primary`、`allKinds`、`mc`、`loaderVersion`。
- 合并后的 `mainClass`、libraries 顺序、参数顺序。
- rules 求值（windows/linux/osx、features）。
- Maven 坐标解析（classifier、`@zip`、`+` 版本）。
- classpath 构建（去重、natives、客户端 jar 最后）。
- 启动 argv 快照（不实际启动）。

## 9.2 安装集成测试

在临时目录：

1. 放入原版 `<mc>.json` 和空 client jar。
2. 运行安装器/手动安装。
3. 断言：
   - `versions/<id>/<id>.json` 存在且可解析。
   - `mainClass` 正确。
   - 关键库文件存在（launchwrapper、forge universal、fabric-loader、quilt-loader 等）。
   - `launcher_profiles.json` 未被破坏。
4. 清理临时目录。

网络测试可选；CI 中可用缓存/fixture 避免每次下载。

## 9.3 启动集成测试

- 准备测试账号/离线参数。
- 启动到主菜单，等待日志出现加载器标记：
  - Forge: `Forge Mod Loader` / `ModLauncher`
  - NeoForge: `NeoForge`
  - Fabric: `Fabric Loader`
  - Quilt: `Quilt Loader`
  - LiteLoader: `LiteLoader`
  - OptiFine: `OptiFine`
  - Cleanroom: `Cleanroom`
  - Rift: `Rift`
- 超时后强制结束；断言退出前无 `ExceptionInInitializerError`/`NoClassDefFoundError`。
- 不要用“进程还活着”作为成功唯一标准；要检查日志。

## 9.4 版本矩阵

至少覆盖：

- Forge 1.7.10、1.12.2、1.16.5、1.17.1、1.20.1。
- NeoForge 1.20.1、1.20.4、1.21.1。
- Fabric 1.14.4、1.16.5、1.20.1、1.21.1。
- Quilt 1.20.1。
- Legacy Fabric 1.8.9、1.12.2。
- LiteLoader 1.7.10/1.12.2（如可获得）。
- OptiFine 1.12.2/1.16.5/1.20.1（如可获得）。
- Cleanroom 1.12.2。
- Rift 1.13.2（如可获得）。
- 混合：Forge + OptiFine、Forge + LiteLoader。
- GTNH 类多层继承实例。

## 9.5 失败诊断

启动失败时输出：

- 实例 id、主加载器、MC/加载器版本。
- Java 路径/版本。
- mainClass。
- classpath 中缺失的文件。
- 最后 100 行日志。
- 常见原因：
  - Java 版本不匹配。
  - 父版本缺失。
  - Forge universal jar 未复制。
  - `-p`/`-cp` 混淆。
  - natives 未解压/平台错误。
  - 多个 tweakClass 顺序错误。
  - 资源索引缺失。

---

# 10. 参考来源

- Mojang：version manifest、version JSON、assets index、libraries 规范。
- Forge：
  - `https://maven.minecraftforge.net/`
  - installer jar 内的 `install_profile.json`、`version.json`
  - 1.12.2 `install_profile.json` 的 `_comment_` 明确要求不要自动化下载；实现自动安装时应尊重其分发条款。
- NeoForge：`https://maven.neoforged.net/releases/`
- Fabric：`https://meta.fabricmc.net/v2/`
- Quilt：`https://meta.quiltmc.org/v3/`
- Legacy Fabric：`https://meta.legacyfabric.net/v2/`
- Ornithe：`https://meta.ornithemc.net/v3/`、`https://maven.ornithemc.net/releases/`
- Cleanroom：`https://repo.cleanroommc.com/releases/`
- LiteLoader：官方站点/安装器（GUI）。
- OptiFine：官方 installer（GUI）。
- 行为参考（不复制代码）：PrismLauncher/MultiMC、HMCL、PCL2、ATLauncher 的公开文档与实例格式；这些项目多为 GPL，阅读行为后应独立实现。

---

## 附：最小启动伪代码

```text
Launch(instance, account, java, options):
  effective = ResolveAndMerge(instance)
  ctx = BuildContext(effective, account, options)
  javaExe = SelectJava(effective, java, ctx)

  natives = PrepareNatives(effective, ctx)
  assets = PrepareAssets(effective, ctx)
  classpath = BuildClasspath(effective, ctx)
  jvm = BuildJvmArgs(effective, ctx, classpath, natives)
  game = BuildGameArgs(effective, ctx)
  main = effective.mainClass

  argv = [javaExe] + jvm + [main] + game
  process = Start(argv, cwd=ctx.gameDir)
  return process
```
