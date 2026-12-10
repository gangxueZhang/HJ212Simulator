#!/usr/bin/env bash
# 生成 macOS 安装包。
#   macOS 上：生成 .app bundle 并用 hdiutil 打包为 .dmg
#   其他系统：生成 .app bundle 与 .zip（hdiutil 仅 macOS 可用）
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
DOTNET="${DOTNET:-dotnet}"
VERSION="${VERSION:-1.0.0}"
RID="${RID:-osx-arm64}"
APP="$ROOT/publish/HJ212Simulator.app"
DMG="$ROOT/publish/HJ212Simulator-${RID}-${VERSION}.dmg"
PYTHON="${PYTHON:-python3}"
command -v "$PYTHON" >/dev/null 2>&1 || PYTHON=python

"$DOTNET" publish "$ROOT/src/HJ212.Bootstrapper/HJ212.Bootstrapper.csproj" \
  -c Release -r "$RID" --self-contained true -o "$ROOT/publish/$RID"

# 组装 .app bundle（跨平台可用，不依赖 Apple 工具链）
"$PYTHON" "$ROOT/build/macos/make-app.py" "$ROOT/publish/$RID" "$APP" "$VERSION"

if command -v hdiutil >/dev/null 2>&1; then
  rm -f "$DMG"
  hdiutil create -volname "HJ212 Simulator" -srcfolder "$APP" -ov -format UDZO "$DMG"
  echo "安装包：$DMG"
else
  echo "未找到 hdiutil（非 macOS 环境），已生成 .app bundle 与 .zip。"
  echo "应用包：$APP"
  echo "压缩包：${APP%.app}.zip"
  echo "提示：在 macOS 上可用 hdiutil 追加生成 dmg。"
fi
