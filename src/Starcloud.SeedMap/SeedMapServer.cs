using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Starcloud.SeedMap;

/// <summary>
/// 种子地图能力宿主：127.0.0.1 上的极简 HTTP 服务。
/// WebView 通过普通 GET 请求瓦片/版本，绕开 Android 上不可用的 JS→C# 桥。
/// 只监听回环，随机端口，进程退出即释放。
/// </summary>
public sealed class SeedMapServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _renderGate = new(2);
    private readonly Task _acceptLoop;
    private int _port;
    private readonly Action<string>? _log;

    private static int DefaultMc => SeedMapVersionTable.Default.CubiomesId!.Value;

    public SeedMapServer(Action<string>? log = null)
    {
        _log = log;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _log?.Invoke($"seedmap server: {BaseUrl}");
        _acceptLoop = AcceptLoopAsync(_cts.Token);
    }

    public int Port => _port;
    public string BaseUrl => $"http://127.0.0.1:{_port}/";

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                continue;
            }
            _ = HandleClientAsync(client, ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 2048, leaveOpen: true);

                var requestLine = await reader.ReadLineAsync(ct);
                if (string.IsNullOrWhiteSpace(requestLine)) return;
                var parts = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) return;

                // 跳过请求头（本服务只处理 GET，无 body）
                while (true)
                {
                    var line = await reader.ReadLineAsync(ct);
                    if (string.IsNullOrEmpty(line)) break;
                }

                var target = parts[1];
                var q = target.IndexOf('?');
                var path = q >= 0 ? target[..q] : target;
                var query = q >= 0 ? ParseQuery(target[(q + 1)..]) : new Dictionary<string, string>();

                switch (path)
                {
                    case "/":
                    case "/index.html":
                        await WriteAsync(stream, 200, "OK", "text/html; charset=utf-8",
                            Encoding.UTF8.GetBytes(PageHtml.Replace("__DEFAULT_MC__", DefaultMc.ToString())), ct);
                        break;

                    case "/api/versions":
                    {
                        var versions = GetVersions()
                            .Select(v => new { id = v.Id, name = v.Name })
                            .ToArray();
                        await WriteAsync(stream, 200, "OK", "application/json; charset=utf-8",
                            JsonSerializer.SerializeToUtf8Bytes(versions), ct);
                        break;
                    }

                    case "/api/tile":
                    {
                        var seed = SeedMapRenderer.ParseSeed(Get(query, "seed", "0"));
                        var mc = GetInt(query, "mc", DefaultMc);
                        var dim = GetInt(query, "dim", 0);
                        var bpp = SeedMapRenderer.ClampScale(GetInt(query, "bpp", 4));
                        var cx = GetInt(query, "cx", 0);
                        var cz = GetInt(query, "cz", 0);
                        var w = GetInt(query, "w", 640);
                        var h = GetInt(query, "h", 360);

                        await _renderGate.WaitAsync(ct);
                        byte[] png;
                        try
                        {
                            (png, _, _) = SeedMapRenderer.Render(seed, mc, dim, bpp, cx, cz, w, h);
                        }
                        catch (Exception ex)
                        {
                            _log?.Invoke($"seedmap tile failed: {ex}");
                            throw;
                        }
                        finally
                        {
                            _renderGate.Release();
                        }
                        await WriteAsync(stream, 200, "OK", "image/png", png, ct);
                        break;
                    }

                    case "/api/spawn":
                    {
                        var seed = SeedMapRenderer.ParseSeed(Get(query, "seed", "0"));
                        var mc = GetInt(query, "mc", DefaultMc);
                        var rc = SeedMapNative.Spawn(mc, seed, out var sx, out var sz);
                        var json = rc == 0
                            ? JsonSerializer.SerializeToUtf8Bytes(new { ok = true, x = sx, z = sz })
                            : "{\"ok\":false}"u8.ToArray();
                        await WriteAsync(stream, 200, "OK", "application/json; charset=utf-8", json, ct);
                        break;
                    }

                    case "/api/biome":
                    {
                        var seed = SeedMapRenderer.ParseSeed(Get(query, "seed", "0"));
                        var mc = GetInt(query, "mc", DefaultMc);
                        var dim = GetInt(query, "dim", 0);
                        var x = GetInt(query, "x", 0);
                        var z = GetInt(query, "z", 0);
                        var biome = SeedMapNative.BiomeAt(mc, seed, dim, x, z);
                        var json = JsonSerializer.SerializeToUtf8Bytes(new { biome });
                        await WriteAsync(stream, 200, "OK", "application/json; charset=utf-8", json, ct);
                        break;
                    }

                    case "/api/structures":
                    {
                        var seed = SeedMapRenderer.ParseSeed(Get(query, "seed", "0"));
                        var mc = GetInt(query, "mc", DefaultMc);
                        var dim = GetInt(query, "dim", 0);
                        var x0 = GetInt(query, "x0", -1024);
                        var z0 = GetInt(query, "z0", -1024);
                        var x1 = GetInt(query, "x1", 1024);
                        var z1 = GetInt(query, "z1", 1024);
                        // 视口过大时不做全量结构扫描，前端会提示放大。
                        var area = Math.Abs((long)(x1 - x0) * (z1 - z0));
                        if (area > 64_000_000)
                        {
                            await WriteAsync(stream, 200, "OK", "application/json; charset=utf-8",
                                "[]"u8.ToArray(), ct);
                            break;
                        }
                        var markers = SeedMapRenderer.QueryStructures(seed, mc, dim, x0, z0, x1, z1);
                        var payload = markers.Select(m => new
                        {
                            kind = m.Kind,
                            name = m.Name,
                            x = m.X,
                            z = m.Z,
                        });
                        await WriteAsync(stream, 200, "OK", "application/json; charset=utf-8",
                            JsonSerializer.SerializeToUtf8Bytes(payload), ct);
                        break;
                    }

                    default:
                        await WriteAsync(stream, 404, "Not Found", "text/plain; charset=utf-8",
                            "not found"u8.ToArray(), ct);
                        break;
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
            catch (Exception ex)
            {
                _log?.Invoke("seedmap server: " + ex);
                try
                {
                    await using var stream = client.GetStream();
                    await WriteAsync(stream, 500, "Internal Server Error", "text/plain; charset=utf-8",
                        Encoding.UTF8.GetBytes(ex.Message), CancellationToken.None);
                }
                catch
                {
                    // 连接已断，忽略。
                }
            }
        }
    }

    private static async Task WriteAsync(NetworkStream stream, int status, string reason,
        string contentType, byte[] body, CancellationToken ct)
    {
        var header = $"HTTP/1.1 {status} {reason}\r\n" +
                     $"Content-Type: {contentType}\r\n" +
                     $"Content-Length: {body.Length}\r\n" +
                     "Cache-Control: no-store\r\n" +
                     "Access-Control-Allow-Origin: *\r\n" +
                     "Connection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header), ct);
        await stream.WriteAsync(body, ct);
        await stream.FlushAsync(ct);
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq < 0) result[Uri.UnescapeDataString(pair)] = "";
            else result[Uri.UnescapeDataString(pair[..eq])] = Uri.UnescapeDataString(pair[(eq + 1)..]);
        }
        return result;
    }

    private static string Get(Dictionary<string, string> query, string key, string fallback) =>
        query.TryGetValue(key, out var value) && value.Length > 0 ? value : fallback;

    private static int GetInt(Dictionary<string, string> query, string key, int fallback) =>
        int.TryParse(Get(query, key, ""), out var value) ? value : fallback;

    private static (int Id, string Name)[]? _versions;

    internal static (int Id, string Name)[] GetVersions()
    {
        if (_versions is not null) return _versions;
        var list = new List<(int, string)>();
        var count = SeedMapNative.VersionCount();
        for (var i = 0; i < count; i++)
        {
            var ptr = SeedMapNative.VersionName(i);
            if (ptr == IntPtr.Zero) continue;
            var name = Marshal.PtrToStringUTF8(ptr);
            if (string.IsNullOrWhiteSpace(name) || name == "?") continue;
            if (!name.StartsWith("1.18") && !name.StartsWith("1.19") &&
                !name.StartsWith("1.20") && !name.StartsWith("1.21")) continue;
            list.Add((i, name));
        }
        _versions = list.ToArray();
        return _versions;
    }

    private const string PageHtml = """
        <!doctype html>
        <html lang="zh-CN">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width,initial-scale=1,maximum-scale=1">
        <title>Starcloud 种子地图</title>
        <style>
          :root{color-scheme:dark}
          *{box-sizing:border-box}
          html,body{margin:0;height:100%;overflow:hidden;background:#0b1220;color:#e8eefc;
            font-family:system-ui,-apple-system,"Segoe UI",sans-serif}
          #bar{height:88px;display:flex;flex-direction:column;justify-content:center;gap:6px;
            padding:6px 10px;background:#111a2e;border-bottom:1px solid #26314d}
          .row{display:flex;align-items:center;gap:8px;min-width:0}
          #bar label{font-size:11px;color:#93a3c4;white-space:nowrap}
          input,select,button{font:inherit;font-size:12px;border-radius:8px;
            border:1px solid #33405f;background:#0b1220;color:#e8eefc;padding:5px 7px}
          input{width:110px}
          #keypad{position:fixed;inset:0;background:#000a;display:flex;align-items:center;
            justify-content:center;z-index:20}
          #keypad.hidden{display:none}
          .pad{background:#111a2e;border:1px solid #33405f;border-radius:14px;
            padding:14px;width:300px;max-width:calc(100% - 30px)}
          #padValue{font-size:22px;text-align:center;padding:8px;background:#0b1220;
            border-radius:8px;margin-bottom:10px;word-break:break-all}
          .keys{display:grid;grid-template-columns:repeat(3,1fr);gap:8px}
          .keys button{height:40px;font-size:15px}
          select{max-width:130px}
          button{cursor:pointer;background:#1a2540}
          button:hover{background:#243254}
          button.accent{background:#FFB900;border-color:#FFB900;color:#201700;font-weight:700}
          #mapWrap{position:relative;height:calc(100% - 88px);overflow:hidden;
            background:#0b1220;cursor:grab;touch-action:none}
          #mapWrap.dragging{cursor:grabbing}
          #map{position:absolute;left:0;top:0;width:100%;height:100%;
            image-rendering:pixelated;user-select:none;-webkit-user-drag:none}
          #markers{position:absolute;inset:0;pointer-events:none}
          #slimeLayer{position:absolute;inset:0;width:100%;height:100%;pointer-events:none}
          .spawn{position:absolute;width:12px;height:12px;margin:-6px 0 0 -6px;
            border-radius:50%;background:#fff;border:2px solid #111;
            pointer-events:auto;cursor:pointer;box-shadow:0 0 0 2px #fff6}
          .marker{position:absolute;width:9px;height:9px;margin:-5px 0 0 -5px;
            border-radius:2px;transform:rotate(45deg);border:1px solid #0009;
            pointer-events:auto;cursor:pointer;box-shadow:0 0 0 1px #0006}
          .marker:hover{outline:2px solid #fff8}
          #hud{position:absolute;left:10px;bottom:10px;padding:6px 9px;border-radius:8px;
            background:#000a;font-size:11px;color:#c8d4ee;pointer-events:none;line-height:1.5}
          #status{font-size:11px;color:#FFC63A;min-width:90px;text-align:right}
          .spacer{flex:1}
        </style>
        </head>
        <body>
          <div id="bar">
            <div class="row">
              <button id="seedBtn">种子 0</button>
              <label>版本</label><button id="version">1.21 WD</button>
              <label>维度</label><button id="dim">主世界</button>
              <button class="accent" id="go">加载地图</button>
            </div>
            <div class="row">
              <button id="zoomIn">＋</button>
              <button id="zoomOut">－</button>
              <label style="display:flex;align-items:center;gap:4px">
                <input type="checkbox" id="structs" checked style="width:auto"> 结构
              </label>
              <label style="display:flex;align-items:center;gap:4px">
                <input type="checkbox" id="slime" style="width:auto"> 史莱姆
              </label>
              <span class="spacer"></span>
              <span id="status">就绪</span>
            </div>
          </div>
          <div id="mapWrap">
            <img id="map" alt="种子地图">
            <canvas id="slimeLayer"></canvas>
            <div id="markers"></div>
            <div id="hud">拖拽平移 · 松手重绘</div>
          </div>
          <div id="keypad" class="hidden">
          <div class="pad">
          <div id="padValue">0</div>
          <div class="keys">
          <button data-k="1">1</button><button data-k="2">2</button><button data-k="3">3</button>
          <button data-k="4">4</button><button data-k="5">5</button><button data-k="6">6</button>
          <button data-k="7">7</button><button data-k="8">8</button><button data-k="9">9</button>
          <button data-k="-">-</button><button data-k="0">0</button><button data-k="C">C</button>
          <button id="padText">文本</button><button id="padCancel">取消</button>
          <button id="padOk" class="accent">确定</button>
          </div>
          </div>
          </div>
          <script>
          (() => {
            const $ = id => document.getElementById(id);
            const state = { seed: '0', mc: __DEFAULT_MC__, dim: 0, bpp: 4, cx: 0, cz: 0, w: 640, h: 360, req: 0 };
            let drag = null;
            let versions = [];
            let versionIndex = 0;
            const dims = [[0, '主世界'], [-1, '下界'], [1, '末地']];
            let dimIndex = 0;

            async function loadVersions() {
              try {
                const list = await (await fetch('/api/versions')).json();
                versions = list;
                versionIndex = Math.max(0, list.length - 1);
                if (list.length) {
                  state.mc = list[versionIndex].id;
                  $('version').textContent = list[versionIndex].name;
                }
              } catch (e) { $('status').textContent = '版本列表失败'; }
            }

            $('version').onclick = () => {
              if (!versions.length) return;
              versionIndex = (versionIndex + 1) % versions.length;
              state.mc = versions[versionIndex].id;
              $('version').textContent = versions[versionIndex].name;
            };
            $('dim').onclick = () => {
              dimIndex = (dimIndex + 1) % dims.length;
              state.dim = dims[dimIndex][0];
              $('dim').textContent = dims[dimIndex][1];
            };

            function resize() {
              const r = $('mapWrap').getBoundingClientRect();
              state.w = Math.max(160, Math.min(1024, Math.floor(r.width)));
              state.h = Math.max(120, Math.min(768, Math.floor(r.height)));
            }

            function load() {
              resize();
              const req = ++state.req;
              clearMarkers();
              markers.style.opacity = '';
              slimeCanvas.style.opacity = '';
              $('status').textContent = '加载中…';
              const img = $('map');
              img.onload = () => {
                if (req !== state.req) return;
                $('status').textContent = '已加载';
                updateHud();
                loadStructures(req);
                loadSpawn(req);
                drawSlime();
              };
              img.onerror = () => {
                if (req !== state.req) return;
                $('status').textContent = '加载失败';
                fetch(img.src).then(r => r.text()).then(t => {
                  if (req === state.req) $('status').textContent = '失败：' + t.slice(0, 160);
                }).catch(() => {});
              };
              img.src = '/api/tile?seed=' + encodeURIComponent(state.seed) +
                '&mc=' + state.mc + '&dim=' + state.dim + '&bpp=' + state.bpp +
                '&cx=' + Math.round(state.cx) + '&cz=' + Math.round(state.cz) +
                '&w=' + state.w + '&h=' + state.h + '&t=' + Date.now();
            }

            function updateHud() {
              const x0 = Math.round(state.cx - state.w / 2 * state.bpp);
              const z0 = Math.round(state.cz - state.h / 2 * state.bpp);
              $('hud').textContent =
                `中心 ${Math.round(state.cx)}, ${Math.round(state.cz)} · 左上 ${x0}, ${z0} · ` +
                `${state.bpp} 方块/像素 · ${state.w}×${state.h}`;
            }

            const markers = $('markers');
            const slimeCanvas = $('slimeLayer');
            const markerColors = {
              1:'#E6A700', 2:'#2E8B57', 3:'#6B8E23', 4:'#8FB3D9', 5:'#7CB342',
              8:'#1E88E5', 9:'#8E24AA', 10:'#D81B60', 11:'#8D6E63',
              13:'#00897B', 18:'#B71C1C', 19:'#5E35B1', 20:'#FDD835',
              23:'#6D4C41', 24:'#00ACC1',
            };

            function clearMarkers() { markers.innerHTML = ''; }

            function seed32(text) {
              text = String(text).trim();
              if (/^-?\d+$/.test(text)) return parseInt(text, 10) | 0;
              let h = 0;
              for (const ch of text) h = (Math.imul(31, h) + ch.charCodeAt(0)) | 0;
              return h;
            }

            function isSlime(cx, cz, seed) {
              const x = cx | 0, z = cz | 0;
              let v = (Math.imul(Math.imul(x, x), 0x4c1906)
                + Math.imul(x, 0x5ac0db)
                + Math.imul(Math.imul(z, z), 0x4307a7)
                + Math.imul(z, 0x5f24f)
                + 0x3ad8025f) | 0;
              return (((v ^ seed) | 0) % 10) === 0;
            }

            function drawSlime() {
              const wpx = wrap.clientWidth, hpx = wrap.clientHeight;
              if (slimeCanvas.width !== wpx) slimeCanvas.width = wpx;
              if (slimeCanvas.height !== hpx) slimeCanvas.height = hpx;
              const ctx = slimeCanvas.getContext('2d');
              ctx.clearRect(0, 0, wpx, hpx);
              if (!$('slime').checked || state.dim !== 0 || state.bpp > 4) return;

              const x0 = Math.round(state.cx - state.w / 2 * state.bpp);
              const z0 = Math.round(state.cz - state.h / 2 * state.bpp);
              const x1 = x0 + state.w * state.bpp;
              const z1 = z0 + state.h * state.bpp;
              const seed = seed32(state.seed);
              const sx = wpx / (x1 - x0), sy = hpx / (z1 - z0);
              const c0x = Math.floor(x0 / 16), c1x = Math.floor(x1 / 16);
              const c0z = Math.floor(z0 / 16), c1z = Math.floor(z1 / 16);
              ctx.fillStyle = 'rgba(74,222,128,0.30)';
              for (let cx = c0x; cx <= c1x; cx++) {
                for (let cz = c0z; cz <= c1z; cz++) {
                  if (!isSlime(cx, cz, seed)) continue;
                  ctx.fillRect((cx * 16 - x0) * sx, (cz * 16 - z0) * sy,
                    16 * sx, 16 * sy);
                }
              }
            }

            async function loadSpawn(req) {
              document.querySelectorAll('.spawn').forEach(el => el.remove());
              if (state.dim !== 0) return;
              try {
                const r = await (await fetch('/api/spawn?seed=' +
                  encodeURIComponent(state.seed) + '&mc=' + state.mc)).json();
                if (!r.ok || req !== state.req) return;
                const x0 = Math.round(state.cx - state.w / 2 * state.bpp);
                const z0 = Math.round(state.cz - state.h / 2 * state.bpp);
                const x1 = x0 + state.w * state.bpp;
                const z1 = z0 + state.h * state.bpp;
                const left = (r.x - x0) / (x1 - x0) * wrap.clientWidth;
                const top = (r.z - z0) / (z1 - z0) * wrap.clientHeight;
                if (left < -12 || left > wrap.clientWidth + 12 ||
                    top < -12 || top > wrap.clientHeight + 12) return;
                const el = document.createElement('span');
                el.className = 'spawn';
                el.style.left = left + 'px';
                el.style.top = top + 'px';
                el.title = `出生点 (${r.x}, ${r.z})`;
                el.onpointerdown = e => e.stopPropagation();
                el.onpointerup = e => e.stopPropagation();
                el.onclick = e => {
                  e.stopPropagation();
                  $('status').textContent = `出生点 · ${r.x}, ${r.z}`;
                };
                markers.appendChild(el);
              } catch (e) {
                // 出生点估算失败不影响地图。
              }
            }

            async function loadStructures(req) {
              if (req !== state.req || !$('structs').checked) return;
              if (state.bpp > 16) {
                $('status').textContent = '已加载（放大到 16 格/像素以下看结构）';
                return;
              }
              const x0 = Math.round(state.cx - state.w / 2 * state.bpp);
              const z0 = Math.round(state.cz - state.h / 2 * state.bpp);
              const x1 = x0 + state.w * state.bpp;
              const z1 = z0 + state.h * state.bpp;
              try {
                const url = '/api/structures?seed=' + encodeURIComponent(state.seed) +
                  '&mc=' + state.mc + '&dim=' + state.dim +
                  '&x0=' + x0 + '&z0=' + z0 + '&x1=' + x1 + '&z1=' + z1;
                const list = await (await fetch(url)).json();
                if (req !== state.req) return;
                clearMarkers();
                const wpx = wrap.clientWidth, hpx = wrap.clientHeight;
                for (const m of list) {
                  const left = (m.x - x0) / (x1 - x0) * wpx;
                  const top = (m.z - z0) / (z1 - z0) * hpx;
                  if (left < -8 || left > wpx + 8 || top < -8 || top > hpx + 8) continue;
                  const el = document.createElement('span');
                  el.className = 'marker';
                  el.style.left = left + 'px';
                  el.style.top = top + 'px';
                  el.style.background = markerColors[m.kind] || '#FFB900';
                  el.title = m.name + ' (' + m.x + ', ' + m.z + ')';
                  el.onpointerdown = e => e.stopPropagation();
                  el.onpointerup = e => e.stopPropagation();
                  el.onclick = e => {
                    e.stopPropagation();
                    $('status').textContent = m.name + ' · ' + m.x + ', ' + m.z;
                  };
                  markers.appendChild(el);
                }
              } catch (e) {
                // 结构查询失败不影响群系地图。
              }
            }

            const wrap = $('mapWrap');
            wrap.addEventListener('pointerdown', e => {
              drag = { x: e.clientX, y: e.clientY, cx: state.cx, cz: state.cz };
              wrap.classList.add('dragging');
              markers.style.opacity = '0';
              slimeCanvas.style.opacity = '0';
              wrap.setPointerCapture(e.pointerId);
              $('map').style.transition = 'none';
            });
            wrap.addEventListener('pointermove', e => {
              if (!drag) return;
              const dx = e.clientX - drag.x;
              const dy = e.clientY - drag.y;
              $('map').style.transform = `translate(${dx}px,${dy}px)`;
            });
            wrap.addEventListener('pointerup', e => {
              if (!drag) return;
              const dx = e.clientX - drag.x;
              const dy = e.clientY - drag.y;
              state.cx = drag.cx - dx * state.bpp;
              state.cz = drag.cz - dy * state.bpp;
              drag = null;
              wrap.classList.remove('dragging');
              $('map').style.transform = '';
              load();
            });
            wrap.addEventListener('pointercancel', () => {
              drag = null; wrap.classList.remove('dragging'); $('map').style.transform = '';
              markers.style.opacity = '';
              slimeCanvas.style.opacity = '';
            });
            $('go').onclick = load;
            $('structs').onchange = () => loadStructures(state.req);
            $('slime').onchange = drawSlime;
            $('zoomIn').onclick = () => {
              state.bpp = state.bpp <= 4 ? 4 : state.bpp <= 16 ? 4 : 16;
              load();
            };
            $('zoomOut').onclick = () => {
              state.bpp = state.bpp >= 64 ? 64 : state.bpp >= 16 ? 64 : 16;
              load();
            };
            window.addEventListener('resize', () => { resize(); load(); });
            let padValue = '0';
            $('seedBtn').onclick = () => {
              padValue = state.seed || '0';
              $('padValue').textContent = padValue;
              $('keypad').classList.remove('hidden');
            };
            document.querySelectorAll('[data-k]').forEach(btn => {
              btn.onclick = () => {
                const k = btn.getAttribute('data-k');
                if (k === 'C') padValue = '0';
                else if (k === '-') padValue = padValue.startsWith('-') ? padValue.slice(1) : '-' + padValue;
                else padValue = (padValue === '0' ? k : padValue + k).slice(0, 20);
                $('padValue').textContent = padValue;
              };
            });
            $('padCancel').onclick = () => $('keypad').classList.add('hidden');
            $('padOk').onclick = () => {
              state.seed = padValue || '0';
              $('seedBtn').textContent = '种子 ' + state.seed;
              $('keypad').classList.add('hidden');
              load();
            };
            $('padText').onclick = () => {
              const v = prompt('输入种子（数字或文本）', state.seed);
              if (v !== null && v.trim() !== '') {
                padValue = v.trim();
                $('padValue').textContent = padValue;
              }
            };

            loadVersions().then(() => {
              load();
            });
          })();
          </script>
        </body>
        </html>
        """;

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        try { await _acceptLoop; } catch { }
        _cts.Dispose();
        _renderGate.Dispose();
    }
}
