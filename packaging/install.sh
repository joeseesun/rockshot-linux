#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
ARCH="$(uname -m)"
RID="linux-x64"
[[ "$ARCH" == "aarch64" || "$ARCH" == "arm64" ]] && RID="linux-arm64"

PREFIX="${HOME}/.local"
INSTALL_DIR="${PREFIX}/share/rockshot-app"
BIN_DIR="${PREFIX}/bin"

dotnet publish "$ROOT/src/Rockshot.App/Rockshot.App.csproj" \
  -c Release -r "$RID" --self-contained true -o "$INSTALL_DIR"

mkdir -p "$BIN_DIR" "${PREFIX}/share/applications" "${PREFIX}/share/icons/hicolor/512x512/apps"
ln -sf "${INSTALL_DIR}/rockshot" "${BIN_DIR}/rockshot"
cp "$ROOT/assets/brand/rockshot-icon-1024.png" "${PREFIX}/share/icons/hicolor/512x512/apps/ai.qiaomu.rockshot.png"

sed "s|/usr/bin/rockshot|${BIN_DIR}/rockshot|g" "$ROOT/packaging/ai.qiaomu.rockshot.desktop" \
  > "${PREFIX}/share/applications/ai.qiaomu.rockshot.desktop"

if command -v xdg-mime >/dev/null 2>&1; then
  xdg-mime default ai.qiaomu.rockshot.desktop x-scheme-handler/rockshot || true
fi

echo "Installed Rockshot to ${BIN_DIR}/rockshot"
