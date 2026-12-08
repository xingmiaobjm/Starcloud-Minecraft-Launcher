#!/usr/bin/env python3
"""Generate docs/samples/hello.scplug — the cross-platform plugin fixture."""
import json
import os
import struct
import zlib
import zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, "docs", "samples", "hello.scplug")


def png(width, height, rgba):
    raw = b"".join(b"\x00" + rgba * width for _ in range(height))
    compressed = zlib.compress(raw, 9)

    def chunk(tag, data):
        return (struct.pack(">I", len(data)) + tag + data +
                struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF))

    ihdr = struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0)
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) +
            chunk(b"IDAT", compressed) + chunk(b"IEND", b""))


manifest = {
    "specVersion": 1,
    "apiVersion": 1,
    "id": "com.starcloud.hello",
    "name": "Hello · 跨端样例",
    "version": "1.0.0",
    "author": "Starcloud",
    "description": "一份包在 Windows / HarmonyOS / Android 三端渲染同一面板：文本、按钮、链接、开关。",
    "homepage": "https://example.com",
    "license": "MIT",
    "icon": "assets/icon.png",
    "minLauncherVersion": "0.1.0",
    "platforms": ["windows", "harmonyos", "android"],
    "permissions": ["ui.panel", "ui.toast", "link.open", "state.write", "clipboard.write"],
    "entries": [
        {
            "id": "main",
            "type": "panel",
            "title": "跨端样例",
            "widgets": [
                {"id": "intro", "type": "text",
                 "text": "同一个 .scplug 包，三端渲染同一份声明式面板（无动态代码）。"},
                {"id": "notify", "type": "button", "text": "打个招呼",
                 "action": {"type": "toast", "message": "你好，来自跨端插件！"}},
                {"id": "copy", "type": "button", "text": "复制邀请语",
                 "action": {"type": "copy", "message": "Starcloud 跨端插件 OK"}},
                {"id": "site", "type": "link", "text": "打开示例主页", "url": "https://example.com"},
                {"id": "enable", "type": "switch", "text": "启用样例开关", "key": "enabled", "default": False}
            ]
        }
    ]
}

os.makedirs(os.path.dirname(OUT), exist_ok=True)
with zipfile.ZipFile(OUT, "w", zipfile.ZIP_DEFLATED) as z:
    z.writestr("manifest.json", json.dumps(manifest, ensure_ascii=False, indent=2))
    z.writestr("assets/icon.png", png(64, 64, bytes((0xF0, 0xC6, 0x4F, 0xFF))))
    z.writestr("README.md", "# Hello\n\n一份跨端声明式插件样例。\n")
print("wrote", OUT, os.path.getsize(OUT), "bytes")
