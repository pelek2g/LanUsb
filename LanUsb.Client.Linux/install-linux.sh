#!/usr/bin/env bash
set -euo pipefail

echo "=== LanUsb Client - Konfiguracja Linux USB/IP ==="

if [ "$EUID" -ne 0 ]; then
  echo "Uruchom ten skrypt z sudo: sudo ./install-linux.sh"
  exit 1
fi

if ! command -v usbip >/dev/null 2>&1; then
  echo "[1/3] Instalowanie pakietu usbip..."
  if command -v apt-get >/dev/null 2>&1; then
    apt-get update
    apt-get install -y usbip || apt-get install -y "linux-tools-$(uname -r)" linux-tools-generic || true
  elif command -v dnf >/dev/null 2>&1; then
    dnf install -y usbip || dnf install -y usbip-utils
  elif command -v pacman >/dev/null 2>&1; then
    pacman -Sy --noconfirm usbip
  elif command -v zypper >/dev/null 2>&1; then
    zypper install -y usbip
  else
    echo "Nieznany menedżer pakietów. Zainstaluj ręcznie pakiet 'usbip' lub 'linux-tools'."
    exit 1
  fi
else
  echo "[1/3] Polecenie 'usbip' jest już zainstalowane: $(command -v usbip)"
fi

echo "[2/3] Ładowanie modułu jądra vhci-hcd..."
modprobe vhci-hcd

echo "[3/3] Włączanie automatycznego ładowania vhci-hcd przy starcie systemu..."
mkdir -p /etc/modules-load.d
echo "vhci-hcd" > /etc/modules-load.d/lanusb.conf

if [ -f "./lanusb-client" ]; then
  chmod +x ./lanusb-client
  echo ""
  echo "Gotowe! Możesz teraz uruchomić klienta:"
  echo "  sudo ./lanusb-client"
else
  echo ""
  echo "Gotowe! Środowisko USB/IP jest przygotowane."
fi
