# 种子地图（Seed Map）

Java 版 Minecraft 群系地图，基于 MIT 许可的 [Cubiomes](https://github.com/Cubitect/cubiomes)
在本机生成，不依赖服务器、不上传种子。

## 现状（2026-11-28，Android MVP）

- 原生引擎：`native/seedmap/seedmap_api.c` + `third_party/cubiomes`（pin `e61f905`）。
- 支持版本：Cubiomes 1.18.x–1.21 Winter Drop；UI 只列 1.18+。
- Android `.so`：`x86_64` / `arm64-v8a`，NDK 26.1。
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
# Windows（桌面 DLL，待接入桌面 head）
cmake -S native/seedmap -B build/seedmap-win -A x64
cmake --build build/seedmap-win --config Release

# Android（NDK 26.1）
$ndk = "$env:LOCALAPPDATA\Android\Sdk\ndk\26.1.10909125"
cmake -S native/seedmap -B build/seedmap-android-x86_64 -G Ninja `
  -DCMAKE_TOOLCHAIN_FILE="$ndk/build/cmake/android.toolchain.cmake" `
  -DANDROID_ABI=x86_64 -DANDROID_PLATFORM=android-26 -DCMAKE_BUILD_TYPE=Release
cmake --build build/seedmap-android-x86_64
# arm64-v8a 同理
```

产物 `libseedmap.so` 目前随 APK 打包（`Starcloud.Mobile.Host/lib/<abi>/`）；
后续 P4 改为 S3 能力模块下载。

## 能力模块分发（P4）

- `tools/build-seedmap-capability.ps1`：把 Android 双 ABI 的 `libseedmap.so` 打成
  `seedmap-android-{x86_64,arm64}.zip`，算 SHA-256/size，生成 `manifest.json`
  （schema 1，platforms: url/sha256/size/archive/entry）。
- 正式地址：`https://starcloud.cn-nb1.rains3.com/capabilities/`
  （RainS3 公共桶 `starcloud`，新增 `capabilities/` 前缀；上传需凭证，脚本只生成）。
- 本地测试：`-Out releases/capabilities-local -BaseUrl http://10.0.2.2:8766`，
  在 `releases/capabilities-local` 起 `python -m http.server 8766`；
  手机设置里把能力清单地址改成 `http://10.0.2.2:8766/manifest.json`。
- 手机安装：`CapabilityInstaller` 流式下载 + SHA-256 + zip-slip 防护 + staging
  原子落位；`SeedMapPage` 未安装时显示安装面板，安装后配置
  `NativeLibrary.SetDllImportResolver` 指向模块里的 `.so`。
- 已实测：本地清单下载 → `files/capabilities/seedmap/0.1.0/lib/x86_64/libseedmap.so`
  → 地图正常渲染。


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
