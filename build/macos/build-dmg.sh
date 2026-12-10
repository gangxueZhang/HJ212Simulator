#!/usr/bin/env bash
# 在 macOS 上生成 macOS 安装包：.app bundle + hdiutil 打包为 .dmg。
set -euo pipefail
# .app bundle 与 hdiutil 依赖 Apple 工具链，必须在 macOS 环境构建。
case "$(uname -s)" in
  Darwin) ;;
  *)
    echo "错误：build-dmg.sh 只能在 macOS 环境运行，不能在其他系统打包 macOS 部署包。" >&2
    exit 1
    ;;
esac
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

# 在 macOS 上组装 .app bundle
"$PYTHON" "$ROOT/build/macos/make-app.py" "$ROOT/publish/$RID" "$APP" "$VERSION"

rm -f "$DMG"
hdiutil create -volname "HJ212 Simulator" -srcfolder "$APP" -ov -format UDZO "$DMG"
echo "应用包：$APP"
echo "压缩包：${APP%.app}.zip"
echo "安装包：$DMG"
