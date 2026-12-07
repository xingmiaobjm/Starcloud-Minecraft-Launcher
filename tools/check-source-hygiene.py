#!/usr/bin/env python3
"""源码卫生检查：裸控制字符 / 非法 UTF-8 / 裸 CR / 缺失末尾换行。

编译器和 code review 都发现不了这些字节级问题（源码里塞一个裸 NUL 仍然能编译通过，
但 git 会把该文件当成二进制，行级 diff 与 blame 全部失效）。本脚本按字节逐个校验
tracked 的文本文件，退出码非 0 表示存在需要修的问题。

用法：
    python tools/check-source-hygiene.py            # 检查全部 tracked 文本文件
    python tools/check-source-hygiene.py --staged   # 只检查暂存区改动的文件
"""
from __future__ import annotations

import argparse
import os
import pathlib
import re
import subprocess
import sys

REPO = pathlib.Path(__file__).resolve().parent.parent

# 明确是二进制的扩展名：跳过内容检查，但要求 .gitattributes 显式声明 binary。
BINARY_EXT = {
    ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".ico", ".icns",
    ".dll", ".so", ".dylib", ".nupkg", ".ttf", ".otf", ".woff", ".woff2",
    ".jar", ".zip", ".7z", ".pdf", ".odg", ".exe", ".pdb", ".wasm",
}

# 明确是文本的扩展名：参与全部检查。
TEXT_EXT = {
    ".cs", ".axaml", ".xaml", ".csproj", ".props", ".targets", ".slnx",
    ".json", ".yml", ".yaml", ".md", ".txt", ".ps1", ".py", ".sh", ".bat", ".cmd",
    ".c", ".h", ".cpp", ".hpp", ".js", ".ts", ".html", ".css", ".svg",
    ".editorconfig", ".gitattributes", ".gitignore", ".gitmessage",
}

# 允许的控制字符：制表、换行、回车。
ALLOWED_CTRL = {0x09, 0x0A, 0x0D}
BOM = b"\xef\xbb\xbf"

# third_party 是上游源码，不做强制规范化。
EXEMPT_PREFIXES = ("third_party/", "packages/", "build/", "releases/", "native/")


def git(*args: str) -> bytes:
    return subprocess.run(
        ["git", "-C", str(REPO), *args], check=True, capture_output=True
    ).stdout


def tracked_text_files(staged: bool) -> list[str]:
    if staged:
        out = git("diff", "--cached", "--name-only", "--diff-filter=ACM", "-z")
    else:
        out = git("ls-files", "-z")
    files: list[str] = []
    for raw in out.split(b"\x00"):
        if not raw:
            continue
        rel = raw.decode("utf-8", "surrogateescape")
        ext = pathlib.Path(rel).suffix.lower()
        if ext in BINARY_EXT:
            continue
        if ext not in TEXT_EXT and rel not in (".editorconfig", ".gitattributes", ".gitignore"):
            continue
        if rel.startswith(EXEMPT_PREFIXES):
            continue
        if not (REPO / rel).is_file():
            continue
        files.append(rel)
    return files


def check_file(rel: str) -> list[str]:
    path = REPO / rel
    data = path.read_bytes()
    issues: list[str] = []

    # 1) 裸控制字符（含 NUL）。逐个字节报偏移。
    for offset, byte in enumerate(data):
        if byte < 0x20 and byte not in ALLOWED_CTRL:
            issues.append(f"{rel}:{offset}: 裸控制字符 0x{byte:02X}（应写成转义文本，如 \\x{byte:02X}）")
            break  # 每个文件只报第一处，避免刷屏
        if byte == 0x7F:
            issues.append(f"{rel}:{offset}: DEL 字符 0x7F")
            break

    # 2) 裸 CR：CR 后面不是 LF。git 会因此把文本文件判为二进制。
    match = re.search(rb"\r(?!\n)", data)
    if match:
        issues.append(f"{rel}:{match.start()}: 裸 CR（0x0D 后不跟 LF），git 会把该文件判为二进制")

    # 3) 非法 UTF-8。
    try:
        text = data.decode("utf-8")
    except UnicodeDecodeError as exc:
        issues.append(f"{rel}:{exc.start}: 非法 UTF-8（{exc.reason}）")
        return issues

    # 4) BOM 重复（同一文件里出现多个 BOM）。
    if data.count(BOM) > 1:
        issues.append(f"{rel}:1: 重复的 UTF-8 BOM（{data.count(BOM)} 个），只应保留文件开头一个")

    # 5) UTF-16 伪装成 UTF-8。
    if data[:2] in (b"\xff\xfe", b"\xfe\xff"):
        issues.append(f"{rel}:1: UTF-16 BOM，文本文件被错误编码")

    # 6) 缺失末尾换行。
    if data and not data.endswith(b"\n"):
        issues.append(f"{rel}:{len(data)}: 缺少末尾换行")

    return issues


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--staged", action="store_true", help="只检查暂存区改动的文件")
    args = parser.parse_args()

    files = tracked_text_files(args.staged)
    issues: list[str] = []
    for rel in files:
        issues.extend(check_file(rel))

    for line in issues:
        print(line, file=sys.stderr)
    print(f"检查 {len(files)} 个文本文件，发现 {len(issues)} 个问题", file=sys.stderr)
    return 1 if issues else 0


if __name__ == "__main__":
    sys.exit(main())
