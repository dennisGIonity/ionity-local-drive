/* Ionity Local Drive — service worker: cache the app shell, network-first for everything else */
const CACHE = 'ionity-drive-v12';
const SHELL = ['./', 'index.html', 'style.css', 'app.js', 'icons.js', 'lib-qrcode.min.js', 'lib-marked.min.js', 'guide.js', 'manifest.webmanifest',
  'assets/ionity-logo-transparent.png', 'assets/icon-192.png', 'assets/icon-512.png', 'assets/favicon.ico',
  'fonts/SpaceGrotesk-500.woff2', 'fonts/SpaceGrotesk-700.woff2', 'fonts/Inter-400.woff2', 'fonts/Inter-600.woff2', 'fonts/JetBrainsMono-400.woff2'];

self.addEventListener('install', e => {
  e.waitUntil(caches.open(CACHE).then(c => c.addAll(SHELL)).then(() => self.skipWaiting()));
});

self.addEventListener('activate', e => {
  e.waitUntil(caches.keys().then(keys =>
    Promise.all(keys.filter(k => k !== CACHE).map(k => caches.delete(k)))).then(() => self.clients.claim()));
});

self.addEventListener('fetch', e => {
  const url = new URL(e.request.url);
  if (e.request.method !== 'GET' || url.pathname.startsWith('/api/')) return; // APIs always live
  // The Gate^Flame fleet dashboard is a separate app behind a login: never cache
  // its pages or health data, and never answer for it with this app's shell.
  if (url.pathname === '/gateflame' || url.pathname.startsWith('/gateflame/')) return;
  e.respondWith(
    fetch(e.request)
      .then(resp => {
        if (resp.ok && url.origin === self.location.origin) {
          const clone = resp.clone();
          caches.open(CACHE).then(c => c.put(e.request, clone));
        }
        return resp;
      })
      .catch(() => caches.match(e.request).then(m => m || caches.match('index.html')))
  );
});
