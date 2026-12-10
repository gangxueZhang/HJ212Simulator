#!/usr/bin/env bash
# 在 Debian/Ubuntu 等 Linux 环境生成 .deb 安装包。
set -euo pipefail
# dpkg-deb 与 Unix 权限位依赖 Linux，必须在对应 Linux 环境构建。
case "$(uname -s)" in
  Linux) ;;
  *)
    echo "错误：build-deb.sh 只能在 Linux（Debian/Ubuntu）环境运行，不能在其他系统打包 deb 包。" >&2
    exit 1
    ;;
esac
if ! command -v dpkg-deb >/dev/null 2>&1; then
  echo "错误：缺少 dpkg-deb，请在 Debian/Ubuntu 环境安装后重试。" >&2
  exit 1
fi
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
DOTNET="${DOTNET:-dotnet}"
VERSION="${VERSION:-1.0.0}"
ARCH="${ARCH:-amd64}"
RID="${RID:-linux-x64}"
OUT="$ROOT/publish/$RID"
PKG="$ROOT/publish/hj212simulator_${VERSION}_${ARCH}"

"$DOTNET" publish "$ROOT/src/HJ212.Bootstrapper/HJ212.Bootstrapper.csproj" \
  -c Release -r "$RID" --self-contained true -o "$OUT"

# 清理旧的打包目录。用 Python 的 shutil 以避免 rm -rf 在大目录上的批量删除限制。
PYTHON="${PYTHON:-python3}"
command -v "$PYTHON" >/dev/null 2>&1 || PYTHON=python
"$PYTHON" -c "import shutil,sys; shutil.rmtree(sys.argv[1], ignore_errors=True)" "$PKG"
mkdir -p "$PKG/DEBIAN" "$PKG/usr/share/hj212simulator" "$PKG/usr/bin" "$PKG/usr/share/applications"
cp -a "$OUT/." "$PKG/usr/share/hj212simulator/"

cat > "$PKG/DEBIAN/control" <<EOF
Package: hj212simulator
Version: $VERSION
Section: utils
Priority: optional
Architecture: $ARCH
Depends: libx11-6, libice6, libsm6, libfontconfig1
Maintainer: HJ212 Simulator <hj212@example.com>
Description: HJ 212 field device simulator
 Simulates an HJ 212-2025 field device for testing data collectors.
 Supports TCP client/server, SM4 encryption and fault injection.
EOF

cat > "$PKG/usr/bin/hj212simulator" <<'EOF'
#!/bin/sh
exec /usr/share/hj212simulator/HJ212Simulator "$@"
EOF
chmod +x "$PKG/usr/bin/hj212simulator"

cat > "$PKG/usr/share/applications/hj212simulator.desktop" <<'EOF'
[Desktop Entry]
Type=Application
Name=HJ212 Simulator
Exec=/usr/bin/hj212simulator
Categories=Utility;
EOF

DEB_OUT="$ROOT/publish/hj212simulator_${VERSION}_${ARCH}.deb"
dpkg-deb --build "$PKG" "$DEB_OUT"
echo "安装包：$DEB_OUT"

