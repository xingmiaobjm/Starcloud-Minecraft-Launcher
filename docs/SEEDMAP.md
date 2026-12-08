# 种子地图（Seed Map）

Java 版 Minecraft 群系地图，基于 MIT 许可的 [Cubiomes](https://github.com/Cubitect/cubiomes)
在本机生成，不依赖服务器、不上传种子。

## 现状（2026-11-28，Android MVP）

- 原生引擎：`native/seedmap/seedmap_api.c` + `third_party/cubiomes`（pin `e61f905`）。
- 支持版本：Cubiomes 1.18.x–1.21 Winter Drop；UI 只列 1.18+。
- Android `.so`：`x86_64` / `arm64-v8a`，NDK 26.1。
- Linux x64 `.so`：WSL2 Ubuntu 24.04 构建，产物在 `Assets/SeedMap/linux-x64/`，
  桌面 head 尚未接入（见「Linux 构建状态」）。
- 手机桌面模式：共享 MainShell →「种子地图」→ 本地回环 HTTP + NativeWebView。
- 已实现：种子输入（数字/文本 Java hashCode）、版本/维度、4/16/64 方块每像素、
  拖拽平移、缩放按钮、坐标 HUD、群系配色（Cubiomes 官方色表）。
- 结构：`sc_seedmap_structures` 用 `getStructurePos` + `isViableStructurePos`
  查视口内尝试点（村庄/神殿/海底神殿/府邸/前哨/古城/试炼密室/要塞/堡垒/末地城等），
  地图上以彩色菱形标记；客户端在 64 bpp 时提示放大。结构位置为近似。
- 出生点：`sc_seedmap_spawn` 估算并在地图上显示白色圆点。
- 史莱姆区块：前端按 Java 32 位公式叠加半透明绿色网格（仅主世界、4 bpp）。
- 验证：seed 0 → (0,0) biome 7（river）；seed 12345；4/16 bpp；
  结构标记点击显示名称/坐标；史莱姆/出生点叠加正常。

## 架构

```
SeedMapPage (Android/Avalonia)
  └─ SeedMapServer（127.0.0.1 随机端口，TcpListener 极简 HTTP）
       ├─ GET /                → 离线 HTML（内联 CSS/JS）
       ├─ GET /api/versions    → Cubiomes 版本列表
       ├─ GET /api/tile?...    → SeedMapRenderer → PNG
       └─ GET /api/biome?...   → 单点群系 id
            └─ SeedMapNative（P/Invoke libseedmap.so）
                 └─ Cubiomes（setupGenerator/applySeed/genBiomes/getSpawn）
```

- 为什么不用 `WebResourceRequested`：`Avalonia.Controls.WebView` 12.1.2 的公开
  `WebResourceRequestedEventArgs` 只有 `Request`，无法回写响应；Android 也没有
  默认 JS→C# 桥。本地回环 HTTP 是跨平台、可调试的替代。
- 服务只监听 `127.0.0.1`，随机端口；Android 明文白名单已放行 127.0.0.1。

## 构建

```powershell
# Windows（桌面 DLL）
cmake -S native/seedmap -B build/seedmap-win -A x64
cmake --build build/seedmap-win --config Release

# Android（NDK 26.1）
$ndk = "$env:LOCALAPPDATA\Android\Sdk\ndk\26.1.10909125"
cmake -S native/seedmap -B build/seedmap-android-x86_64 -G Ninja `
  -DCMAKE_TOOLCHAIN_FILE="$ndk/build/cmake/android.toolchain.cmake" `
  -DANDROID_ABI=x86_64 -DANDROID_PLATFORM=android-26 -DCMAKE_BUILD_TYPE=Release
cmake --build build/seedmap-android-x86_64
# arm64-v8a 同理

# Linux x64（WSL2 Ubuntu 24.04；自动选择 Ninja，产物装到 Assets/SeedMap/linux-x64）
wsl -d Ubuntu-24.04 -- bash tools/build-seedmap-linux.sh
```

Android 产物 `libseedmap.so` 目前随 APK 打包（`Starcloud.Mobile.Host/lib/<abi>/`）；
后续 P4 改为 S3 能力模块下载。

`tools/build-seedmap-linux.sh` 默认构建目录 `build/seedmap-linux-x64`，
产出 `libseedmap.so` 并复制为 `src/Starcloud.App/Assets/SeedMap/linux-x64/libseedmap.so`；
`--no-install` 只构建不落位。

### Linux 构建状态（2026-11-29，子代理验证）

- 环境：WSL2 Ubuntu 24.04，gcc 13.3.0，cmake 3.28.3，ninja。
- `native/seedmap/CMakeLists.txt` 现有配置已覆盖 Linux，无需改动：8 个 Cubiomes
  源文件、`-O2 -fwrapv -fvisibility=hidden`、链接 `m`，`SC_EXPORT` 保证 8 个
  `sc_seedmap_*` 符号导出。
- 产物：`src/Starcloud.App/Assets/SeedMap/linux-x64/libseedmap.so`，
  606,144 字节，SHA-256
  `f0db2dfb1c10febc6a414053bbf5a8794464651588ae1a2207d349722a0c3910`。
- 自检（ctypes 直接加载上述仓库内文件）：`sc_seedmap_api_version()=1`、
  `sc_seedmap_mc_count()=29`（newest `1.21 WD`）、seed 0 在 (0,0) 群系 7、
  `sc_seedmap_spawn` = (-32,0)、8×8/4bpp 群系切片 rc=0、配色表非零。
- `Assets/SeedMap/<rid>/` 约定保持不变；`SeedMapPage` 仍只加载
  `win-x64/seedmap.dll`，因此本产物不影响现有 Windows 构建。
- macOS 未构建、未验证。

### macOS / WebAssembly（未验证）

```bash
# macOS 期望产物
cmake -S native/seedmap -B build/seedmap-macos -DCMAKE_BUILD_TYPE=Release
cmake --build build/seedmap-macos
# build/seedmap-macos/libseedmap.dylib

# WebAssembly（没有加载端，仅 schema 预留）
emcmake cmake -S native/seedmap -B build/seedmap-wasm -DCMAKE_BUILD_TYPE=Release
cmake --build build/seedmap-wasm
```

打包脚本约定 wasm 产物为 `build/seedmap-wasm/seedmap.wasm`；Emscripten 的实际
输出名可能是 `libseedmap.so`/`seedmap.js` + `.wasm`，若不同需复制或改名到该路径。
当前没有 wasm 加载端，这个平台条目不能视为可运行。

## 能力模块分发（P4）

### manifest schema 1

`manifest.json` 由 `tools/build-seedmap-capability.ps1` 生成。APK 已依赖的字段
保持原样（`schema`、`capabilities[].{id,name,version,platforms}`，以及每个平台
对象的 `url/sha256/size/archive/entry`）；本任务只新增平台键，不改这些字段。

| 层级 | 字段 | 类型 | 说明 |
| --- | --- | --- | --- |
| 根 | `schema` | int | 固定 `1` |
| 根 | `capabilities` | array | 能力列表 |
| capability | `id` | string | 小写字母数字和 `. _ -`，如 `seedmap` |
| capability | `name` | string | 显示名 |
| capability | `version` | string | 只允许字母数字和 `. _ -`；同时是 URL 路径段 |
| capability | `platforms` | object | key = 平台标签，value = 平台对象 |
| platform | `url` | string | `http/https` 绝对地址，指向 zip |
| platform | `sha256` | string | zip 文件的 SHA-256，64 位小写十六进制 |
| platform | `size` | int | **zip 文件**字节数，不是解压后大小 |
| platform | `archive` | string | 当前只支持 `"zip"` |
| platform | `entry` | string | 归档内相对路径，必须用正斜杠 |

平台标签与归档内路径：

| 平台标签 | `entry` | 本地产物（候选按顺序） | 状态 |
| --- | --- | --- | --- |
| `android-x86_64` | `lib/x86_64/libseedmap.so` | `build/seedmap-android-x86_64/libseedmap.so` | 已打包 0.1.0/0.1.1，APK 使用 |
| `android-arm64` | `lib/arm64-v8a/libseedmap.so` | `build/seedmap-android-arm64-v8a/libseedmap.so` | 已打包 0.1.0/0.1.1，APK 使用 |
| `win-x64` | `bin/win-x64/seedmap.dll` | `build/seedmap-win/Release/seedmap.dll` → `Assets/SeedMap/win-x64/seedmap.dll` | 产物存在，可打包；桌面端直接加载 DLL，未走能力清单 |
| `macos` | `bin/macos/libseedmap.dylib` | `build/seedmap-macos/libseedmap.dylib` → `Assets/SeedMap/macos/libseedmap.dylib` | **缺产物** |
| `linux` | `bin/linux-x64/libseedmap.so` | `build/seedmap-linux-x64/libseedmap.so` → `build/seedmap-linux/libseedmap.so` → `Assets/SeedMap/linux-x64/libseedmap.so` | 产物存在（WSL 构建），可打包；桌面端未走能力清单 |
| `web-wasm` | `bin/web-wasm/seedmap.wasm` | `build/seedmap-wasm/seedmap.wasm` | **缺产物，且无加载端** |

说明：

- 现有 APK 的安装逻辑使用 `android-arm64` / `android-x86_64` 条目；本任务只改
  manifest 生成/校验与发布脚本，未改 APK。新增平台键的运行时兼容性没有在本
  环境验证（未启动模拟器）。
- `win-x64` / `macos` / `linux` 的 entry 路径是 schema 1 的新约定，目前没有
  能力安装器消费；接桌面安装器时以 manifest 的 `entry` 为准。
- HarmonyOS 不在 schema 1 的平台标签内，也没有产物；见文末“仍缺”。

### 手机安装（现有 Android 实现）

- `CapabilityInstaller`：流式下载 + SHA-256 校验 + zip-slip 防护 + staging
  原子落位；`SeedMapPage` 未安装时显示安装面板，安装后配置
  `NativeLibrary.SetDllImportResolver` 指向模块里的 `.so`。
- 已实测：本地清单下载 →
  `files/capabilities/seedmap/0.1.0/lib/x86_64/libseedmap.so` → 地图正常渲染。

### 打包与校验

```powershell
# 默认 auto：打包当前存在的平台产物，并打印被跳过的平台
pwsh -File tools/build-seedmap-capability.ps1 -Version 0.1.2

# 正式发布要求六个平台齐全：缺一个就失败
pwsh -File tools/build-seedmap-capability.ps1 -Version 0.1.2 -Platforms all

# 只打部分平台
pwsh -File tools/build-seedmap-capability.ps1 -Version 0.1.2 `
  -Platforms android-arm64,android-x86_64,win-x64,linux
```

- zip 由脚本按 `entry` 路径直接写入，条目统一为正斜杠；旧版
  `Compress-Archive` 生成的 `lib\x86_64\...` 条目会被 `-Verify` 警告。
- 打包后立即解压 entry、重算 SHA-256 并与源文件比对；不一致直接失败。
- 同一 `-Version` 默认拒绝覆盖，需显式 `-Force`；发布产物应视为不可变。
- 版本只允许字母数字和 `. _ -`，避免 manifest 路径被 `../` 之类污染。

只校验本地 zip 与 manifest（不构建、不联网、不上传）：

```powershell
pwsh -File tools/build-seedmap-capability.ps1 -Verify -Out releases/capabilities
```

`-Verify` 检查：JSON/schema、必填字段、`sha256` 格式、`size`、URL 绝对地址、
entry 路径穿越、zip 可读性、entry 是否存在、重复条目、SHA-256/大小是否一致、
未被引用的多余 zip、同一能力是否混用多个源主机。每个平台都会打印实际
`size` 与 `sha256`，并汇总“平台覆盖/未包含”的标签。退出码：`0` 通过，
`1` 有错误，`2` 有警告且加了 `-Strict`。

### 本地测试源与官方源

两者用**不同的输出目录 + 不同的 `-BaseUrl`** 生成。manifest 里的 url 是绝对
地址，所以 App 设置里的清单地址和 manifest 内容必须指向同一套源。

```powershell
# 本地测试源（Android 模拟器访问宿主机用 10.0.2.2）
pwsh -File tools/build-seedmap-capability.ps1 -Version 0.1.2 `
  -Platforms android-arm64,android-x86_64 `
  -Out releases/capabilities-local `
  -BaseUrl http://10.0.2.2:8766

python -m http.server 8766 --directory releases/capabilities-local
# 手机设置里的能力清单地址：http://10.0.2.2:8766/manifest.json
```

- 真机不能用 `10.0.2.2`，改成开发机局域网 IP，并放行防火墙端口。
- 官方源是脚本默认值：`https://starcloud.cn-nb1.rains3.com/capabilities`，
  默认输出目录 `releases/capabilities`；清单地址为
  `https://starcloud.cn-nb1.rains3.com/capabilities/manifest.json`。
- 不要把本地和正式条目混在同一个 manifest：`-Verify` 会警告多源主机。
- `releases/capabilities-local` 里同时存在 0.1.0 的旧 zip 和 0.1.1 的当前
  清单；旧 zip 会被报为未被引用的 orphan，不影响当前清单。

### 发布（需要用户凭证，默认不上传）

`tools/publish-capabilities.ps1` 默认 dry-run：先调用 `-Verify`，再按
“先 zip、最后 manifest”的顺序打印每个对象的 key、大小、SHA-256 和目标 URL，
**不联网、不上传**。

```powershell
# 1) 预演（默认，不需要凭证）
pwsh -File tools/publish-capabilities.ps1 -Source releases/capabilities

# 2) 真正上传：必须显式 -Upload，且凭证只能来自环境变量或参数
$env:RAINS3_ACCESS_KEY = "<access-key>"
$env:RAINS3_SECRET_KEY = "<secret-key>"
$env:RAINS3_ENDPOINT   = "https://<s3-api-endpoint>"   # S3 API 地址
$env:RAINS3_REGION     = "<region>"                    # 可选，默认 us-east-1
pwsh -File tools/publish-capabilities.ps1 -Source releases/capabilities -Upload
```

- 只发布 manifest 实际引用的 zip；旧版本/孤儿 zip 会打印 `skip` 且不上传。
- S3 PUT 会覆盖同名对象；发布前确认版本号，避免覆盖仍在使用的 zip。
- 脚本不发送 `x-amz-acl`，沿用桶策略（公共桶应已允许匿名读）；若桶要求对象级
  ACL，需要自行扩展脚本。
- 会从 manifest 的平台 URL 反推基址并与 `-BaseUrl` 比对；本地 manifest 配正式
  `-BaseUrl`（或反向）会直接失败，避免把本地清单发到正式域名。发布本地源时
  必须同时传 `-BaseUrl http://10.0.2.2:8766` 这类与 manifest 一致的地址。
- `RAINS3_ENDPOINT` 是 S3 API 端点，不一定等于公开下载域名
  `starcloud.cn-nb1.rains3.com`；以 RainS3 控制台为准。
- 也兼容 `AWS_ACCESS_KEY_ID` / `AWS_SECRET_ACCESS_KEY` /
  `AWS_ENDPOINT_URL_S3` / `AWS_REGION`。
- 凭证优先级：参数（`-AccessKey`/`-SecretKey`）> RainS3 环境变量 > AWS 环境变量。
  参数会进入 shell 历史和进程列表，优先用环境变量。
- 脚本只打印 `credentials: <set>`，不打印任何密钥；也不会写入文件或日志。
- 只加 `-Upload` 但缺凭证会直接失败，不发起网络请求。
- 上传使用 S3 SigV4 PUT（路径式，或 host 以 `<bucket>.` 开头的虚拟主机式）。
  签名算法已用 botocore 对固定测试向量交叉校验（签名一致）；但本机没有凭证，
  **真实网络 PUT 未执行过**。首次使用请先在测试 bucket 验证 endpoint/region，
  再对正式 bucket 操作。
- `-StrictVerify` 会把校验警告也当作失败，拒绝发布。

### 当前清单审计（2026-11-29）

- `releases/capabilities/manifest.json`（0.1.0）与
  `releases/capabilities-local/manifest.json`（0.1.1）都只有两个 Android 平台；
  macOS/Linux/win-x64/web-wasm 未进入已生成的清单。
- 两个清单的 `sha256`/`size` 与本地 zip 一致（`-Verify` 0 错误）。
- 这两个版本的 zip 由旧脚本 `Compress-Archive` 生成，条目是
  `lib\x86_64\libseedmap.so`，manifest entry 是
  `lib/x86_64/libseedmap.so`；`-Verify` 会给出反斜杠警告。新脚本改为正斜杠，
  重新打包后应消失。若要覆盖同版本，需显式 `-Force`，但更推荐发新版本。
- `releases/capabilities-local` 还存在 0.1.0 的旧 zip，未被当前 manifest 引用。

### 仍缺

- macOS、WebAssembly 的本地产物；HarmonyOS 产物与平台标签也未定义。
- `win-x64` / `linux` 的 zip 现在可以生成，但桌面端还没有“从能力清单安装/
  解压”的消费端；Linux 产物已由 WSL 构建（见「Linux 构建状态」）。
- RainS3 的 S3 endpoint、region 和写凭证；本任务未上传任何对象。


## 桌面端接入

- 引擎/服务抽到共享库 `src/Starcloud.SeedMap`（net10.0，引用 Starcloud.Core）：
  `SeedMapNative`（P/Invoke）、`SeedMapRenderer`（群系→PNG）、
  `SeedMapServer`（127.0.0.1 极简 HTTP）。
- 桌面 `Starcloud.App` 新增「种子地图」路由（导航在「存档」之后），
  `Views/SeedMapPage.xaml` 用 `NativeWebView` 加载本地回环页面。
- Windows 引擎 `Assets/SeedMap/win-x64/seedmap.dll`（MSVC 构建，`/utf-8`；
  非 MSVC 用 `-fwrapv`）随 Content 复制；缺失时页面显示错误而不是空白。
- 手机端引用同一 `Starcloud.SeedMap` 工程，避免两份引擎/服务实现。
- 实测：桌面 App 选中「种子地图」正常渲染 seed 0 的群系、结构、出生点。

## 精度与边界

- 群系：由 Cubiomes 复现 Java 版世界生成，1.18+ 基本精确。
- 结构（未实现）：Cubiomes 只做尝试点 + 群系可行性，少数结构会误报/漏报；
  不做方块级地表判定。
- 基岩版、截图反推种子：不做。
- 版本映射：启动器版本号（如 1.21.11）需映射到 Cubiomes 枚举；
  UI 显示 Cubiomes 名称（如 `1.21 WD`），不支持的版本明确不列出。
