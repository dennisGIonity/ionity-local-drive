<div align="center">
  <img src="src/IonityLocalDrive/wwwroot/assets/ionity-logo-transparent.png" width="220" alt="Ionity Global">

# Ionity Local Drive

**Your Wi-Fi share drive, PasteZone & AI file hub — one portable file, every device.**

_Native-AI · AIoT · Cloud · Edge — by [Ionity Global (Pty) Ltd](https://ionity.co.za)_

</div>

---

## What it is

Ionity Local Drive turns any Windows or Linux machine into a **local share drive** for your whole
Wi-Fi network, reachable at **`https://ionity.local.home`** (or `https://ionity.local` via mDNS,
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

Then open the address printed in the console from any device on the same Wi-Fi.
Everything lives next to the executable in `IonityDrive/` — fully portable.

### The friendly domain

`https://ionity.local` works automatically on most devices (built-in mDNS responder).
For **`https://ionity.local.home`**, run the one-line hosts script from the app's
**Connect & Setup** tab (Windows `.ps1` / Linux `.sh`), and trust the CA from the same page.

## Configuration — `ionity.config.json`

```jsonc
{
  "Domain": "ionity.local.home",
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

## Architecture

- **ASP.NET Core (net10.0)** minimal API, single self-contained file, web UI embedded in the binary
- `Services/` — certificates, mDNS responder, safe path resolution, parallel search, paste zone, replica mirroring, AI
- `Api/` — files, paste, AI, sync manifest, WebDAV (class-1), system/setup
- `wwwroot/` — dependency-light vanilla SPA in the Ionity Global design system, unique SVG icon set, bundled fonts & viewers (works with zero internet)

---

© Ionity Global (Pty) Ltd — Policy 986 AED. Branding from
[ionity-assets](https://github.com/Ionity-Global-Pty-Ltd/ionity-assets).
