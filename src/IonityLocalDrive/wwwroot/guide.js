/* Ionity Drive Guide — embedded offline assistant.
   A compact retrieval knowledge base with fuzzy scoring: no network, no external
   model, instant answers about setup, pairing, security, sync and troubleshooting. */
'use strict';

const GUIDE_KB = [
  {
    q: 'pair pairing code connect join 6-digit device new phone add',
    t: 'Pairing a new device',
    a: 'Open the drive address on the new device (same Wi-Fi) and enter the 6-digit code shown on the host — bottom blue line of the host console, the tray icon tooltip, or Connect & Setup → “Pair a device”. The code cycles every 60 s for security. Scanning the QR on the host pairs without typing. SSH-style: the code itself never travels over the network.'
  },
  {
    q: 'address url open browser which ip connect laptop phone',
    t: 'Finding the drive address',
    a: 'Use the LAN address printed by the host (e.g. http://192.168.124.4) from any device on the same Wi-Fi. Also available: https://ionity.local (mDNS, automatic on most devices) and your friendly hosts-file domain. All current addresses are listed in Connect & Setup → Addresses.'
  },
  {
    q: 'certificate ca https trust green lock install android settings security',
    t: 'Trusting the HTTPS certificate',
    a: 'HTTPS needs the Ionity root CA once per device: Connect & Setup → “Download ionity-root-ca.crt”. Windows: double-click → Install → Trusted Root Certification Authorities. Android: Settings → Security → Install a certificate → CA certificate. Linux: copy to /usr/local/share/ca-certificates and run update-ca-certificates. Plain-Wi-Fi HTTP with pairing needs no certificate at all.'
  },
  {
    q: 'android install app home screen pwa apk phone ios iphone ipad',
    t: 'Installing the app on Android / iOS',
    a: 'Open the drive in the phone browser, then: Android Chrome — “Install app” button in Connect & Setup (or browser menu → Add to Home screen). iPhone/iPad Safari — Share → Add to Home Screen. The PWA works offline for the app shell and reconnects to the host automatically.'
  },
  {
    q: 'upload folder folders drag drop multiple files structure',
    t: 'Uploading files and folders',
    a: 'Drag & drop files or whole folders anywhere on the Files view — folder structure is preserved. Or use the Upload / Upload folder buttons in the toolbar. A popup shows live speed and progress. Big files are fine: uploads stream up to 32 GB.'
  },
  {
    q: 'download zip speed save files where downloads go',
    t: 'Downloading',
    a: 'Select files → Download in the toolbar (folders arrive as ZIP). A popup shows live download speed. Files land in the device browser’s normal Downloads folder. The host’s real storage folder is shown in Connect & Setup → “Actual host storage location”.'
  },
  {
    q: 'vault encrypted secure passphrase aes lock unlock secret',
    t: 'Encrypted Vault',
    a: 'The Vault encrypts files with AES-256-GCM using a key derived from your passphrase (PBKDF2, 600k iterations). The passphrase is never stored — forgetting it means the files are unrecoverable by design. The key stays in memory max 30 minutes; lock it manually any time. Vault files on disk are unreadable ciphertext.'
  },
  {
    q: 'pin password protect lock drive security passphrase set',
    t: 'Connection PIN',
    a: 'Add a second layer beyond pairing: Connect & Setup → Connection PIN → Set. 6+ characters (numeric-only needs 8+). Stored as a salted PBKDF2-SHA256 hash. Wrong attempts are rate-limited and add random timing noise; repeat offenders get IP-banned for 15 minutes.'
  },
  {
    q: 'ban banned 429 too many requests blocked locked out',
    t: 'IP bans (intrusion guard)',
    a: 'Too many failed codes/PINs or API probing bans that IP for 15 minutes — it then receives only a minimal “Too many requests”. The host itself (localhost) is never banned. Bans appear in the Logs panel under [Security]. Wait out the 15 minutes or restart the host app to clear early.'
  },
  {
    q: 'sync folder two way delta webdav mount network drive',
    t: 'Sync & WebDAV',
    a: 'Folder Sync (Sync tab): pick a local folder; only new/changed files transfer, both directions — Chrome/Edge desktop & Android. WebDAV: mount the whole drive natively at /dav — Windows Map Network Drive, GNOME Files, or any Android file manager that speaks WebDAV.'
  },
  {
    q: 'update version new release restart check daily',
    t: 'Updates',
    a: 'Connect & Setup → Application updates → Check / Update & restart. The host also checks daily at 12:00 local time and can auto-install. Releases come from the GitHub releases page of ionity-local-drive.'
  },
  {
    q: 'ports firewall blocked cannot connect not working reach unreachable',
    t: 'Connection troubleshooting',
    a: 'Checklist: 1) Both devices on the same Wi-Fi/subnet. 2) Host firewall allows TCP 80/443 and UDP 5353 (the Windows one-click installer or ionity-host-setup.ps1 does this). 3) Use the exact address from Connect & Setup — VPNs (Proton, WireGuard) can hide the real LAN IP. 4) If ports were busy, the host falls back to 8080/8443 — the console report shows the active ports.'
  },
  {
    q: 'ionity link protocol scheme share deep open folder url',
    t: 'ionity:// links',
    a: 'Right-click any file/folder → “Copy Ionity link” gives e.g. ionity://Shared/Photos. On machines with the host installed, clicking it opens that folder directly (registered on Windows & Linux). Installed PWAs handle web+ionity:// links too.'
  },
  {
    q: 'pastezone clipboard paste text screenshot share quick',
    t: 'PasteZone',
    a: 'PasteZone is a shared clipboard for every paired device: paste text, screenshots or files on one device, grab them on another — live. Ctrl+V anywhere in the PasteZone view pastes both text and images. Items auto-expire after 30 days.'
  },
  {
    q: 'logs report console host see errors what happened monitor',
    t: 'Logs panel',
    a: 'Click the terminal button (bottom-right) to open the Logs panel: pinned host report on top (addresses, storage, ports), live log stream below, and the current pairing code in the title bar. Minimize with the — button. The host console shows the same layout with the code pinned on the blue bottom line.'
  },
  {
    q: 'raspberry pi linux arm install service systemd headless',
    t: 'Raspberry Pi / Linux hosting',
    a: 'Download ionity-local-drive-linux-arm64.sh (Pi 5) or -x64.sh, chmod +x and run. Add --install for a menu entry and ionity:// links, or run with sudo --install for a systemd service with firewall rules and CA trust — ideal for an always-on Pi drive.'
  },
  {
    q: 'replica redundant backup mirror second disk raid',
    t: 'Redundancy (replica)',
    a: 'Set "ReplicaRoot" in ionity.config.json to a second disk/NAS path. Every write mirrors there, and a self-healing sweep runs every 15 minutes to repair drift. Atomic writes everywhere prevent half-written files.'
  },
  {
    q: 'search find file content fuzzy typo inside text',
    t: 'Search',
    a: 'The top search box matches names AND file contents, tolerates typos (try “invce” for invoice), shows snippets, and scans in parallel for speed. Press Enter or the magnifier.'
  },
  {
    q: 'preview open docx xlsx pdf markdown office documents view',
    t: 'Document previews',
    a: 'Click any file to preview it in the browser — images, video, audio, PDF, DOCX, XLSX/CSV/ODS, Markdown, HTML/SVG, code and text. All viewers are bundled: previews work with zero internet.'
  },
  {
    q: 'who devices connected authorized revoke kick remove trust',
    t: 'Managing authorized devices',
    a: 'Connect & Setup → Authorized devices lists every paired device with its name, IP and last-seen time. Revoke instantly cuts a device off — its token dies immediately. Only token hashes are stored on disk.'
  },
  {
    q: 'dns spoofing hijacking dot doh dnssec interception snooping secure lookup safe',
    t: 'DNS security (spoofing, snooping, DoT/DoH/DNSSEC)',
    a: 'DoT, DoH and DNSSEC protect DNS lookups that leave your network to public resolvers/ISPs. Ionity never makes such lookups: it is reached by direct LAN IP, by ionity.local (mDNS, multicast on your own Wi-Fi — nothing sent to any ISP), or by a local hosts-file entry. So there is no public query to intercept. Spoofing/hijacking is also neutralised by the private CA: even if an attacker faked the IP or name, they cannot present a certificate signed by YOUR Ionity root CA, so trusted-HTTPS clients refuse the connection and the padlock breaks. Once the CA is installed, every byte is TLS 1.2/1.3 encrypted end-to-end, so a snooper on the Wi-Fi sees only ciphertext. Best posture: install the root CA, use HTTPS (not plain HTTP), and pair devices.'
  },
  {
    q: 'friendly domain ionity wifi storage host dns name masked cannot resolve hosts file',
    t: 'The ionity.wifi.storage friendly name',
    a: 'ionity.wifi.storage is a masked local name — it is NOT a public domain and .storage is a real TLD, so it will not resolve on its own. Make it work per device with: Connect & Setup → “Add friendly domain (hosts file)”, which runs a ready-made script mapping the name to this host’s LAN IP. Zero-config alternatives that always work: the direct LAN IP and https://ionity.local (mDNS). The friendly name is cosmetic masking of the IP; the real security comes from the private CA + HTTPS + pairing, not from the name.'
  },
  {
    q: 'install app android iphone ipad ios pwa home screen get the app download',
    t: 'Get the App (iOS / Android)',
    a: 'Open the Get the App tab. Android (Chrome): tap “Install app on this device”, or menu ⋮ → Install app / Add to Home screen. iPhone/iPad (Safari): Share → Add to Home Screen, then install the certificate profile for the green padlock. It is a full offline PWA — no App Store/Play Store needed. Desktop: Windows one-click installer and GitHub releases are on the same tab.'
  },
  {
    q: 'vault location move choose disk second drive nas sd card where stored relocate',
    t: 'Vault location & moving files',
    a: 'In Encrypted Vault → “Vault storage location” you can move the whole encrypted store to another disk/SD/NAS folder (it physically relocates all ciphertext; pick a path OUTSIDE the shared drive). You can also “Move a Drive file in…” to encrypt an existing file into the vault (optionally deleting the plaintext original), and “Move to Drive” to decrypt an entry back out to a folder. Only the host machine can change the vault location.'
  },
  {
    q: 'ai tools secrets scanner organize summarize duplicate tags insights sensitive',
    t: 'AI Tools',
    a: 'All offline: Duplicate finder (SHA-256), Smart tags, Storage insights, Sensitive-data scanner (flags exposed keys/tokens/passwords/emails before you share), Smart organizer (sorts loose files into Images/Documents/Videos/… — preview then apply), and a Document summarizer (extractive key sentences). “Ask AI about your files” is optional and only needs a local Ollama or OpenAI-compatible endpoint set in ionity.config.json.'
  }
];

function guideAnswer(query) {
  const words = query.toLowerCase().replace(/[^\w\s]/g, ' ').split(/\s+/).filter(w => w.length > 2);
  if (!words.length) return null;
  let best = null, bestScore = 0;
  for (const entry of GUIDE_KB) {
    const hay = (entry.q + ' ' + entry.t + ' ' + entry.a).toLowerCase();
    let score = 0;
    for (const w of words) {
      if (entry.q.includes(w)) score += 3;             // keyword field weighs most
      else if (hay.includes(w)) score += 1;
      else for (const kw of entry.q.split(' '))        // fuzzy: prefix/typo tolerance
        if (kw.startsWith(w.slice(0, 4)) && w.length > 3) { score += 1; break; }
    }
    if (score > bestScore) { bestScore = score; best = entry; }
  }
  return bestScore >= 2 ? best : null;
}

function initGuide() {
  const chat = $('#guideChat'), input = $('#guideInput');
  const say = (text, who, title) => {
    const el = document.createElement('div');
    el.className = 'guide-msg ' + who;
    el.innerHTML = (title ? `<b>${esc(title)}</b><br>` : '') + esc(text);
    chat.appendChild(el);
    chat.scrollTop = chat.scrollHeight;
  };
  const ask = q => {
    if (!q.trim()) return;
    say(q, 'me');
    const hit = guideAnswer(q);
    if (hit) say(hit.a, 'bot', hit.t);
    else say('I know this drive inside out — try asking about pairing, certificates, uploads, sync, the vault, updates, or troubleshooting. Tap a suggestion below.', 'bot');
    input.value = '';
  };
  $('#guideAskBtn').addEventListener('click', () => ask(input.value));
  input.addEventListener('keydown', e => { if (e.key === 'Enter') ask(input.value); });
  const chips = ['How do I pair a phone?', 'Install on Android', 'Folder sync', 'Encrypted Vault', 'Not connecting?', 'ionity:// links'];
  $('#guideChips').innerHTML = chips.map(c => `<button class="tbtn small guide-chip">${esc(c)}</button>`).join('');
  $$('#guideChips .guide-chip').forEach(b => b.addEventListener('click', () => ask(b.textContent)));
  say('Hi! I’m the built-in Drive Guide — fully offline. Ask me anything about using or securing your Ionity Local Drive.', 'bot');
}
initGuide();
