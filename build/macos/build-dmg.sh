#!/usr/bin/env bash
# 必须在 macOS 上运行（.app bundle / hdiutil 依赖 Apple 工具链）。
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
DOTNET="${DOTNET:-dotnet}"
VERSION="${VERSION:-1.0.0}"
RID="${RID:-osx-arm64}"
APP="$ROOT/publish/HJ212Simulator.app"
OUT="$ROOT/publish/HJ212Simulator-${RID}-${VERSION}.dmg"

"$DOTNET" publish "$ROOT/src/HJ212.Bootstrapper/HJ212.Bootstrapper.csproj" \
  -c Release -r "$RID" --self-contained true -o "$ROOT/publish/$RID"

if ! command -v dotnet-bundle >/dev/null 2>&1; then
  "$DOTNET" tool install --global Dotnet.Bundle
fi

rm -rf "$APP"
dotnet bundle -p "$ROOT/src/HJ212.Bootstrapper/HJ212.Bootstrapper.csproj" \
  -r "$RID" -c Release -o "$ROOT/publish"

hdiutil create -volname "HJ212 Simulator" -srcfolder "$APP" -ov -format UDZO "$OUT"
echo "安装包：$OUT"
