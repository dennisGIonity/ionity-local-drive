#!/usr/bin/env bash
# Ionity Local Drive — self-extracting portable app for Linux x64.
#   Run it:            ./ionity-local-drive-linux-x64.sh
#   Extract only:      ./ionity-local-drive-linux-x64.sh --extract [dir]
#   Install (user):    ./ionity-local-drive-linux-x64.sh --install
set -euo pipefail

APP_DIR="${IONITY_HOME:-$HOME/.local/share/ionity-local-drive}"
MODE="run"
[ "${1:-}" = "--extract" ] && { MODE="extract"; APP_DIR="${2:-./ionity-local-drive}"; }
[ "${1:-}" = "--install" ] && {
  MODE="install"
  [ "$(id -u)" -eq 0 ] && APP_DIR="/opt/ionity-local-drive"
}

ARCHIVE_LINE=$(awk '/^__IONITY_ARCHIVE__$/ {print NR + 1; exit 0}' "$0")

echo "Ionity Local Drive — extracting to $APP_DIR"
mkdir -p "$APP_DIR"
tail -n +"$ARCHIVE_LINE" "$0" | tar -xzf - -C "$APP_DIR"
chmod +x "$APP_DIR/IonityLocalDrive"

if [ "$MODE" = "install" ]; then
  if [ "$(id -u)" -eq 0 ]; then
    command -v setcap >/dev/null 2>&1 && setcap 'cap_net_bind_service=+ep' "$APP_DIR/IonityLocalDrive" || true
    if command -v ufw >/dev/null 2>&1; then
      for subnet in 10.0.0.0/8 172.16.0.0/12 192.168.0.0/16; do
        ufw allow from "$subnet" to any port 80 proto tcp >/dev/null || true
        ufw allow from "$subnet" to any port 443 proto tcp >/dev/null || true
        ufw allow from "$subnet" to any port 5353 proto udp >/dev/null || true
      done
    elif command -v firewall-cmd >/dev/null 2>&1; then
      firewall-cmd --permanent --add-port=80/tcp >/dev/null || true
      firewall-cmd --permanent --add-port=443/tcp >/dev/null || true
      firewall-cmd --permanent --add-port=5353/udp >/dev/null || true
      firewall-cmd --reload >/dev/null || true
    fi
    cat > /etc/systemd/system/ionity-local-drive.service <<EOF
[Unit]
Description=Ionity Local Drive
After=network-online.target
Wants=network-online.target

[Service]
Type=simple
WorkingDirectory=$APP_DIR
ExecStart=$APP_DIR/IonityLocalDrive
Restart=on-failure
RestartSec=5
NoNewPrivileges=true
PrivateTmp=true
ProtectSystem=strict
ReadWritePaths=$APP_DIR

[Install]
WantedBy=multi-user.target
EOF
    systemctl daemon-reload
    systemctl enable --now ionity-local-drive
    sleep 6
    if [ -f "$APP_DIR/ionity-data/ionity-root-ca.crt" ]; then
      cp "$APP_DIR/ionity-data/ionity-root-ca.crt" /usr/local/share/ca-certificates/ionity-root-ca.crt
      update-ca-certificates >/dev/null 2>&1 || true
    fi
    echo "Installed as system service: systemctl status ionity-local-drive"
    exit 0
  fi
  mkdir -p "$HOME/.local/bin" "$HOME/.local/share/applications"
  ln -sf "$APP_DIR/IonityLocalDrive" "$HOME/.local/bin/ionity-drive"
  cat > "$HOME/.local/share/applications/ionity-local-drive.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=Ionity Local Drive
Comment=Wi-Fi share drive, PasteZone and AI file hub
Exec=$APP_DIR/IonityLocalDrive %u
Terminal=true
Categories=Network;FileTransfer;
MimeType=x-scheme-handler/ionity;x-scheme-handler/web+ionity;
EOF
  command -v update-desktop-database >/dev/null && update-desktop-database "$HOME/.local/share/applications" 2>/dev/null
  command -v xdg-mime >/dev/null && {
    xdg-mime default ionity-local-drive.desktop x-scheme-handler/ionity 2>/dev/null
    xdg-mime default ionity-local-drive.desktop x-scheme-handler/web+ionity 2>/dev/null
  }
  echo "Installed. Launch with: ionity-drive   (make sure ~/.local/bin is on your PATH)"
  exit 0
fi

[ "$MODE" = "extract" ] && { echo "Extracted."; exit 0; }

# Ports below 1024 need privileges; the app falls back to 8443/8080 automatically.
if [ "$(id -u)" -ne 0 ] && command -v setcap >/dev/null 2>&1; then
  setcap 'cap_net_bind_service=+ep' "$APP_DIR/IonityLocalDrive" 2>/dev/null || true
fi

exec "$APP_DIR/IonityLocalDrive"
__IONITY_ARCHIVE__
