#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
VERSION="$(grep -oE '<Version>[^<]+' "$ROOT/Directory.Build.props" | sed 's/<Version>//')"
PUBLISH_DIR="$ROOT/publish/linux-x64"
APPDIR="$ROOT/publish/Rockshot.AppDir"

dotnet publish "$ROOT/src/Rockshot.App/Rockshot.App.csproj" \
  -c Release -r linux-x64 --self-contained true -o "$PUBLISH_DIR"

rm -rf "$APPDIR"
mkdir -p "$APPDIR/usr/bin" "$APPDIR/usr/share/applications" "$APPDIR/usr/share/icons/hicolor/512x512/apps"
cp -a "$PUBLISH_DIR/." "$APPDIR/usr/bin/"
cp "$ROOT/packaging/ai.qiaomu.rockshot.desktop" "$APPDIR/ai.qiaomu.rockshot.desktop"
cp "$ROOT/packaging/ai.qiaomu.rockshot.desktop" "$APPDIR/usr/share/applications/"
cp "$ROOT/assets/brand/rockshot-icon-1024.png" "$APPDIR/ai.qiaomu.rockshot.png"
cp "$ROOT/assets/brand/rockshot-icon-1024.png" "$APPDIR/usr/share/icons/hicolor/512x512/apps/ai.qiaomu.rockshot.png"

cat > "$APPDIR/AppRun" <<'EOF'
#!/usr/bin/env bash
HERE="$(dirname "$(readlink -f "$0")")"
exec "$HERE/usr/bin/rockshot" "$@"
EOF
chmod +x "$APPDIR/AppRun"

if command -v appimagetool >/dev/null 2>&1; then
  ARCH=x86_64 appimagetool "$APPDIR" "$ROOT/publish/Rockshot-${VERSION}-x86_64.AppImage"
else
  echo "AppDir staged at $APPDIR (install appimagetool to pack .AppImage)"
fi
