#!/usr/bin/env bash
# 在 Windows 上先 dotnet publish -r win-x64，再用 Inno Setup 6 编译 installer.iss。
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
DOTNET="${DOTNET:-dotnet}"

"$DOTNET" publish "$ROOT/src/HJ212.Bootstrapper/HJ212.Bootstrapper.csproj" \
  -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -o "$ROOT/publish/win-x64"

ISCC="${ISCC:-C:/Program Files (x86)/Inno Setup 6/ISCC.exe}"
if [ -f "$ISCC" ]; then
  "$ISCC" "$ROOT/build/windows/installer.iss"
  echo "安装包：$ROOT/publish/installer/HJ212Simulator-setup-1.0.0.exe"
else
  echo "未找到 Inno Setup。已生成独立 exe：$ROOT/publish/win-x64/HJ212Simulator.exe"
fi
