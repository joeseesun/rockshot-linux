#!/usr/bin/env bash
set -euo pipefail

ARCH="${1:-amd64}"
RID="linux-x64"
[[ "$ARCH" == "arm64" ]] && RID="linux-arm64"

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
VERSION="$(grep -oE '<Version>[^<]+' "$ROOT/Directory.Build.props" | sed 's/<Version>//')"
PUBLISH_DIR="$ROOT/publish/$RID"
STAGE="$ROOT/publish/deb-$ARCH"

echo "Publishing Rockshot $VERSION ($RID)..."
dotnet publish "$ROOT/src/Rockshot.App/Rockshot.App.csproj" \
  -c Release -r "$RID" --self-contained true \
  -p:PublishSingleFile=false \
  -o "$PUBLISH_DIR"

rm -rf "$STAGE"
mkdir -p "$STAGE/DEBIAN" \
         "$STAGE/opt/rockshot" \
         "$STAGE/usr/bin" \
         "$STAGE/usr/share/applications" \
         "$STAGE/usr/share/icons/hicolor/512x512/apps"

cp -a "$PUBLISH_DIR/." "$STAGE/opt/rockshot/"
ln -sf /opt/rockshot/rockshot "$STAGE/usr/bin/rockshot"
cp "$ROOT/packaging/ai.qiaomu.rockshot.desktop" "$STAGE/usr/share/applications/"
cp "$ROOT/assets/brand/rockshot-icon-1024.png" "$STAGE/usr/share/icons/hicolor/512x512/apps/ai.qiaomu.rockshot.png"

cat > "$STAGE/DEBIAN/control" <<EOF
Package: rockshot
Version: $VERSION
Section: utils
Priority: optional
Architecture: $ARCH
Maintainer: Joe <joe@qiaomu.ai>
Depends: libx11-6, libfontconfig1, libice6, libsm6
Recommends: xclip | wl-clipboard, grim | scrot, tesseract-ocr, tesseract-ocr-chi-sim, ffmpeg, xdotool, libnotify-bin
Description: Unified screenshot, annotation, OCR, translation, and clipboard manager
 Rockshot for Linux brings screenshot capture, SkiaSharp annotation,
 Bob-style screenshot translation, composer studio, and clipboard library
 to X11 and Wayland desktops.
EOF

OUT="$ROOT/publish/rockshot_${VERSION}_${ARCH}.deb"
dpkg-deb --build --root-owner-group "$STAGE" "$OUT"
echo "Built $OUT"
