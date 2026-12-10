#!/usr/bin/env bash
# 生成 Debian/Ubuntu .deb。可在 Windows 上安装 dpkg-deb 后运行，也可在 Linux 上原生运行。
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
DOTNET="${DOTNET:-dotnet}"
VERSION="${VERSION:-1.0.0}"
ARCH="${ARCH:-amd64}"
RID="${RID:-linux-x64}"
OUT="$ROOT/publish/$RID"
PKG="$ROOT/publish/hj212simulator_${VERSION}_${ARCH}"

"$DOTNET" publish "$ROOT/src/HJ212.Bootstrapper/HJ212.Bootstrapper.csproj" \
  -c Release -r "$RID" --self-contained true -o "$OUT"

rm -rf "$PKG"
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

dpkg-deb --build "$PKG" "$ROOT/publish/hj212simulator_${VERSION}_${ARCH}.deb"
echo "安装包：$ROOT/publish/hj212simulator_${VERSION}_${ARCH}.deb"
