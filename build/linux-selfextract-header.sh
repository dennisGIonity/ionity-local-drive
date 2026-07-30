#!/usr/bin/env bash
# Ionity Local Drive — self-extracting portable app for Linux x64.
#   Run it:            ./ionity-local-drive-linux-x64.sh
#   Extract only:      ./ionity-local-drive-linux-x64.sh --extract [dir]
#   Install (user):    ./ionity-local-drive-linux-x64.sh --install
set -euo pipefail

APP_DIR="${IONITY_HOME:-$HOME/.local/share/ionity-local-drive}"
MODE="run"
[ "${1:-}" = "--extract" ] && { MODE="extract"; APP_DIR="${2:-./ionity-local-drive}"; }
[ "${1:-}" = "--install" ] && MODE="install"

ARCHIVE_LINE=$(awk '/^__IONITY_ARCHIVE__$/ {print NR + 1; exit 0}' "$0")

echo "Ionity Local Drive — extracting to $APP_DIR"
mkdir -p "$APP_DIR"
tail -n +"$ARCHIVE_LINE" "$0" | tar -xzf - -C "$APP_DIR"
chmod +x "$APP_DIR/IonityLocalDrive"

if [ "$MODE" = "install" ]; then
  mkdir -p "$HOME/.local/bin" "$HOME/.local/share/applications"
  ln -sf "$APP_DIR/IonityLocalDrive" "$HOME/.local/bin/ionity-drive"
  cat > "$HOME/.local/share/applications/ionity-local-drive.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=Ionity Local Drive
Comment=Wi-Fi share drive, PasteZone and AI file hub
Exec=$APP_DIR/IonityLocalDrive
Terminal=true
Categories=Network;FileTransfer;
EOF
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
