#!/usr/bin/env bash
# 在 Windows 上先 dotnet publish -r win-x64，再用 Inno Setup 6 编译 installer.iss。
#
# ISCC 可用环境变量指定编译器路径；未指定时按常见安装位置依次探测：
#   1) ISCC 环境变量
#   2) Program Files (x86) / Program Files 下的 Inno Setup 6
#   3) PATH 中的 ISCC
#   4) 工作区内的便携版 .workbuddy/tools/inno-setup-*/
set -euo pipefail
# 只能在 Windows 环境（Git Bash / MSYS2 / Cygwin）构建 Windows 包。
case "$(uname -s)" in
  MINGW*|MSYS*|CYGWIN*) ;;
  *)
    echo "错误：build-exe.sh 只能在 Windows 环境运行，不能在其他系统打包 Windows 部署包。" >&2
    exit 1
    ;;
esac
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
DOTNET="${DOTNET:-dotnet}"

"$DOTNET" publish "$ROOT/src/HJ212.Bootstrapper/HJ212.Bootstrapper.csproj" \
  -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -o "$ROOT/publish/win-x64"

find_iscc() {
  if [ -n "${ISCC:-}" ] && [ -f "$ISCC" ]; then
    echo "$ISCC"; return 0
  fi
  for candidate in \
    "C:/Program Files (x86)/Inno Setup 6/ISCC.exe" \
    "C:/Program Files/Inno Setup 6/ISCC.exe" \
    "$LOCALAPPDATA/Programs/Inno Setup 6/ISCC.exe"
  do
    if [ -f "$candidate" ]; then echo "$candidate"; return 0; fi
  done
  # 工作区内的便携版
  for candidate in "$ROOT"/.workbuddy/tools/inno-setup-*/ISCC.exe; do
    if [ -f "$candidate" ]; then echo "$candidate"; return 0; fi
  done
  if command -v ISCC >/dev/null 2>&1; then
    command -v ISCC; return 0
  fi
  return 1
}

if ISCC_BIN="$(find_iscc)"; then
  "$ISCC_BIN" "$ROOT/build/windows/installer.iss"
  echo "安装包：$ROOT/publish/installer/HJ212Simulator-setup-1.0.0.exe"
else
  echo "未找到 Inno Setup。已生成独立 exe：$ROOT/publish/win-x64/HJ212Simulator.exe"
  echo "提示：安装 Inno Setup 6 后重跑本脚本即可生成 setup 安装包；"
  echo "      也可用 ISCC 环境变量指定编译器路径。"
fi
