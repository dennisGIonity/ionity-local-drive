<div align="center">
  <img src="src/IonityLocalDrive/wwwroot/assets/ionity-logo-transparent.png" width="220" alt="Ionity Global">

# Ionity Local Drive

**Your Wi-Fi share drive, PasteZone & AI file hub — one portable file, every device.**

_Native-AI · AIoT · Cloud · Edge — by [Ionity Global (Pty) Ltd](https://ionity.co.za)_

</div>

---

## What it is

Ionity Local Drive turns any Windows or Linux machine into a **share drive** for your whole
Wi-Fi network, reachable at **`https://ionity.wifi-drive`** (or `https://ionity.local` via mDNS,
or the LAN IP directly). Every phone, tablet and laptop opens the same beautiful web app —
installable as a **PWA on Android/iOS**.

Since v1.6 the drive can run from **either of two storage locations**, switchable at any time
from **Connect & Setup → Storage location** (on the host) without a restart:

| | |
|---|---|
| ☁ **Cloud folder** | A Google Drive folder, read and written directly through the Drive API. Nothing is copied or synced to the host — what is in the folder is exactly what every device sees, and you decide what goes in or out (in Google Drive or through the app). |
| 🖴 **Local folder** | A folder on the host's own disk (the classic mode). Works with no internet. |

Both stay configured; switching only changes which one is active — nothing is moved, copied or
deleted. If the cloud folder is selected but the host isn't signed in to Google (or the folder
can't be opened), the drive starts on the local folder and says so.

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
Settings and host secrets live next to the executable in `ionity-data/`; files live in the
Google Drive folder (or in `IonityDrive/` in Local mode).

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

## Cloud folder (Google Drive)

The cloud option uses one Google Drive folder — by default **Offline_Server**
(`1FPglU6NBZIm-KKR-Nal_mx5owEMXV-1C`); paste any other folder link in the Storage location card.
The host signs in to Google once and then serves that folder to every device on the Wi-Fi.

**One-time setup on the host** — easiest in the app: Connect & Setup → Storage location →
*Upload Google client JSON* → *Sign in to Google* → *Use cloud folder*. Or from the console:

1. In [Google Cloud Console](https://console.cloud.google.com): create a project, enable the
   **Google Drive API**, set up the OAuth consent screen (External, add yourself as a test user)
   and create an **OAuth client ID** of type **Desktop app**. Download its JSON.
   Then set the consent screen's publishing status to **In production** — while it stays in
   "Testing", Google expires the sign-in after 7 days and the drive stops until you log in again.
   (Google shows an "unverified app" warning on sign-in; choose *Advanced → Continue*.)
2. Save the JSON as `ionity-data/google-oauth-client.json` next to the program — or keep it in
   `E:\.claude\_vault\` and point `GoogleDrive.ClientSecretPath` at it.
3. Run `IonityLocalDrive --google-login` and sign in with the Google account that owns (or has
   **Editor** access to) the folder. The refresh token is stored in
   `ionity-data/google-drive-token.json` on the host only — never in Drive, never in git.
   Headless Raspberry Pi: sign in on a PC, then copy that token file to the Pi's `ionity-data/`.
4. Start the drive normally. The console shows the folder name it connected to.

**How it behaves**

| | |
|---|---|
| Live, no local copy | Lists, previews, downloads (with range/seek), uploads (resumable, any size), rename, move, copy, WebDAV — all go straight to Drive |
| Your own changes | Files you add/remove in Google Drive yourself appear on every device within ~30 s (Drive change feed) |
| Deleting | Goes to the **Google Drive bin** (recoverable for 30 days), never permanent |
| Google Docs/Sheets/Slides | Shown as `.docx` / `.xlsx` / `.pptx` (Drawings as `.png`) and exported on download |
| Shortcuts | Followed to their target |
| Search | Name search over the folder tree + Google's own full-text index (finds text inside PDFs and Office files too) |
| Duplicates | Uses Drive's MD5 checksums — no downloads needed |
| Kept on the host | Only secrets and settings: certificates, pairing keys, PIN hash, the Encrypted Vault and the Google token (`ionity-data/`) |
| Replica mirroring | Not used in Google Drive mode (Drive is already redundant) |
| No internet | The host still starts; folder access resumes once Google is reachable |

A service account also works (`GoogleDrive.ServiceAccountKeyPath`, folder shared with the
service-account email), but Google gives service accounts no storage quota, so uploads only work
on a Workspace **shared drive**. For a personal Gmail folder use the sign-in above.

## Configuration — `ionity.config.json`

```jsonc
{
  "Domain": "ionity.wifi-drive",
  "HttpsPort": 443,            // auto-falls back to 8443 → 9443
  "StorageMode": "GoogleDrive", // active location: "GoogleDrive" (cloud) or "Local"
  "GoogleDrive": {
    "FolderId": "1FPglU6NBZIm-KKR-Nal_mx5owEMXV-1C", // the id in the folder's Drive URL
    "ClientSecretPath": "E:/.claude/_vault/ionity-drive-oauth-client.json", // only for --google-login
    "LoginHint": null,          // optional e-mail pre-filled on the Google sign-in page
    "CacheSeconds": 20,         // how long folder listings are cached
    "ChangePollSeconds": 30     // how often outside changes are picked up (0 = off)
  },
  "StorageRoot": "",            // Local mode only; default: ./IonityDrive
  "ReplicaRoot": "D:/IonityMirror",  // Local mode only: optional second-disk redundancy
  "AiEndpoint": "http://localhost:11434", // optional: Ollama / OpenAI-compatible
  "AiModel": "llama3.2"
}
```

Existing installs pick up the new keys automatically on first start. Until the host is signed in
to Google they keep running from the local folder.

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
- `Services/Storage/` — `StorageManager` (switches the active location live via `SwitchableStorage`) and the backends behind one interface: `GoogleDriveBackend` (Drive API v3, resumable uploads, path↔id cache, change feed) and `LocalStorageBackend`; `GoogleAuth` (OAuth installed-app sign-in with PKCE, or service account)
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
