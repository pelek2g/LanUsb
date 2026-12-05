#!/usr/bin/env bash
set -euo pipefail

echo "=== LanUsb Client - Konfiguracja Linux USB/IP (Mint / Ubuntu / Debian / Arch / Fedora) ==="

if [ "$EUID" -ne 0 ]; then
  echo "Uruchom ten skrypt z sudo: sudo ./install-linux.sh"
  exit 1
fi

KVER="$(uname -r)"

install_apt_usbip() {
  apt-get update
  # Linux Mint / Ubuntu używa linux-tools-* oraz hwdata; Debian/LMDE ma pakiet usbip
  apt-get install -y "linux-tools-${KVER}" linux-tools-common linux-tools-generic hwdata 2>/dev/null || \
    apt-get install -y usbip hwdata 2>/dev/null || \
    apt-get install -y linux-tools-generic hwdata
}

if ! command -v usbip >/dev/null 2>&1 || ! usbip version >/dev/null 2>&1; then
  echo "[1/4] Instalowanie narzędzi usbip (kernel: ${KVER})..."
  if command -v apt-get >/dev/null 2>&1; then
    install_apt_usbip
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
  echo "[1/4] Polecenie 'usbip' działa poprawnie: $(command -v usbip)"
fi

echo "[2/4] Ładowanie modułu jądra vhci-hcd..."
if ! modprobe vhci-hcd 2>/dev/null; then
  if command -v apt-get >/dev/null 2>&1; then
    echo "Moduł vhci-hcd wymaga dodatkowych modułów jądra (linux-modules-extra-${KVER}) — instaluję..."
    apt-get install -y "linux-modules-extra-${KVER}" || true
  fi
  modprobe vhci-hcd
fi

echo "[3/4] Włączanie automatycznego ładowania vhci-hcd przy starcie systemu..."
mkdir -p /etc/modules-load.d
echo "vhci-hcd" > /etc/modules-load.d/lanusb.conf

echo "[4/4] Sprawdzanie zapory UFW (Linux Mint / Ubuntu)..."
if command -v ufw >/dev/null 2>&1; then
  if ufw status | grep -q "Status: active"; then
    echo "UFW jest aktywne — dodaję regułę dla UDP 32400 (auto-wykrywanie serwerów LanUsb)..."
    ufw allow 32400/udp >/dev/null || true
  else
    echo "UFW nieaktywne (OK)."
  fi
else
  echo "UFW niezainstalowane (OK)."
fi

if [ -f "./lanusb-client" ]; then
  chmod +x ./lanusb-client
  echo ""
  echo "Gotowe! Możesz teraz uruchomić klienta:"
  echo "  sudo ./lanusb-client"
else
  echo ""
  echo "Gotowe! Środowisko USB/IP jest przygotowane."
fi
