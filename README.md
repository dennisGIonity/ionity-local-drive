<div align="center">
  <img src="src/IonityLocalDrive/wwwroot/assets/ionity-logo-transparent.png" width="220" alt="Ionity Global">

# Ionity Local Drive

**Your Wi-Fi share drive, PasteZone & AI file hub — one portable file, every device.**

_Native-AI · AIoT · Cloud · Edge — by [Ionity Global (Pty) Ltd](https://ionity.co.za)_

</div>

---

## What it is

Ionity Local Drive turns any Windows or Linux machine into a **local share drive** for your whole
Wi-Fi network, reachable at **`https://ionity.wifi-drive`** (or `https://ionity.local` via mDNS,
or the LAN IP directly). Every phone, tablet and laptop opens the same beautiful web app —
installable as a **PWA on Android/iOS** — no cloud, no accounts, no data leaving your network.

## Features

| | |
|---|---|
| 🗂 **Full file explorer** | Upload (drag & drop), download, folder-ZIP, copy/cut/paste, rename, delete, new folders & notes, grid/list views, keyboard shortcuts, context menu, live multi-device refresh (SSE) |
| 📋 **PasteZone** | A shared clipboard for every device — paste text, screenshots or files on one device, grab them on another, live |
| 🔍 **Smart search** | Names + file contents, fuzzy matching (typo-tolerant), snippets, parallel scanning |
| 👁 **Opens all doc types** | Images, video, audio, PDF, **DOCX** (mammoth), **XLSX/CSV/ODS** (SheetJS), **Markdown**, HTML/SVG, code & text — all rendered offline in the browser |
| 🔄 **Sync** | Delta **Folder Sync** (browser ↔ drive, only changed files, both directions) + **WebDAV** at `/dav` so the drive mounts natively in Windows Explorer, GNOME Files, and Android file managers |
| 🌳 **Folder tree** | Lazy-loaded folder tree beside the file pane, kept in sync with the current folder |
| 📶 **Scan-to-pair (SSH-style)** | Connect over plain Wi-Fi — no certificates. The host shows a 6-digit code + QR that cycles every 60 s (console, Setup tab and tray icon); scanning pairs instantly. The code never travels over the network (HMAC challenge/response, like SSH keys). Paired devices appear in a revocable **Authorized devices** list |
| 🔗 **ionity:// links** | Its own URL scheme: `ionity://Shared/Photos` opens that folder from anywhere — registered on Windows/Linux hosts automatically, `web+ionity://` handled by the installed PWA |
| 🔐 **Top security** | Optional connection PIN/passphrase (PBKDF2-SHA256, 600k iterations), rate-limited login, HttpOnly sessions, strict security headers, and an authenticated AES-256-GCM Encrypted Vault |
| 🛡 **Redundant** | Optional replica mirroring to a second disk with a self-healing sweep every 15 min; atomic writes everywhere |
| ✨ **AI tools** | Duplicate finder (SHA-256), smart auto-tags (finance/screenshots/sensitive/stale/…), storage insights, and optional **Ask-AI chat** through any Ollama / OpenAI-compatible endpoint |
| 🔒 **HTTPS everywhere** | Generates its own root CA + server certificate (SANs cover the friendly domain, mDNS name, hostname and all LAN IPs); download & trust the CA once per device |
| 📱 **Web app for Android** | PWA with manifest + service worker: install from the browser menu, works offline for the shell, share-target ready |

## Quick start

### Windows
```
IonityLocalDrive-win-x64.exe        ← double-click. That's it.
```

### Linux
```bash
./ionity-local-drive-linux-x64.sh             # run portable
./ionity-local-drive-linux-x64.sh --install   # install + menu entry ("ionity-drive")
./ionity-local-drive-linux-x64.sh --extract d # just unpack
```

### Raspberry Pi 5 (64-bit Raspberry Pi OS / Ubuntu)
```bash
chmod +x ionity-local-drive-linux-arm64.sh
./ionity-local-drive-linux-arm64.sh
```

Then open the address printed in the console from any device on the same Wi-Fi.
On first connect, type the cycling 6-digit code from the host screen — or scan its QR
to pair without typing. No certificate installation is needed for the HTTP + pairing flow;
HTTPS remains available for devices that trust the Ionity CA.
Everything lives next to the executable in `IonityDrive/` — fully portable.

### GitHub-hosted PWA

Every push to `main` deploys `wwwroot` to GitHub Pages. Open the Pages app, enter the
host's secure LAN address (for example `https://192.168.124.4`), and install it from
the browser menu. Install the Ionity CA from the host's HTTP bootstrap page first.
The hosted PWA connects directly to the local server; files never pass through GitHub.

Allow **TCP 80 and 443** plus **UDP 5353** on the host's local/private network. The
installer configures these rules. If the preferred ports are occupied, the console
and Connect & Setup page show the selected fallback ports.

### The friendly domain

`https://ionity.local` works automatically on most devices (built-in mDNS responder).
For **`https://ionity.wifi-drive`**, run the one-line hosts script from the app's
**Connect & Setup** tab (Windows `.ps1` / Linux `.sh`), and trust the CA from the same page.

## Configuration — `ionity.config.json`

```jsonc
{
  "Domain": "ionity.wifi-drive",
  "HttpsPort": 443,            // auto-falls back to 8443 → 9443
  "StorageRoot": "",            // default: ./IonityDrive
  "ReplicaRoot": "D:/IonityMirror",  // optional second-disk redundancy
  "AiEndpoint": "http://localhost:11434", // optional: Ollama / OpenAI-compatible
  "AiModel": "llama3.2"
}
```

## Build from source

Requires the .NET 10 SDK.

```powershell
build\build-all.ps1     # Windows
```
```bash
build/build.sh          # Linux/macOS
```

Artifacts land in `dist/`: the portable `IonityLocalDrive-win-x64.exe` and the
self-extracting `ionity-local-drive-linux-x64.sh`.
Raspberry Pi 5 uses `ionity-local-drive-linux-arm64.sh`.

## Architecture

- **ASP.NET Core (net10.0)** minimal API, single self-contained file, web UI embedded in the binary
- `Services/` — certificates, mDNS responder, safe path resolution, parallel search, paste zone, replica mirroring, AI
- `Api/` — files, paste, AI, sync manifest, WebDAV (class-1), system/setup
- `wwwroot/` — dependency-light vanilla SPA in the Ionity Global design system, unique SVG icon set, bundled fonts & viewers (works with zero internet)

---

## License

**Source-available, proprietary.** The code is public to read, study and run;
all rights remain with Ionity Global (Pty) Ltd. Commercial redistribution and
distributing modified copies require written permission — see [LICENSE](LICENSE).

© 2026 Ionity Global (Pty) Ltd — Policy 986 AED. Branding from
[ionity-assets](https://github.com/Ionity-Global-Pty-Ltd/ionity-assets).
