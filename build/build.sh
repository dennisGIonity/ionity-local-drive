#!/usr/bin/env bash
# Ionity Local Drive — build everything (run on Linux/macOS with the .NET 10 SDK).
# Produces the same artifacts as build-all.ps1.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
PROJ="$ROOT/src/IonityLocalDrive/IonityLocalDrive.csproj"
DIST="$ROOT/dist"
mkdir -p "$DIST"

echo "==> Publishing win-x64 (portable exe)"
dotnet publish "$PROJ" -c Release -r win-x64 -o "$DIST/win-x64" \
  -p:PublishSingleFile=true -p:SelfContained=true -p:DebugType=none
cp "$DIST/win-x64/IonityLocalDrive.exe" "$DIST/IonityLocalDrive-win-x64.exe"
cp "$ROOT/build/ionity-host-setup.ps1" "$DIST/ionity-host-setup.ps1"

echo "==> Publishing linux-x64"
dotnet publish "$PROJ" -c Release -r linux-x64 -o "$DIST/linux-x64" \
  -p:PublishSingleFile=true -p:SelfContained=true -p:DebugType=none

echo "==> Publishing linux-arm64 (Raspberry Pi 5)"
dotnet publish "$PROJ" -c Release -r linux-arm64 -o "$DIST/linux-arm64" \
  -p:PublishSingleFile=true -p:SelfContained=true -p:DebugType=none

echo "==> Creating Linux tar.gz + self-extracting .sh files"
tar -czf "$DIST/ionity-local-drive-linux-x64.tar.gz" -C "$DIST/linux-x64" .
cat "$ROOT/build/linux-selfextract-header.sh" "$DIST/ionity-local-drive-linux-x64.tar.gz" \
  > "$DIST/ionity-local-drive-linux-x64.sh"
chmod +x "$DIST/ionity-local-drive-linux-x64.sh"
tar -czf "$DIST/ionity-local-drive-linux-arm64.tar.gz" -C "$DIST/linux-arm64" .
cat "$ROOT/build/linux-selfextract-header.sh" "$DIST/ionity-local-drive-linux-arm64.tar.gz" \
  > "$DIST/ionity-local-drive-linux-arm64.sh"
chmod +x "$DIST/ionity-local-drive-linux-arm64.sh"

echo
echo "Done! Artifacts in $DIST:"
ls -lh "$DIST" | grep -v '^d'
