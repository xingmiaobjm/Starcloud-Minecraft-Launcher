#!/usr/bin/env bash
# 在 Linux / WSL 内构建 native/seedmap 为 linux-x64 共享库，并按
# Assets/SeedMap/<rid>/ 约定安装到桌面 App 的资源目录。
#
# 用法（Windows 侧）：
#   wsl -d Ubuntu-24.04 -- bash tools/build-seedmap-linux.sh
#   wsl -d Ubuntu-24.04 -- bash tools/build-seedmap-linux.sh --no-install
#
# 选项：
#   --build-dir DIR   构建目录，默认 <repo>/build/seedmap-linux-x64
#   --no-install      只构建，不复制到 Assets/SeedMap/linux-x64
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
build_dir="$root/build/seedmap-linux-x64"
install=1

while [ $# -gt 0 ]; do
    case "$1" in
        --build-dir)
            build_dir="$2"
            shift 2
            ;;
        --no-install)
            install=0
            shift
            ;;
        -h|--help)
            sed -n '2,14p' "$0"
            exit 0
            ;;
        *)
            echo "unknown argument: $1" >&2
            exit 2
            ;;
    esac
done

generator=()
if command -v ninja >/dev/null 2>&1; then
    generator=(-G Ninja)
fi

cmake -S "$root/native/seedmap" -B "$build_dir" "${generator[@]}" \
    -DCMAKE_BUILD_TYPE=Release
cmake --build "$build_dir"

so="$build_dir/libseedmap.so"
[ -f "$so" ] || { echo "missing $so" >&2; exit 1; }

if [ "$install" -eq 1 ]; then
    dest="$root/src/Starcloud.App/Assets/SeedMap/linux-x64"
    mkdir -p "$dest"
    cp "$so" "$dest/libseedmap.so"
    so="$dest/libseedmap.so"
fi

echo "artifact: $so"
sha256sum "$so"
