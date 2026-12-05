#!/usr/bin/env bash
set -euo pipefail

# Skrypt budujący paczkę .deb bezpośrednio na systemie Linux (np. Linux Mint / Ubuntu / Debian)
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT_DIR="$(cd "${SCRIPT_DIR}/../../.." && pwd)"
OUT_DEB="${ROOT_DIR}/release_assets/lanusb-client_1.0.2-beta_amd64.deb"

dotnet publish "${ROOT_DIR}/LanUsb.Client.Linux/LanUsb.Client.Linux.csproj" \
  -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true \
  -o "${ROOT_DIR}/publish/Client-Linux"

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

mkdir -p "$WORK/DEBIAN"
mkdir -p "$WORK/usr/bin"
mkdir -p "$WORK/usr/share/applications"
mkdir -p "$WORK/usr/share/icons/hicolor/scalable/apps"

cp "${SCRIPT_DIR}/control" "$WORK/DEBIAN/control"
cp "${SCRIPT_DIR}/postinst" "$WORK/DEBIAN/postinst"
chmod 0755 "$WORK/DEBIAN/postinst"

cp "${ROOT_DIR}/publish/Client-Linux/lanusb-client" "$WORK/usr/bin/lanusb-client"
chmod 0755 "$WORK/usr/bin/lanusb-client"

cp "${SCRIPT_DIR}/lanusb-client.desktop" "$WORK/usr/share/applications/lanusb-client.desktop"
chmod 0644 "$WORK/usr/share/applications/lanusb-client.desktop"

cp "${SCRIPT_DIR}/lanusb.svg" "$WORK/usr/share/icons/hicolor/scalable/apps/lanusb.svg"
chmod 0644 "$WORK/usr/share/icons/hicolor/scalable/apps/lanusb.svg"

mkdir -p "$(dirname "$OUT_DEB")"
dpkg-deb --build --root-owner-group "$WORK" "$OUT_DEB"
echo "Zbudowano paczkę: $OUT_DEB"
