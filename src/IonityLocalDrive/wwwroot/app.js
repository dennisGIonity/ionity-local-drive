/* Ionity Local Drive — web client (Ionity Global design system) */
'use strict';

const $ = s => document.querySelector(s);
const $$ = s => [...document.querySelectorAll(s)];
const isRemotePwa = location.hostname.endsWith('github.io');
let API_ORIGIN = isRemotePwa
  ? (new URLSearchParams(location.search).get('server') || localStorage.getItem('ionityServer') || '')
  : '';
API_ORIGIN = API_ORIGIN.replace(/\/+$/, '');
let DEVICE_TOKEN = localStorage.getItem('ionityDeviceToken') || '';
const apiUrl = path => API_ORIGIN && (path.startsWith('/api/') || path.startsWith('/dav'))
  ? API_ORIGIN + path
  : path;
const netFetch = (url, options = {}) => {
  const opts = { credentials: 'include', ...options };
  if (DEVICE_TOKEN)
    opts.headers = { Authorization: 'Bearer ' + DEVICE_TOKEN, ...(opts.headers || {}) };
  return fetch(apiUrl(url), opts);
};
const api = {
  async get(url) { const r = await netFetch(url); if (!r.ok) throw await err(r); return r.json(); },
  async post(url, body) {
    const r = await netFetch(url, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
    if (!r.ok) throw await err(r); return r.json().catch(() => ({}));
  },
  async del(url) { const r = await netFetch(url, { method: 'DELETE' }); if (!r.ok) throw await err(r); }
};
async function err(r) { try { const j = await r.json(); return new Error(j.error || r.statusText); } catch { return new Error(r.statusText); } }

/* ==================== SSH-style pairing crypto (plain-HTTP safe) ==================== */
/* Compact SHA-256 + HMAC — crypto.subtle is unavailable on http://, so we bring our own. */
const sha256 = (() => {
  const K = new Uint32Array(64), H0 = new Uint32Array(8);
  (() => {
    const isPrime = n => { for (let i = 2; i * i <= n; i++) if (n % i === 0) return false; return true; };
    const frac = (x, p) => ((x - Math.floor(x)) * 0x100000000) | 0;
    for (let n = 2, i = 0; i < 64; n++) if (isPrime(n)) {
      if (i < 8) H0[i] = frac(Math.sqrt(n));
      K[i++] = frac(Math.cbrt(n));
    }
  })();
  const rr = (x, n) => (x >>> n) | (x << (32 - n));
  return bytes => {
    const l = bytes.length, bl = l * 8;
    const data = new Uint8Array(((l + 8) >> 6 << 6) + 64);
    data.set(bytes); data[l] = 0x80;
    new DataView(data.buffer).setUint32(data.length - 4, bl >>> 0);
    new DataView(data.buffer).setUint32(data.length - 8, Math.floor(bl / 0x100000000));
    const H = H0.slice(), w = new Uint32Array(64), dv = new DataView(data.buffer);
    for (let off = 0; off < data.length; off += 64) {
      for (let i = 0; i < 16; i++) w[i] = dv.getUint32(off + i * 4);
      for (let i = 16; i < 64; i++) {
        const s0 = rr(w[i-15],7) ^ rr(w[i-15],18) ^ (w[i-15]>>>3);
        const s1 = rr(w[i-2],17) ^ rr(w[i-2],19) ^ (w[i-2]>>>10);
        w[i] = (w[i-16] + s0 + w[i-7] + s1) | 0;
      }
      let [a,b,c,d,e,f,g,h] = H;
      for (let i = 0; i < 64; i++) {
        const S1 = rr(e,6) ^ rr(e,11) ^ rr(e,25), ch = (e & f) ^ (~e & g);
        const t1 = (h + S1 + ch + K[i] + w[i]) | 0;
        const S0 = rr(a,2) ^ rr(a,13) ^ rr(a,22), mj = (a & b) ^ (a & c) ^ (b & c);
        const t2 = (S0 + mj) | 0;
        h=g; g=f; f=e; e=(d+t1)|0; d=c; c=b; b=a; a=(t1+t2)|0;
      }
      H[0]=(H[0]+a)|0; H[1]=(H[1]+b)|0; H[2]=(H[2]+c)|0; H[3]=(H[3]+d)|0;
      H[4]=(H[4]+e)|0; H[5]=(H[5]+f)|0; H[6]=(H[6]+g)|0; H[7]=(H[7]+h)|0;
    }
    const out = new Uint8Array(32), ov = new DataView(out.buffer);
    for (let i = 0; i < 8; i++) ov.setUint32(i * 4, H[i]);
    return out;
  };
})();
function hmacSha256Hex(keyStr, msgStr) {
  const te = new TextEncoder();
  let key = te.encode(keyStr);
  if (key.length > 64) key = sha256(key);
  const ipad = new Uint8Array(64).fill(0x36), opad = new Uint8Array(64).fill(0x5c);
  for (let i = 0; i < key.length; i++) { ipad[i] ^= key[i]; opad[i] ^= key[i]; }
  const msg = te.encode(msgStr);
  const inner = new Uint8Array(64 + msg.length); inner.set(ipad); inner.set(msg, 64);
  const outer = new Uint8Array(96); outer.set(opad); outer.set(sha256(inner), 64);
  return [...sha256(outer)].map(b => b.toString(16).padStart(2, '0')).join('');
}

const state = {
  path: '',
  entries: [],
  selected: new Set(),
  clipboard: null,
  view: 'files',
  gridMode: localStorage.getItem('gridMode') !== '0',
  searchMode: false,
  sysInfo: null,
  syncDir: null, // FileSystemDirectoryHandle
  auth: null
};

const fmtSize = n => n < 0 ? '' : n < 1024 ? n + ' B' : n < 1048576 ? (n/1024).toFixed(1) + ' KB' : n < 1073741824 ? (n/1048576).toFixed(1) + ' MB' : (n/1073741824).toFixed(2) + ' GB';
const fmtDate = d => new Date(d).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' });
const esc = s => String(s).replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));

/* stamp all [data-ic] elements with their SVG icon */
function applyIcons(root = document) {
  root.querySelectorAll('[data-ic]').forEach(el => {
    if (!el.querySelector('svg')) el.insertAdjacentHTML('afterbegin', icon(el.dataset.ic));
  });
}
applyIcons();

/* ============================ toasts / modal ============================ */
function toast(msg, cls = '') {
  const el = document.createElement('div');
  el.className = 'toast ' + cls;
  el.textContent = msg;
  $('#toasts').appendChild(el);
  setTimeout(() => el.remove(), 4200);
}

function modal({ title, value = '', textarea = false, okText = 'OK' }) {
  return new Promise(resolve => {
    $('#modalTitle').textContent = title;
    const input = $('#modalInput'), area = $('#modalArea');
    input.hidden = textarea; area.hidden = !textarea;
    (textarea ? area : input).value = value;
    $('#modalOk').textContent = okText;
    $('#modal').hidden = false;
    (textarea ? area : input).focus();
    if (!textarea) { const dot = value.lastIndexOf('.'); input.setSelectionRange(0, dot > 0 ? dot : value.length); }
    const done = v => { $('#modal').hidden = true; cleanup(); resolve(v); };
    const onOk = () => done((textarea ? area : input).value);
    const onCancel = () => done(null);
    const onKey = e => { if (e.key === 'Escape') onCancel(); if (e.key === 'Enter' && !textarea) onOk(); };
    function cleanup() {
      $('#modalOk').removeEventListener('click', onOk);
      $('#modalCancel').removeEventListener('click', onCancel);
      document.removeEventListener('keydown', onKey);
    }
    $('#modalOk').addEventListener('click', onOk);
    $('#modalCancel').addEventListener('click', onCancel);
    document.addEventListener('keydown', onKey);
  });
}

/* ============================ navigation ============================ */
function switchView(name) {
  state.view = name;
  $$('.view').forEach(v => v.hidden = true);
  $('#view-' + name).hidden = false;
  $$('.nav-item').forEach(b => b.classList.toggle('active', b.dataset.view === name && (name !== 'files' || (b.dataset.path ?? '') === '' || state.path.startsWith(b.dataset.path))));
  $('#sidebar').classList.remove('open');
  if (name === 'paste') loadPaste();
  if (name === 'vault') loadVault();
  if (name === 'ai') refreshAiStatus();
  if (name === 'getapp') loadGetApp();
  if (name === 'setup') loadSetup();
  if (name === 'sync') loadSyncView();
}

$$('.nav-item').forEach(btn => btn.addEventListener('click', () => {
  if (btn.dataset.view === 'files') { state.searchMode = false; loadDir(btn.dataset.path ?? ''); }
  switchView(btn.dataset.view);
}));
$('#menuBtn').addEventListener('click', () => $('#sidebar').classList.toggle('open'));

/* ============================ file explorer ============================ */
async function loadDir(path) {
  state.searchMode = false;
  try {
    const data = await api.get('/api/fs/list?path=' + encodeURIComponent(path));
    state.path = data.path;
    state.entries = data.entries;
    state.selected.clear();
    renderCrumbs();
    renderEntries();
    renderFolderTree();
    history.replaceState(null, '', '#' + encodeURIComponent(path));
  } catch (e) { toast(e.message, 'err'); }
}

/* ============================ adjacent folder tree ============================ */
let treeRenderId = 0;
async function renderFolderTree() {
  const renderId = ++treeRenderId;
  const tree = $('#folderTree');
  tree.innerHTML = '';
  const root = createTreeNode({ name: 'Drive', path: '' });
  tree.appendChild(root);
  await expandTreeNode(root, true);
  if (renderId !== treeRenderId) return;

  let parent = root;
  let accumulated = '';
  for (const part of state.path.split('/').filter(Boolean)) {
    accumulated = accumulated ? accumulated + '/' + part : part;
    const child = [...parent.querySelector(':scope > .tree-children').children]
      .find(x => x.dataset.path === accumulated);
    if (!child) break;
    parent = child;
    await expandTreeNode(parent, true);
    if (renderId !== treeRenderId) return;
  }
  tree.querySelectorAll('.tree-row').forEach(row =>
    row.classList.toggle('active', row.parentElement.dataset.path === state.path));
}

function createTreeNode(folder) {
  const node = document.createElement('div');
  node.className = 'tree-node';
  node.dataset.path = folder.path;
  node.innerHTML = `<div class="tree-row"><button class="tree-expander" title="Expand">›</button>${icon(folder.path === 'Shared' ? 'folderShared' : 'folder')}<span class="tree-name">${esc(folder.name)}</span></div><div class="tree-children" hidden></div>`;
  const row = node.querySelector('.tree-row');
  const expander = node.querySelector('.tree-expander');
  row.addEventListener('click', ev => {
    if (ev.target.closest('.tree-expander')) return;
    loadDir(folder.path);
  });
  expander.addEventListener('click', () => expandTreeNode(node));
  return node;
}

async function expandTreeNode(node, forceOpen = false) {
  const children = node.querySelector(':scope > .tree-children');
  const expander = node.querySelector(':scope > .tree-row > .tree-expander');
  if (!children.hidden && !forceOpen) {
    children.hidden = true;
    expander.textContent = '›';
    return;
  }
  if (!node.dataset.loaded) {
    try {
      const data = await api.get('/api/fs/list?path=' + encodeURIComponent(node.dataset.path));
      for (const folder of data.entries.filter(x => x.isDir))
        children.appendChild(createTreeNode(folder));
      node.dataset.loaded = '1';
      if (!children.children.length) expander.style.visibility = 'hidden';
    } catch { return; }
  }
  children.hidden = false;
  expander.textContent = '⌄';
}

function renderCrumbs() {
  const parts = state.path ? state.path.split('/') : [];
  let html = `<a data-p="">drive:/</a>`;
  let acc = '';
  for (const p of parts) {
    acc = acc ? acc + '/' + p : p;
    html += `<span class="sep">›</span><a data-p="${esc(acc)}">${esc(p)}</a>`;
  }
  $('#crumbs').innerHTML = state.searchMode ? `<a data-p="${esc(state.path)}">← back</a><span class="sep">|</span>&nbsp;search results` : html;
  $$('#crumbs a').forEach(a => a.addEventListener('click', () => loadDir(a.dataset.p)));
}

function renderEntries() {
  const list = $('#fileList');
  list.className = state.gridMode ? 'grid' : 'rows';
  list.innerHTML = '';
  for (const e of state.entries) {
    const div = document.createElement('div');
    div.className = 'entry' + (state.selected.has(e.path) ? ' sel' : '') +
      (state.clipboard?.cut && state.clipboard.paths.includes(e.path) ? ' cut' : '');
    div.dataset.path = e.path;
    const ic = e.kind === 'image' && !e.isDir
      ? `<img class="thumb" loading="lazy" src="${apiUrl('/api/fs/download?inline=true&path=' + encodeURIComponent(e.path))}" alt="">`
      : icon(e.isDir ? (e.path === 'Shared' ? 'folderShared' : 'folder') : e.kind);
    div.innerHTML = `${ic}<span class="name">${esc(e.name)}</span>` +
      (e.snippet ? `<span class="snippet">…${esc(e.snippet)}…</span>` : '') +
      `<span class="meta">${e.isDir ? 'folder' : fmtSize(e.size)}</span><span class="meta">${fmtDate(e.modified)}</span>`;
    div.addEventListener('click', ev => onEntryClick(e, div, ev));
    div.addEventListener('dblclick', () => openEntry(e));
    div.addEventListener('contextmenu', ev => { ev.preventDefault(); onEntryContext(e, ev); });
    list.appendChild(div);
  }
  updateStatus();
}

function onEntryClick(e, div, ev) {
  if (ev.ctrlKey || ev.metaKey) {
    state.selected.has(e.path) ? state.selected.delete(e.path) : state.selected.add(e.path);
  } else if (ev.shiftKey && state.selected.size) {
    const paths = state.entries.map(x => x.path);
    const last = [...state.selected][state.selected.size - 1];
    const [a, b] = [paths.indexOf(last), paths.indexOf(e.path)].sort((x, y) => x - y);
    for (let i = a; i <= b; i++) state.selected.add(paths[i]);
  } else {
    state.selected.clear();
    state.selected.add(e.path);
  }
  renderSelection();
}

function renderSelection() {
  $$('#fileList .entry').forEach(el => el.classList.toggle('sel', state.selected.has(el.dataset.path)));
  updateStatus();
}

function updateStatus() {
  const dirs = state.entries.filter(e => e.isDir).length;
  const files = state.entries.length - dirs;
  const bytes = state.entries.filter(e => !e.isDir).reduce((s, e) => s + Math.max(0, e.size), 0);
  $('#dirInfo').textContent = `${dirs} folders · ${files} files · ${fmtSize(bytes)}`;
  $('#selInfo').textContent = state.selected.size ? `${state.selected.size} selected` : '';
}

function openEntry(e) {
  if (e.isDir) { loadDir(e.path); return; }
  showPreview(e);
}

/* ============================ preview (all doc types) ============================ */
const _loadedLibs = {};
function loadLib(src) {
  if (_loadedLibs[src]) return _loadedLibs[src];
  _loadedLibs[src] = new Promise((res, rej) => {
    const s = document.createElement('script');
    s.src = src; s.onload = res; s.onerror = () => rej(new Error('Failed to load ' + src));
    document.head.appendChild(s);
  });
  return _loadedLibs[src];
}

const extOf = name => name.slice(name.lastIndexOf('.')).toLowerCase();

async function showPreview(e) {
  const url = apiUrl('/api/fs/download?inline=true&path=' + encodeURIComponent(e.path));
  const body = $('#previewBody');
  body.innerHTML = '';
  $('#previewName').textContent = e.name;
  $('#previewDl').href = apiUrl('/api/fs/download?path=' + encodeURIComponent(e.path));
  $('#preview').hidden = false;
  const ext = extOf(e.name);

  try {
    if (e.kind === 'image') body.innerHTML = `<img src="${url}">`;
    else if (e.kind === 'video') body.innerHTML = `<video src="${url}" controls autoplay></video>`;
    else if (e.kind === 'audio') body.innerHTML = `<audio src="${url}" controls autoplay style="width:80%"></audio>`;
    else if (e.kind === 'pdf') body.innerHTML = `<iframe src="${url}"></iframe>`;
    else if (ext === '.docx') await previewDocx(url, body);
    else if (ext === '.xlsx' || ext === '.xls' || ext === '.ods' || ext === '.csv') await previewSheet(url, body, ext);
    else if (ext === '.md' || ext === '.markdown') await previewMarkdown(e.path, body);
    else if (ext === '.html' || ext === '.htm' || ext === '.svg') body.innerHTML = `<iframe src="${url}" sandbox="allow-same-origin"></iframe>`;
    else if (e.kind === 'text' || e.kind === 'code') await previewText(e.path, body);
    else body.innerHTML = `<pre>No inline viewer for “${esc(ext)}”.\n\nUse Download — or mount the drive (Sync tab) and open it with a native app.</pre>`;
  } catch (ex) {
    body.innerHTML = `<pre>Preview failed: ${esc(ex.message)}\n\nUse Download instead.</pre>`;
  }
}

async function previewText(path, body) {
  body.innerHTML = '<pre>Loading…</pre>';
  const r = await netFetch('/api/fs/text?path=' + encodeURIComponent(path));
  if (!r.ok) throw new Error('cannot read file');
  body.querySelector('pre').textContent = await r.text();
}

async function previewMarkdown(path, body) {
  body.innerHTML = '<pre>Loading…</pre>';
  const r = await netFetch('/api/fs/text?path=' + encodeURIComponent(path));
  if (!r.ok) throw new Error('cannot read file');
  const md = await r.text();
  const div = document.createElement('div');
  div.className = 'mdview';
  div.innerHTML = marked.parse(md);
  body.innerHTML = ''; body.appendChild(div);
}

async function previewDocx(url, body) {
  body.innerHTML = '<pre>Rendering document…</pre>';
  await loadLib('/lib-mammoth.min.js');
  const buf = await (await netFetch(url)).arrayBuffer();
  const result = await mammoth.convertToHtml({ arrayBuffer: buf });
  const div = document.createElement('div');
  div.className = 'docview';
  div.innerHTML = result.value;
  body.innerHTML = ''; body.appendChild(div);
}

async function previewSheet(url, body, ext) {
  body.innerHTML = '<pre>Rendering spreadsheet…</pre>';
  await loadLib('/lib-xlsx.min.js');
  const buf = await (await netFetch(url)).arrayBuffer();
  const wb = XLSX.read(buf, { type: 'array' });
  const wrap = document.createElement('div');
  wrap.className = 'sheetview';
  const tabs = document.createElement('div');
  tabs.className = 'tabs';
  const table = document.createElement('div');
  const show = name => {
    table.innerHTML = XLSX.utils.sheet_to_html(wb.Sheets[name], { header: '', footer: '' });
    tabs.querySelectorAll('button').forEach(b => b.classList.toggle('on', b.textContent === name));
  };
  for (const name of wb.SheetNames) {
    const b = document.createElement('button');
    b.textContent = name;
    b.addEventListener('click', () => show(name));
    tabs.appendChild(b);
  }
  if (wb.SheetNames.length > 1) wrap.appendChild(tabs);
  wrap.appendChild(table);
  body.innerHTML = ''; body.appendChild(wrap);
  show(wb.SheetNames[0]);
}

$('#previewClose').addEventListener('click', () => { $('#preview').hidden = true; $('#previewBody').innerHTML = ''; });

/* ============================ toolbar actions ============================ */
const selPaths = () => [...state.selected];

$('#btnRefresh').addEventListener('click', () => loadDir(state.path));
$('#btnViewMode').addEventListener('click', () => {
  state.gridMode = !state.gridMode;
  localStorage.setItem('gridMode', state.gridMode ? '1' : '0');
  const btn = $('#btnViewMode');
  btn.innerHTML = icon(state.gridMode ? 'grid' : 'listView');
  renderEntries();
});

$('#btnUpload').addEventListener('click', () => $('#filePicker').click());
$('#filePicker').addEventListener('change', e => { uploadFiles([...e.target.files], state.path); e.target.value = ''; });
$('#btnUploadFolder').addEventListener('click', () => $('#folderPicker').click());
$('#folderPicker').addEventListener('change', e => { uploadFiles([...e.target.files], state.path); e.target.value = ''; });

$('#btnNewFolder').addEventListener('click', async () => {
  const name = await modal({ title: 'New folder name', value: 'New folder' });
  if (!name) return;
  try { await api.post('/api/fs/mkdir', { path: (state.path ? state.path + '/' : '') + name }); toast('Folder created', 'ok'); loadDir(state.path); }
  catch (e) { toast(e.message, 'err'); }
});

$('#btnNewFile').addEventListener('click', async () => {
  const name = await modal({ title: 'New note name', value: 'note.txt' });
  if (!name) return;
  const content = await modal({ title: name, textarea: true, okText: 'Save' });
  if (content === null) return;
  try { await api.post('/api/fs/write-text', { path: (state.path ? state.path + '/' : '') + name, content }); toast('Saved', 'ok'); loadDir(state.path); }
  catch (e) { toast(e.message, 'err'); }
});

$('#btnCut').addEventListener('click', () => setClipboard(true));
$('#btnCopy').addEventListener('click', () => setClipboard(false));
function setClipboard(cut) {
  if (!state.selected.size) return toast('Select something first');
  state.clipboard = { paths: selPaths(), cut };
  $('#btnPaste').disabled = false;
  toast(`${state.clipboard.paths.length} item(s) ${cut ? 'cut' : 'copied'}`, 'ok');
  renderEntries();
}

$('#btnPaste').addEventListener('click', doPaste);
async function doPaste() {
  if (!state.clipboard) return;
  const { paths, cut } = state.clipboard;
  try {
    await api.post(cut ? '/api/fs/move' : '/api/fs/copy', { paths, dest: state.path });
    if (cut) { state.clipboard = null; $('#btnPaste').disabled = true; }
    toast('Pasted', 'ok');
    loadDir(state.path);
  } catch (e) { toast(e.message, 'err'); }
}

$('#btnRename').addEventListener('click', doRename);
async function doRename() {
  if (state.selected.size !== 1) return toast('Select exactly one item');
  const p = selPaths()[0];
  const cur = p.split('/').pop();
  const name = await modal({ title: 'Rename', value: cur });
  if (!name || name === cur) return;
  try { await api.post('/api/fs/rename', { path: p, newName: name }); toast('Renamed', 'ok'); loadDir(state.path); }
  catch (e) { toast(e.message, 'err'); }
}

$('#btnDelete').addEventListener('click', doDelete);
async function doDelete() {
  if (!state.selected.size) return toast('Select something first');
  const ok = await modal({ title: `Delete ${state.selected.size} item(s)? Type YES to confirm`, value: '' });
  if (ok !== 'YES') return toast('Cancelled (type YES in capitals to delete)');
  try { await api.post('/api/fs/delete', { paths: selPaths() }); toast('Deleted', 'ok'); loadDir(state.path); }
  catch (e) { toast(e.message, 'err'); }
}

$('#btnDownload').addEventListener('click', () => {
  if (!state.selected.size) return toast('Select something first');
  for (const p of selPaths()) {
    const entry = state.entries.find(e => e.path === p);
    const url = apiUrl(entry?.isDir ? '/api/fs/zip?path=' : '/api/fs/download?path=');
    downloadWithSpeed(url + encodeURIComponent(p), entry?.isDir ? p.split('/').pop() + '.zip' : p.split('/').pop(), entry?.isDir ? 0 : entry?.size || 0);
  }
});

/* Streamed download with a live speed popup; falls back to plain link on failure */
async function downloadWithSpeed(url, name, expectedBytes) {
  const t = document.createElement('div');
  t.className = 'toast transfer';
  t.innerHTML = `<div class="transfer-title">Downloading ${esc(name)}${expectedBytes ? ' · ' + fmtSize(expectedBytes) : ''}</div>
    <progress max="100" value="0"></progress>
    <div class="transfer-stats"><span class="speed">—</span><span class="pct">0%</span></div>`;
  $('#toasts').appendChild(t);
  const started = Date.now();
  try {
    const resp = await netFetch(url);
    if (!resp.ok) throw new Error('HTTP ' + resp.status);
    const total = +resp.headers.get('Content-Length') || expectedBytes || 0;
    const reader = resp.body.getReader();
    const chunks = [];
    let received = 0, lastReceived = 0, lastTime = started, speed = 0;
    for (;;) {
      const { done, value } = await reader.read();
      if (done) break;
      chunks.push(value);
      received += value.length;
      const now = Date.now();
      if (now - lastTime >= 400) {
        speed = (received - lastReceived) / ((now - lastTime) / 1000);
        lastReceived = received; lastTime = now;
        t.querySelector('.speed').textContent = fmtSpeed(speed);
        if (total) {
          t.querySelector('progress').value = received / total * 100;
          t.querySelector('.pct').textContent = Math.round(received / total * 100) + '%';
        } else t.querySelector('.pct').textContent = fmtSize(received);
      }
    }
    const blob = new Blob(chunks);
    const a = document.createElement('a');
    a.href = URL.createObjectURL(blob);
    a.download = name;
    document.body.appendChild(a); a.click(); a.remove();
    setTimeout(() => URL.revokeObjectURL(a.href), 30000);
    const secs = Math.max(0.1, (Date.now() - started) / 1000);
    toast(`Downloaded ${esc(name)} — ${fmtSize(received)} @ ${fmtSpeed(received / secs)}`, 'ok');
  } catch {
    // huge files or stream failure: hand off to the browser's own downloader
    const a = document.createElement('a');
    a.href = url; a.download = '';
    document.body.appendChild(a); a.click(); a.remove();
  } finally { t.remove(); }
}

/* ============================ upload (folders, multi, live speed) ============================ */
const fmtSpeed = bps => bps >= 1048576 ? (bps / 1048576).toFixed(1) + ' MB/s' : (bps / 1024).toFixed(0) + ' KB/s';

function uploadFiles(files, dirPath) {
  if (!files.length) return;
  const fd = new FormData();
  let totalBytes = 0;
  for (const f of files) {
    // relativePath preserves folder structure (webkitdirectory / drag & drop folders)
    fd.append('files', f, f.relativePath || f.webkitRelativePath || f.name);
    totalBytes += f.size;
  }
  const xhr = new XMLHttpRequest();
  xhr.withCredentials = true;
  xhr.open('POST', apiUrl('/api/fs/upload?path=' + encodeURIComponent(dirPath)));
  if (DEVICE_TOKEN) xhr.setRequestHeader('Authorization', 'Bearer ' + DEVICE_TOKEN);
  const t = document.createElement('div');
  t.className = 'toast transfer';
  t.innerHTML = `<div class="transfer-title">Uploading ${files.length} file(s) · ${fmtSize(totalBytes)}</div>
    <progress max="100" value="0"></progress>
    <div class="transfer-stats"><span class="speed">—</span><span class="pct">0%</span></div>`;
  $('#toasts').appendChild(t);
  const started = Date.now();
  let lastLoaded = 0, lastTime = started, speed = 0;
  xhr.upload.onprogress = ev => {
    if (!ev.lengthComputable) return;
    const now = Date.now();
    if (now - lastTime >= 400) {
      speed = (ev.loaded - lastLoaded) / ((now - lastTime) / 1000);
      lastLoaded = ev.loaded; lastTime = now;
    }
    t.querySelector('progress').value = ev.loaded / ev.total * 100;
    t.querySelector('.pct').textContent = Math.round(ev.loaded / ev.total * 100) + '%';
    t.querySelector('.speed').textContent = fmtSpeed(speed || ev.loaded / ((now - started) / 1000));
  };
  xhr.onload = () => {
    t.remove();
    if (xhr.status === 200) {
      const secs = Math.max(0.1, (Date.now() - started) / 1000);
      toast(`Upload complete — ${fmtSize(totalBytes)} @ ${fmtSpeed(totalBytes / secs)}`, 'ok');
      if (state.view === 'files') loadDir(state.path);
      if (state.view === 'paste') loadPaste();
    }
    else toast('Upload failed: ' + xhr.statusText, 'err');
  };
  xhr.onerror = () => { t.remove(); toast('Upload failed', 'err'); };
  xhr.send(fd);
}

/* Recursively expand dropped folders via the FileSystem entries API */
async function filesFromDataTransfer(dt) {
  const entries = [...dt.items]
    .filter(i => i.kind === 'file')
    .map(i => i.webkitGetAsEntry?.())
    .filter(Boolean);
  if (!entries.length || !entries.some(e => e.isDirectory)) return [...dt.files];

  const out = [];
  async function walk(entry, prefix) {
    if (entry.isFile) {
      const file = await new Promise((res, rej) => entry.file(res, rej));
      file.relativePath = prefix + file.name;
      out.push(file);
    } else if (entry.isDirectory) {
      const reader = entry.createReader();
      for (;;) {
        const batch = await new Promise((res, rej) => reader.readEntries(res, rej));
        if (!batch.length) break;
        for (const child of batch) await walk(child, prefix + entry.name + '/');
      }
    }
  }
  for (const entry of entries) await walk(entry, '');
  return out;
}

/* drag & drop anywhere */
let dragDepth = 0;
document.addEventListener('dragenter', e => { e.preventDefault(); if (++dragDepth === 1) $('#dropHint').classList.add('show'); });
document.addEventListener('dragleave', e => { e.preventDefault(); if (--dragDepth === 0) $('#dropHint').classList.remove('show'); });
document.addEventListener('dragover', e => e.preventDefault());
document.addEventListener('drop', async e => {
  e.preventDefault(); dragDepth = 0; $('#dropHint').classList.remove('show');
  const files = await filesFromDataTransfer(e.dataTransfer);
  if (!files.length) return;
  if (state.view === 'paste') sendPasteFiles(files);
  else uploadFiles(files, state.path);
});

/* ============================ context menu ============================ */
function onEntryContext(e, ev) {
  if (!state.selected.has(e.path)) { state.selected.clear(); state.selected.add(e.path); renderSelection(); }
  const m = $('#ctxMenu');
  const single = state.selected.size === 1;
  m.innerHTML = `
    ${single && !e.isDir ? `<button data-act="open">${icon('eye')}Preview</button>` : ''}
    ${single && e.isDir ? `<button data-act="openDir">${icon('open')}Open</button>` : ''}
    <button data-act="download">${icon('download')}Download${e.isDir ? ' as ZIP' : ''}</button>
    <hr>
    <button data-act="cut">${icon('cut')}Cut</button>
    <button data-act="copy">${icon('copy')}Copy</button>
    ${single ? `<button data-act="rename">${icon('rename')}Rename</button>` : ''}
    <button data-act="delete">${icon('del')}Delete</button>
    <hr>
    <button data-act="copyLink">${icon('link')}Copy direct link</button>
    <button data-act="copyIonity">${icon('drive')}Copy Ionity link</button>`;
  m.hidden = false;
  const { innerWidth: w, innerHeight: h } = window;
  m.style.left = Math.min(ev.clientX, w - m.offsetWidth - 8) + 'px';
  m.style.top = Math.min(ev.clientY, h - m.offsetHeight - 8) + 'px';
  m.querySelectorAll('button').forEach(b => b.addEventListener('click', () => { m.hidden = true; ctxAction(b.dataset.act, e); }));
}
document.addEventListener('click', () => $('#ctxMenu').hidden = true);

function ctxAction(act, e) {
  switch (act) {
    case 'open': showPreview(e); break;
    case 'openDir': loadDir(e.path); break;
    case 'download': $('#btnDownload').click(); break;
    case 'cut': setClipboard(true); break;
    case 'copy': setClipboard(false); break;
    case 'rename': doRename(); break;
    case 'delete': doDelete(); break;
    case 'copyLink': {
      const url = (API_ORIGIN || location.origin) + '/api/fs/download?path=' + encodeURIComponent(e.path);
      navigator.clipboard.writeText(url).then(() => toast('Link copied', 'ok'), () => toast(url));
      break;
    }
    case 'copyIonity': {
      // ionity://Shared/Photos — opens on any device with the app or PWA installed
      const url = 'ionity://' + e.path.split('/').map(encodeURIComponent).join('/');
      navigator.clipboard.writeText(url).then(() => toast('Ionity link copied — works on devices with the app installed', 'ok'), () => toast(url));
      break;
    }
  }
}

/* ============================ keyboard shortcuts ============================ */
document.addEventListener('keydown', e => {
  if (state.view !== 'files' || !$('#modal').hidden || !$('#preview').hidden) {
    if (e.key === 'Escape' && !$('#preview').hidden) $('#previewClose').click();
    return;
  }
  const tag = document.activeElement?.tagName;
  if (tag === 'INPUT' || tag === 'TEXTAREA') return;
  if (e.ctrlKey && e.key === 'c') { setClipboard(false); e.preventDefault(); }
  else if (e.ctrlKey && e.key === 'x') { setClipboard(true); e.preventDefault(); }
  else if (e.ctrlKey && e.key === 'v') { doPaste(); e.preventDefault(); }
  else if (e.ctrlKey && e.key === 'a') { state.entries.forEach(x => state.selected.add(x.path)); renderSelection(); e.preventDefault(); }
  else if (e.key === 'F2') { doRename(); e.preventDefault(); }
  else if (e.key === 'Delete') { doDelete(); e.preventDefault(); }
  else if (e.key === 'F5') { loadDir(state.path); e.preventDefault(); }
  else if (e.key === 'Backspace' && state.path) { loadDir(state.path.split('/').slice(0, -1).join('/')); e.preventDefault(); }
  else if (e.key === 'Enter' && state.selected.size === 1) {
    const entry = state.entries.find(x => x.path === selPaths()[0]);
    if (entry) openEntry(entry);
  }
});

/* ============================ search ============================ */
async function doSearch() {
  const q = $('#searchBox').value.trim();
  if (!q) return;
  switchView('files');
  try {
    const data = await api.get(`/api/fs/search?q=${encodeURIComponent(q)}&path=${encodeURIComponent(state.path)}&content=true`);
    state.searchMode = true;
    state.entries = data.hits.map(h => ({ name: h.name, path: h.path, isDir: h.isDir, size: h.size, modified: h.modified, kind: h.kind, snippet: h.snippet }));
    state.selected.clear();
    renderCrumbs();
    renderEntries();
    toast(`${data.hits.length} result(s)`, 'ok');
  } catch (e) { toast(e.message, 'err'); }
}
$('#searchBtn').addEventListener('click', doSearch);
$('#searchBox').addEventListener('keydown', e => { if (e.key === 'Enter') doSearch(); });

/* ============================ PasteZone ============================ */
async function loadPaste() {
  try {
    const data = await api.get('/api/paste/');
    renderPaste(data.items);
  } catch (e) { toast(e.message, 'err'); }
}

function kindOfName(name) {
  const ext = name.slice(name.lastIndexOf('.')).toLowerCase();
  if ('.png.jpg.jpeg.gif.webp.bmp.svg'.includes(ext)) return 'image';
  if ('.mp4.mkv.webm.mov'.includes(ext)) return 'video';
  if ('.mp3.wav.flac.ogg'.includes(ext)) return 'audio';
  if (ext === '.pdf') return 'pdf';
  return 'file';
}

function renderPaste(items) {
  const box = $('#pasteItems');
  box.innerHTML = items.length ? '' : '<p class="muted" style="text-align:center">Nothing here yet — paste something from any device.</p>';
  for (const it of items) {
    const div = document.createElement('div');
    div.className = 'paste-item';
    const ic = it.type === 'text' ? icon('note') : icon(it.fileName ? kindOfName(it.fileName) : 'file');
    const body = it.type === 'text'
      ? `<pre class="ptext">${esc(it.text || '')}</pre>`
      : `<div><a href="${apiUrl('/api/fs/download?path=' + encodeURIComponent(it.filePath))}" download>${esc(it.fileName || 'file')}</a> <span class="muted small">(${fmtSize(it.size)})</span></div>`;
    div.innerHTML = `<span class="picon">${ic}</span>
      <div class="pbody">${body}<div class="pmeta">from ${esc(it.device)} · ${fmtDate(it.at)}</div></div>
      <div class="pacts">
        ${it.type === 'text' ? `<button class="tbtn" data-a="copy" title="Copy text">${icon('copy')}</button>` : `<a class="tbtn" title="Download" href="${apiUrl('/api/fs/download?path=' + encodeURIComponent(it.filePath))}" download>${icon('download')}</a>`}
        <button class="tbtn danger" data-a="del" title="Remove">${icon('del')}</button>
      </div>`;
    div.querySelector('[data-a="copy"]')?.addEventListener('click', () =>
      navigator.clipboard.writeText(it.text || '').then(() => toast('Copied to clipboard', 'ok')));
    div.querySelector('[data-a="del"]').addEventListener('click', async () => {
      try { await api.del('/api/paste/' + it.id); } catch (e) { toast(e.message, 'err'); }
    });
    box.appendChild(div);
  }
}

$('#pasteSendText').addEventListener('click', async () => {
  const text = $('#pasteText').value.trim();
  if (!text) return;
  try { await api.post('/api/paste/text', { text }); $('#pasteText').value = ''; }
  catch (e) { toast(e.message, 'err'); }
});
$('#pasteSendFile').addEventListener('click', () => $('#pastePicker').click());
$('#pastePicker').addEventListener('change', e => { sendPasteFiles([...e.target.files]); e.target.value = ''; });

function sendPasteFiles(files) {
  if (!files.length) return;
  const fd = new FormData();
  for (const f of files) fd.append('files', f, f.name || 'pasted-' + Date.now());
  netFetch('/api/paste/file', { method: 'POST', body: fd })
    .then(r => r.ok ? toast('Shared to PasteZone', 'ok') : toast('Failed', 'err'))
    .catch(() => toast('Failed', 'err'));
}

document.addEventListener('paste', e => {
  if (state.view !== 'paste') return;
  if (document.activeElement === $('#pasteText')) return;
  const files = [...(e.clipboardData?.files || [])];
  if (files.length) { sendPasteFiles(files); e.preventDefault(); return; }
  const text = e.clipboardData?.getData('text');
  if (text) { api.post('/api/paste/text', { text }).catch(er => toast(er.message, 'err')); e.preventDefault(); }
});

/* ============================ AI panel ============================ */
async function refreshAiStatus() {
  try {
    const s = await api.get('/api/ai/status');
    $('#aiLlmStatus').innerHTML = s.llm
      ? `Connected to <span class="mono">${esc(s.endpoint)}</span> (model: ${esc(s.model || '?')})`
      : 'No LLM configured — duplicate finder, tags & insights work offline. For chat, set <span class="mono">AiEndpoint</span> in ionity.config.json (e.g. Ollama at http://localhost:11434).';
  } catch { }
}

$('#aiDupBtn').addEventListener('click', async () => {
  const out = $('#aiDupOut'); out.textContent = 'Scanning…';
  try {
    const d = await api.get('/api/ai/duplicates?path=' + encodeURIComponent(state.path));
    if (!d.groups.length) { out.textContent = 'No duplicates found.'; return; }
    out.innerHTML = d.groups.map(g =>
      `<div class="card" style="margin:6px 0"><b>${fmtSize(g.size)}</b> × ${g.paths.length} copies <span class="muted small">(${fmtSize(g.size * (g.paths.length - 1))} wasted)</span><br>` +
      g.paths.map(p => `<span class="mono small">${esc(p)}</span>`).join('<br>') + '</div>').join('');
  } catch (e) { out.textContent = e.message; }
});

$('#aiTagBtn').addEventListener('click', async () => {
  const out = $('#aiTagOut'); out.textContent = 'Tagging…';
  try {
    const d = await api.get('/api/ai/tags?path=' + encodeURIComponent(state.path));
    const interesting = d.tags.filter(t => t.tags.length > 1).slice(0, 80);
    out.innerHTML = interesting.length
      ? '<table>' + interesting.map(t => `<tr><td class="mono small">${esc(t.path)}</td><td>${t.tags.map(x => `<span class="tag">${esc(x)}</span>`).join('')}</td></tr>`).join('') + '</table>'
      : 'Nothing notable to tag here.';
  } catch (e) { out.textContent = e.message; }
});

$('#aiInsightBtn').addEventListener('click', async () => {
  const out = $('#aiInsightOut'); out.textContent = 'Analyzing…';
  try {
    const d = await api.get('/api/ai/insights');
    out.innerHTML =
      `<b>${d.totalFiles}</b> files · <b>${fmtSize(d.totalBytes)}</b><br><br>` +
      '<b>By type</b><table>' + d.byKind.map(k => `<tr><td>${esc(k.kind)}</td><td>${k.count}</td><td>${fmtSize(k.bytes)}</td></tr>`).join('') + '</table><br>' +
      '<b>Largest</b><table>' + d.largest.map(l => `<tr><td class="mono small">${esc(l.path)}</td><td>${fmtSize(l.bytes)}</td></tr>`).join('') + '</table>' +
      (d.stale.length ? '<br><b>Stale (1yr+)</b><table>' + d.stale.map(l => `<tr><td class="mono small">${esc(l.path)}</td><td>${fmtSize(l.bytes)}</td></tr>`).join('') + '</table>' : '');
  } catch (e) { out.textContent = e.message; }
});

$('#aiSecretBtn').addEventListener('click', async () => {
  const out = $('#aiSecretOut'); out.textContent = 'Scanning…';
  try {
    const d = await api.get('/api/ai/scan-secrets?path=' + encodeURIComponent(state.path));
    if (!d.findings.length) { out.innerHTML = '<span style="color:var(--good)">No exposed secrets or PII found.</span>'; return; }
    out.innerHTML = d.findings.map(f => {
      const col = f.severity === 'high' ? 'var(--bad)' : f.severity === 'medium' ? 'var(--warn,#e0a000)' : 'var(--muted)';
      const hits = Object.entries(f.hits).map(([k, v]) => `<span class="tag">${esc(k)}×${v}</span>`).join('');
      return `<div class="card" style="margin:6px 0;border-left:3px solid ${col}"><b style="color:${col}">${esc(f.severity.toUpperCase())}</b> <span class="mono small">${esc(f.path)}</span><br>${hits}</div>`;
    }).join('');
  } catch (e) { out.textContent = e.message; }
});

$('#aiOrganizeBtn').addEventListener('click', async () => {
  const out = $('#aiOrganizeOut'); out.textContent = 'Planning…';
  try {
    const d = await api.get('/api/ai/organize/plan?path=' + encodeURIComponent(state.path));
    if (!d.plan.length) { out.textContent = 'Nothing to reorganize here.'; $('#aiOrganizeApplyBtn').hidden = true; return; }
    out.innerHTML = `<b>${d.plan.length}</b> file(s) will move:<table>` +
      d.plan.slice(0, 200).map(p => `<tr><td class="mono small">${esc(p.from)}</td><td>→</td><td class="mono small">${esc(p.to)}</td></tr>`).join('') + '</table>';
    $('#aiOrganizeApplyBtn').hidden = false;
  } catch (e) { out.textContent = e.message; }
});
$('#aiOrganizeApplyBtn').addEventListener('click', async () => {
  const out = $('#aiOrganizeOut');
  try {
    const d = await api.post('/api/ai/organize/apply', { path: state.path });
    toast(`Organized — moved ${d.moved} file(s)`, 'ok');
    $('#aiOrganizeApplyBtn').hidden = true;
    out.textContent = `Moved ${d.moved} file(s) into type folders.`;
    if (state.view === 'files') loadDir(state.path);
  } catch (e) { toast(e.message, 'err'); }
});

$('#aiSummBtn').addEventListener('click', summarizeDoc);
$('#aiSummPath').addEventListener('keydown', e => { if (e.key === 'Enter') summarizeDoc(); });
async function summarizeDoc() {
  const p = $('#aiSummPath').value.trim();
  const out = $('#aiSummOut');
  if (!p) { out.textContent = 'Enter a file path, e.g. Shared/notes.md'; return; }
  out.innerHTML = '<div class="ai-answer">Summarizing…</div>';
  try {
    const d = await api.get('/api/ai/summarize?path=' + encodeURIComponent(p));
    out.innerHTML = `<div class="ai-answer">${esc(d.summary || d.note || 'Nothing to summarize.')}</div>`;
  } catch (e) { out.innerHTML = `<div class="ai-answer">${esc(e.message)}</div>`; }
}

$('#aiAskBtn').addEventListener('click', askAi);
$('#aiQuestion').addEventListener('keydown', e => { if (e.key === 'Enter') askAi(); });
async function askAi() {
  const q = $('#aiQuestion').value.trim();
  if (!q) return;
  const out = $('#aiAskOut');
  out.innerHTML = '<div class="ai-answer">Thinking…</div>';
  try {
    const d = await api.post('/api/ai/ask', { question: q, path: state.path });
    out.innerHTML = `<div class="ai-answer">${esc(d.answer)}</div>`;
  } catch (e) { out.innerHTML = `<div class="ai-answer">${esc(e.message)}</div>`; }
}

/* ============================ SYNC (browser folder <-> drive, delta) ============================ */
function loadSyncView() {
  const info = state.sysInfo;
  const host = location.host;
  $('#davUrl').textContent = (API_ORIGIN || location.origin) + '/dav';
  $('#davWin').textContent = `\\\\${location.hostname}@SSL${location.port && location.port !== '443' ? '@' + location.port : ''}\\dav  or  ${location.origin}/dav`;
  $('#davLinux').textContent = `davs://${host}/dav`;
  if (info?.replica) $('#replicaInfo').innerHTML = `Replica mirroring is <b style="color:var(--good)">active</b> → <span class="mono">${esc(info.replica)}</span>. Every change copies to the second disk; a self-heal pass runs every 15 min.`;
  if (!('showDirectoryPicker' in window)) {
    $('#syncPickBtn').disabled = true;
    $('#syncFolderName').textContent = 'Folder sync needs Chrome/Edge (File System Access API). WebDAV mounting works everywhere.';
  }
}

/* ============================ encrypted vault ============================ */
async function loadVault() {
    try {
      const status = await api.get('/api/vault/status');
      $('#vaultLocked').hidden = status.unlocked;
      $('#vaultOpen').hidden = !status.unlocked;
      $('#vaultUnlockBtn').textContent = status.configured ? 'Unlock Vault' : 'Configure Vault';
      applyIcons($('#view-vault'));
      try { const loc = await api.get('/api/vault/location'); $('#vaultLocation').textContent = loc.location; } catch { }
      if (status.unlocked) await loadVaultFiles();
    } catch (e) { toast(e.message, 'err'); }
  }

  $('#vaultMoveBtn').addEventListener('click', async () => {
    const path = $('#vaultLocationInput').value.trim();
    if (!path) { toast('Enter a full folder path', 'err'); return; }
    try {
      const d = await api.post('/api/vault/location', { path });
      $('#vaultLocation').textContent = d.location;
      $('#vaultLocationInput').value = '';
      toast('Vault store moved', 'ok');
    } catch (e) { toast(e.message, 'err'); }
  });

  $('#vaultImportBtn').addEventListener('click', async () => {
    const path = prompt('Drive file to MOVE into the Vault (relative path, e.g. Shared/secret.pdf):');
    if (!path) return;
    const del = confirm('Delete the original plaintext file after encrypting it into the Vault?\n\nOK = move (delete original)   ·   Cancel = copy (keep original)');
    try {
      await api.post('/api/vault/import', { path: path.trim(), move: del });
      toast(del ? 'Moved into Vault' : 'Copied into Vault', 'ok');
      loadVaultFiles();
      if (del && state.view === 'files') loadDir(state.path);
    } catch (e) { toast(e.message, 'err'); }
  });

  $('#vaultUnlockBtn').addEventListener('click', async () => {
    const passphrase = $('#vaultPassphrase').value;
    if (!passphrase) return;
    try {
      const status = await api.get('/api/vault/status');
      await api.post(status.configured ? '/api/vault/unlock' : '/api/vault/configure', { passphrase });
      $('#vaultPassphrase').value = '';
      toast('Vault unlocked', 'ok');
      loadVault();
    } catch (e) { toast(e.message, 'err'); }
  });
  $('#vaultLockBtn').addEventListener('click', async () => {
    await api.post('/api/vault/lock', {});
    loadVault();
  });
  $('#vaultUploadBtn').addEventListener('click', () => $('#vaultPicker').click());
  $('#vaultPicker').addEventListener('change', async e => {
    const files = [...e.target.files];
    e.target.value = '';
    if (!files.length) return;
    const fd = new FormData();
    files.forEach(file => fd.append('files', file, file.name));
    try {
      const response = await netFetch('/api/vault/upload', { method: 'POST', body: fd });
      if (!response.ok) throw await err(response);
      toast('Encrypted into Vault', 'ok');
      loadVaultFiles();
    } catch (e2) { toast(e2.message, 'err'); }
  });

  async function loadVaultFiles() {
    const data = await api.get('/api/vault/list');
    const box = $('#vaultFiles');
    box.innerHTML = data.entries.length ? '' : '<p class="muted">Vault is empty.</p>';
    for (const entry of data.entries) {
      const row = document.createElement('div');
      row.className = 'vault-entry';
      row.innerHTML = `${icon('shield')}<span class="name">${esc(entry.name)}</span><span class="mono small muted">${fmtSize(entry.encryptedBytes)}</span>
        <a class="tbtn" href="${apiUrl('/api/vault/download?name=' + encodeURIComponent(entry.name))}" download="${esc(entry.name)}">${icon('download')}Decrypt & download</a>
        <button class="tbtn export">${icon('folderShared')}Move to Drive</button>
        <button class="tbtn danger">${icon('del')}</button>`;
      row.querySelector('.export').addEventListener('click', async () => {
        const dest = prompt('Destination Drive folder for the decrypted file:', 'Shared') || 'Shared';
        const remove = confirm('Remove the encrypted copy from the Vault after exporting?\n\nOK = move out   ·   Cancel = keep in Vault too');
        try {
          await api.post('/api/vault/export', { name: entry.name, dest: dest.trim(), move: remove });
          toast('Exported to Drive', 'ok');
          loadVaultFiles();
        } catch (e) { toast(e.message, 'err'); }
      });
      row.querySelector('.danger').addEventListener('click', async () => {
        await api.del('/api/vault/' + encodeURIComponent(entry.name));
        loadVaultFiles();
      });
      box.appendChild(row);
    }
  }

$('#syncPickBtn').addEventListener('click', async () => {
  try {
    state.syncDir = await window.showDirectoryPicker({ mode: 'readwrite' });
    $('#syncFolderName').textContent = '→ ' + state.syncDir.name;
    $('#syncRunBtn').disabled = false;
  } catch { /* user cancelled */ }
});

async function* walkLocal(dirHandle, prefix = '') {
  for await (const [name, handle] of dirHandle.entries()) {
    const p = prefix ? prefix + '/' + name : name;
    if (handle.kind === 'file') yield { path: p, handle };
    else yield* walkLocal(handle, p);
  }
}

async function ensureLocalDir(root, relDir) {
  let dir = root;
  if (!relDir) return dir;
  for (const part of relDir.split('/')) dir = await dir.getDirectoryHandle(part, { create: true });
  return dir;
}

$('#syncRunBtn').addEventListener('click', async () => {
  if (!state.syncDir) return;
  const remoteBase = 'Shared';
  const up = $('#syncUp').checked, down = $('#syncDown').checked;
  const log = $('#syncLog');
  log.hidden = false; log.innerHTML = '';
  const line = (cls, msg) => { log.insertAdjacentHTML('beforeend', `<div class="${cls}">${esc(msg)}</div>`); log.scrollTop = log.scrollHeight; };
  const btn = $('#syncRunBtn');
  btn.disabled = true;
  let nUp = 0, nDown = 0, nSame = 0;

  try {
    line('same', 'Building manifests…');
    const remote = await api.get('/api/sync/manifest?path=' + encodeURIComponent(remoteBase));
    const remoteMap = new Map(remote.files.map(f => [f.path.slice(remoteBase.length + 1), f]));

    const localMap = new Map();
    for await (const f of walkLocal(state.syncDir)) {
      const file = await f.handle.getFile();
      localMap.set(f.path, { handle: f.handle, size: file.size, mtime: file.lastModified, file });
    }
    line('same', `local: ${localMap.size} files · drive/${remoteBase}: ${remoteMap.size} files`);

    if (up) {
      for (const [p, loc] of localMap) {
        const rem = remoteMap.get(p);
        const unchanged = rem && rem.size === loc.size && Math.abs(rem.mtime - loc.mtime) < 2000;
        const localNewer = rem && loc.mtime > rem.mtime + 2000;
        if (unchanged || (rem && !localNewer)) { nSame++; continue; }
        const dir = p.includes('/') ? remoteBase + '/' + p.slice(0, p.lastIndexOf('/')) : remoteBase;
        const fd = new FormData();
        fd.append('files', loc.file, p.split('/').pop());
        const r = await netFetch('/api/fs/upload?overwrite=true&mtime=' + loc.mtime + '&path=' + encodeURIComponent(dir), { method: 'POST', body: fd });
        if (r.ok) { nUp++; line('up', '⇡ ' + p); } else line('same', '! failed ' + p);
      }
    }

    if (down) {
      for (const [p, rem] of remoteMap) {
        const loc = localMap.get(p);
        if (loc && (loc.size === rem.size && Math.abs(loc.mtime - rem.mtime) < 2000)) { nSame++; continue; }
        if (loc && loc.mtime >= rem.mtime) { nSame++; continue; }
        const dirRel = p.includes('/') ? p.slice(0, p.lastIndexOf('/')) : '';
        const dirHandle = await ensureLocalDir(state.syncDir, dirRel);
        const fh = await dirHandle.getFileHandle(p.split('/').pop(), { create: true });
        const resp = await netFetch('/api/fs/download?path=' + encodeURIComponent(remoteBase + '/' + p));
        if (!resp.ok) { line('same', '! failed ' + p); continue; }
        const w = await fh.createWritable();
        await resp.body.pipeTo(w);
        nDown++; line('down', '⇣ ' + p);
      }
    }

    line('same', 'Done.');
    $('#syncSummary').textContent = `⇡ ${nUp} uploaded · ⇣ ${nDown} downloaded · ${nSame} unchanged`;
    toast('Sync complete', 'ok');
  } catch (e) {
    line('same', 'Error: ' + e.message);
    toast('Sync failed: ' + e.message, 'err');
  } finally {
    btn.disabled = false;
  }
});

/* ============================ setup view ============================ */
async function loadSetup() {
  const info = state.sysInfo || await api.get('/api/system/info');
  state.sysInfo = info;
  $('#domainLabel').textContent = info.domain;
  const httpsUrl = h => info.httpsPort === 443 ? `https://${h}` : `https://${h}:${info.httpsPort}`;
  const httpUrl = h => info.httpPort === 80 ? `http://${h}` : `http://${h}:${info.httpPort}`;
  const addrs = [httpsUrl(info.domain) + '  (friendly — needs hosts entry)', httpsUrl(info.mdns) + '  (automatic on most devices)']
    .concat(info.ips.map(ip => httpsUrl(ip) + (ip === info.primaryIp ? '  (LAN / recommended)' : '  (direct)')));
  $('#addrList').innerHTML = addrs.map(a => {
    const url = a.split('  ')[0];
    return `<div><a href="${esc(url)}" target="_blank" style="color:var(--cyan)">${esc(a)}</a></div>`;
  }).join('');
  const qEl = $('#qrcode');
  qEl.innerHTML = '';
  const primary = info.primaryIp || info.ips[0] || location.hostname;
  const bootstrap = httpUrl(primary) + '/api/system/bootstrap';
  if (window.QRCode) new QRCode(qEl, { text: bootstrap, width: 170, height: 170 });
  qEl.title = bootstrap;
  $$('#view-setup a[href^="/api/"]').forEach(a => a.href = apiUrl(a.getAttribute('href')));
  $('#caDownload').href = isRemotePwa ? apiUrl('/api/system/ca.crt') : httpUrl(primary) + '/api/system/ca.crt';
  $('#caMobileconfig').href = isRemotePwa ? apiUrl('/api/system/ca.mobileconfig') : httpUrl(primary) + '/api/system/ca.mobileconfig';
  const ua = navigator.userAgent;
  $('#certPlatformHint').innerHTML =
    /iPhone|iPad|iPod/.test(ua) ? 'This device: tap <b>1-tap profile</b>, then Settings → Profile Downloaded → Install → General → About → Certificate Trust Settings → enable.'
    : /Android/.test(ua) ? 'This device: download the certificate, then Settings → Security → Install a certificate → CA certificate.'
    : /Windows/.test(ua) ? 'This device: double-click the downloaded file → Install → “Trusted Root Certification Authorities”. Or run the Windows script below — it does certificate + friendly name in one go.'
    : 'This device: copy to /usr/local/share/ca-certificates and run update-ca-certificates — or run the Linux script below.';
  try {
    const cs = await api.get('/api/system/cert/status');
    $('#certAutoStatus').innerHTML =
      `<b style="color:var(--good)">Certificate automation active.</b> Valid ${cs.daysLeft} more days · ` +
      `${cs.coversCurrentNetwork ? 'covers this network' : 'renewing for new network…'} · auto-renews and hot-swaps, no restart.`;
  } catch { /* older host */ }
  $('#windowsSetupDownload').href = isRemotePwa ? apiUrl('/api/system/setup/windows') : httpUrl(primary) + '/api/system/setup/windows';
  $('#linuxSetupDownload').href = isRemotePwa ? apiUrl('/api/system/setup/linux') : httpUrl(primary) + '/api/system/setup/linux';
  $('#oneClickWindowsInstaller').href = isRemotePwa ? apiUrl('/api/system/app/install/windows') : httpUrl(primary) + '/api/system/app/install/windows';
  $('#storagePath').textContent = info.storageRoot;
  $('#openStorageBtn').hidden = !info.isHost && location.hostname !== 'localhost';
  storageUi.isHost = !!info.isHost;
  await refreshStorage();
  $('#networkReadiness').innerHTML = info.firewallReady
    ? `<b style="color:var(--good)">LAN address: ${esc(primary)}</b><br>HTTP bootstrap: ${esc(bootstrap)}`
    : `<b style="color:var(--orange)">Host app is not elevated.</b><br>Run the Windows setup script as Administrator once to open Firewall ports ${info.httpPort}/${info.httpsPort}/5353.`;
  await refreshPinStatus();
  await refreshUpdateStatus();
  refreshPairPanel();
  refreshDeviceList();
}

// ---- Storage location: cloud folder (Google Drive) or local folder ----
const storageUi = { isHost: false, selected: null, status: null, poll: null };

async function refreshStorage() {
  let st;
  try { st = await api.get('/api/system/storage'); } catch { return; }
  storageUi.status = st;
  if (!storageUi.selected) storageUi.selected = st.mode;
  $('#storagePath').textContent = st.active;
  $('#storageOptCloud').classList.toggle('active', st.mode === 'GoogleDrive');
  $('#storageOptLocal').classList.toggle('active', st.mode === 'Local');
  $('#storageOptCloud').classList.toggle('selected', storageUi.selected === 'GoogleDrive');
  $('#storageOptLocal').classList.toggle('selected', storageUi.selected === 'Local');
  $('#storageCloudPanel').hidden = storageUi.selected !== 'GoogleDrive';
  $('#storageLocalPanel').hidden = storageUi.selected !== 'Local';
  const folderInput = $('#storageFolderInput'), localInput = $('#storageLocalInput');
  if (document.activeElement !== folderInput && !folderInput.dataset.edited) folderInput.value = st.cloud.url;
  if (document.activeElement !== localInput && !localInput.dataset.edited) localInput.value = st.local.path;
  const c = st.cloud;
  $('#storageGoogleStatus').innerHTML =
    c.signedIn ? `<b style="color:var(--good)">Signed in</b> · ${esc(c.account)}`
    : c.loginInProgress ? '<b style="color:var(--orange)">Waiting for Google sign-in in the browser…</b>'
    : c.clientConfigured ? 'Not signed in yet — click <b>Sign in to Google</b> and use the account that owns or can edit the folder.'
    : 'Step 1: upload the Google OAuth client file (Google Cloud → Credentials → OAuth client ID → <i>Desktop app</i> → Download JSON). Step 2: sign in.';
  if (c.loginMessage && !c.signedIn) $('#storageGoogleStatus').innerHTML += `<br><span class="muted">${esc(c.loginMessage)}</span>`;
  const host = storageUi.isHost || location.hostname === 'localhost' || location.hostname === '127.0.0.1';
  $('#storageHostNote').hidden = host;
  for (const id of ['#storageClientBtn', '#storageLoginBtn', '#storageUseCloudBtn', '#storageUseLocalBtn', '#storageFolderInput', '#storageLocalInput'])
    $(id).toggleAttribute('disabled', !host);
  $('#storageClientFile').disabled = !host;
  $('#storageLoginBtn').hidden = c.signedIn && !c.loginInProgress;
  $('#storageUseCloudBtn').disabled = !host || !c.signedIn;
  if (c.loginInProgress && !storageUi.poll) storageUi.poll = setInterval(refreshStorage, 2000);
  if (!c.loginInProgress && storageUi.poll) { clearInterval(storageUi.poll); storageUi.poll = null; }
}

for (const opt of ['#storageOptCloud', '#storageOptLocal'])
  $(opt).addEventListener('click', e => { storageUi.selected = e.currentTarget.dataset.mode; refreshStorage(); });
for (const inp of ['#storageFolderInput', '#storageLocalInput'])
  $(inp).addEventListener('input', e => { e.target.dataset.edited = '1'; });

async function switchStorage(body, label) {
  try {
    const st = await api.post('/api/system/storage', body);
    $('#storageFolderInput').dataset.edited = ''; $('#storageLocalInput').dataset.edited = '';
    toast('Now using the ' + (st.note || label), 'ok');
    await refreshStorage(); // every device (this one too) reloads its file list via the storage-changed event
  } catch (e) { toast(e.message || 'Could not switch storage', 'err'); }
}
$('#storageUseCloudBtn').addEventListener('click', () =>
  switchStorage({ mode: 'GoogleDrive', folder: $('#storageFolderInput').value.trim() }, 'cloud folder'));
$('#storageUseLocalBtn').addEventListener('click', () =>
  switchStorage({ mode: 'Local', localPath: $('#storageLocalInput').value.trim() }, 'local folder'));
$('#storageLoginBtn').addEventListener('click', async () => {
  try {
    const r = await api.post('/api/system/storage/google-login', {});
    window.open(r.url, '_blank', 'noopener');
    await refreshStorage();
  } catch (e) { toast(e.message || 'Could not start Google sign-in', 'err'); }
});
$('#storageClientFile').addEventListener('change', async e => {
  const f = e.target.files[0]; if (!f) return;
  const fd = new FormData(); fd.append('file', f);
  try {
    const r = await netFetch('/api/system/storage/google-client', { method: 'POST', body: fd });
    const j = await r.json().catch(() => ({}));
    if (!r.ok) throw new Error(j.error || 'Upload failed');
    toast('Google client saved — now sign in', 'ok');
    await refreshStorage();
  } catch (err) { toast(err.message, 'err'); }
  e.target.value = '';
});

$('#copyStorageBtn').addEventListener('click', () =>
  navigator.clipboard.writeText($('#storagePath').textContent).then(() => toast('Storage path copied', 'ok')));
$('#openStorageBtn').addEventListener('click', async () => {
  try { await api.post('/api/system/open-storage', {}); }
  catch (e) { toast(e.message, 'err'); }
});

async function refreshPinStatus() {
  const status = await api.get('/api/auth/status');
  state.auth = status;
  $('#pinStatus').innerHTML = status.pinRequired
    ? '<b style="color:var(--good)">PIN protection is enabled.</b> Sessions expire after 24 hours; failed attempts are rate-limited.'
    : '<b style="color:var(--orange)">PIN protection is off.</b> Set one on the host device before sharing the address.';
  $('#removePinBtn').disabled = !status.pinRequired;
}
$('#setPinBtn').addEventListener('click', async () => {
  const pin = await modal({ title: 'New connection PIN/passphrase (6+ chars; numeric PIN 8+ digits)', value: '' });
  if (!pin) return;
  const confirm = await modal({ title: 'Confirm connection PIN/passphrase', value: '' });
  if (pin !== confirm) return toast('PINs do not match', 'err');
  try { await api.post('/api/auth/pin', { pin }); toast('Connection PIN enabled', 'ok'); refreshPinStatus(); }
  catch (e) { toast(e.message, 'err'); }
});
$('#removePinBtn').addEventListener('click', async () => {
  const confirmation = await modal({ title: 'Type REMOVE to disable PIN security', value: '' });
  if (confirmation !== 'REMOVE') return;
  try { await api.del('/api/auth/pin'); toast('PIN removed', 'ok'); refreshPinStatus(); }
  catch (e) { toast(e.message, 'err'); }
});

async function refreshUpdateStatus(force = false) {
  const status = force ? await api.post('/api/system/update/check', {}) : await api.get('/api/system/update');
  const message = status.lastError ||
    (status.updateAvailable
      ? `Version ${status.latestVersion} is available (installed: ${status.currentVersion}).`
      : `Installed ${status.currentVersion}${status.latestVersion ? ' · latest ' + status.latestVersion : ''}.`);
  $('#updateStatus').textContent = message;
  $('#installUpdateBtn').disabled = !status.updateAvailable;
}
$('#checkUpdateBtn').addEventListener('click', async () => {
  try { await refreshUpdateStatus(true); } catch (e) { toast(e.message, 'err'); }
});
$('#installUpdateBtn').addEventListener('click', async () => {
  try {
    const result = await api.post('/api/system/update/install', {});
    toast(result.message, 'ok');
  } catch (e) { toast(e.message, 'err'); }
});

/* ============================ Wi-Fi pairing gate (SSH-style) ============================ */
async function pairWithCode(code, name) {
  const { nonce } = await api.get('/api/pair/challenge');
  const proof = hmacSha256Hex(code, nonce);
  const result = await api.post('/api/pair/complete', { nonce, proof, name });
  if (result.token) {
    DEVICE_TOKEN = result.token;
    localStorage.setItem('ionityDeviceToken', DEVICE_TOKEN);
  }
  return result;
}

function deviceLabel() {
  const ua = navigator.userAgent;
  const os = /Android/i.test(ua) ? 'Android' : /iPhone|iPad/i.test(ua) ? 'iOS'
    : /Windows/i.test(ua) ? 'Windows' : /Mac/i.test(ua) ? 'Mac' : /Linux/i.test(ua) ? 'Linux' : 'Device';
  return os + ' · ' + (navigator.platform || 'browser');
}

async function ensurePaired() {
  let status;
  try { status = await api.get('/api/pair/status'); }
  catch { return; } // older host without pairing
  if (!status.required || status.paired) return;

  // Scanned QR carries the current code: pair silently, no typing at all.
  const scanned = new URLSearchParams(location.search).get('pair');
  if (scanned && /^\d{6}$/.test(scanned)) {
    try {
      await pairWithCode(scanned, deviceLabel());
      history.replaceState(null, '', location.pathname + location.hash);
      toast('Device paired — welcome to Ionity Drive', 'ok');
      return;
    } catch { /* code cycled while scanning — fall through to manual entry */ }
  }

  $('#pairGate').hidden = false;
  const boxes = $$('#pairCodeBoxes input');
  boxes.forEach((b, i) => {
    b.addEventListener('input', () => {
      b.value = b.value.replace(/\D/g, '').slice(-1);
      if (b.value && i < boxes.length - 1) boxes[i + 1].focus();
    });
    b.addEventListener('keydown', e => {
      if (e.key === 'Backspace' && !b.value && i > 0) boxes[i - 1].focus();
      if (e.key === 'Enter') $('#pairBtn').click();
    });
    b.addEventListener('paste', e => {
      const digits = (e.clipboardData.getData('text').match(/\d/g) || []).slice(0, 6);
      if (digits.length === 6) { boxes.forEach((x, j) => x.value = digits[j]); e.preventDefault(); boxes[5].focus(); }
    });
  });
  boxes[0].focus();

  await new Promise(resolve => {
    $('#pairBtn').addEventListener('click', async () => {
      const code = boxes.map(b => b.value).join('');
      if (code.length !== 6) return ($('#pairError').textContent = 'Enter all 6 digits.');
      $('#pairError').textContent = '';
      try {
        await pairWithCode(code, deviceLabel());
        $('#pairGate').hidden = true;
        toast('Device paired', 'ok');
        resolve();
      } catch (e) {
        $('#pairError').textContent = e.message;
        boxes.forEach(b => b.value = ''); boxes[0].focus();
      }
    });
  });
}

/* Live cycling code + QR on the host's setup tab */
let pairPanelTimer = null;
async function refreshPairPanel() {
  clearTimeout(pairPanelTimer);
  if (state.view !== 'setup') return;
  try {
    const { code, secondsLeft } = await api.get('/api/pair/code');
    $('#pairCodeLive').textContent = code.slice(0, 3) + ' ' + code.slice(3);
    $('#pairCodeTimer').textContent = secondsLeft + 's';
    $('#pairCodeRing').style.setProperty('--pct', (secondsLeft / 60 * 100).toFixed(1));
    const info = state.sysInfo;
    const host = (info && (info.primaryIp || info.ips[0])) || location.hostname;
    const port = info && info.httpPort !== 80 ? ':' + info.httpPort : '';
    const joinUrl = `http://${host}${port}/?pair=${code}`;
    const qEl = $('#pairQr');
    if (qEl.dataset.code !== code) {
      qEl.dataset.code = code;
      qEl.innerHTML = '';
      if (window.QRCode) new QRCode(qEl, { text: joinUrl, width: 190, height: 190 });
      qEl.title = joinUrl;
      $('#pairJoinUrl').textContent = joinUrl;
    }
    pairPanelTimer = setTimeout(refreshPairPanel, secondsLeft > 3 ? 3000 : 800);
  } catch {
    $('#pairCodeLive').textContent = '· · ·';
    pairPanelTimer = setTimeout(refreshPairPanel, 5000);
  }
}

async function refreshDeviceList() {
  try {
    const devices = await api.get('/api/pair/devices');
    $('#deviceList').innerHTML = devices.length === 0
      ? '<p class="muted small">No devices paired yet — scan the code above from a phone.</p>'
      : devices.map(d =>
          `<div class="device-row"><span data-ic="phone"></span>
             <div><b>${esc(d.name)}</b><br><span class="muted small">${esc(d.lastIp)} · last seen ${fmtDate(d.lastSeen)}</span></div>
             <span class="spacer"></span>
             <button class="tbtn danger" data-revoke="${esc(d.id)}" data-ic="del">Revoke</button>
           </div>`).join('');
    applyIcons($('#deviceList'));
    $$('#deviceList [data-revoke]').forEach(btn => btn.addEventListener('click', async () => {
      try { await api.del('/api/pair/devices/' + btn.dataset.revoke); toast('Device revoked', 'ok'); refreshDeviceList(); }
      catch (e) { toast(e.message, 'err'); }
    }));
  } catch { $('#deviceList').innerHTML = ''; }
}

/* ============================ PWA install (Android prompt / iOS hint) ============================ */
let deferredInstall = null;
const installButtons = ['#installPwaBtn', '#installPwaBtn2'];
function showInstallButtons(show) {
  installButtons.forEach(sel => { const b = $(sel); if (b) b.hidden = !show; });
}
async function runInstall() {
  const isIos = /iPhone|iPad|iPod/.test(navigator.userAgent);
  if (!deferredInstall) {
    if (isIos) { toast('On iPhone/iPad: tap Share → Add to Home Screen', 'ok'); }
    else { toast('Use your browser menu → Install app / Add to Home screen', 'ok'); }
    return;
  }
  deferredInstall.prompt();
  const { outcome } = await deferredInstall.userChoice;
  if (outcome === 'accepted') { toast('App installed', 'ok'); showInstallButtons(false); }
  deferredInstall = null;
}
window.addEventListener('beforeinstallprompt', e => {
  e.preventDefault();
  deferredInstall = e;
  showInstallButtons(true);
  const s = $('#getappState'); if (s) s.textContent = 'Ready to install on this device.';
});
window.addEventListener('appinstalled', () => { showInstallButtons(false); const s = $('#getappState'); if (s) s.textContent = 'Installed ✓'; });
installButtons.forEach(sel => { const b = $(sel); if (b) b.addEventListener('click', runInstall); });
if (/iPhone|iPad|iPod/.test(navigator.userAgent) && !window.navigator.standalone) {
  if ($('#iosInstallHint')) $('#iosInstallHint').hidden = false;
  const s = $('#getappState'); if (s) s.textContent = 'On iPhone/iPad: tap Share → Add to Home Screen.';
}

function loadGetApp() {
  const box = $('#getappQr');
  if (box && !box.dataset.done && window.QRCode) {
    try {
      const url = (API_ORIGIN || location.origin) + '/';
      new QRCode(box, { text: url, width: 168, height: 168, colorDark: '#0b0c10', colorLight: '#ffffff' });
      box.dataset.done = '1';
    } catch { }
  }
}

/* ============================ host logs panel (minimizeable) ============================ */
let logsTimer = null, logsLastId = 0, logsOpen = false;

async function pollLogs() {
  clearTimeout(logsTimer);
  if (!logsOpen) return;
  try {
    const data = await api.get('/api/system/logs?after=' + logsLastId);
    if ($('#logsReport').textContent === '' && data.report.length)
      $('#logsReport').textContent = data.report.join('\n');
    $('#logsPairCode').textContent =
      `PAIRING ${data.pairingCode.slice(0,3)} ${data.pairingCode.slice(3)} · ${data.pairingSecondsLeft}s`;
    if (data.items.length) {
      const stream = $('#logsStream');
      for (const it of data.items) {
        const row = document.createElement('div');
        row.className = 'log-row ' + (it.lvl === 'Warning' ? 'warn' : it.lvl === 'Error' || it.lvl === 'Critical' ? 'err' : '');
        row.textContent = `${new Date(it.t).toLocaleTimeString()} [${it.cat}] ${it.msg}`;
        stream.appendChild(row);
      }
      while (stream.children.length > 400) stream.firstChild.remove();
      stream.scrollTop = stream.scrollHeight;
      logsLastId = data.lastId;
    }
  } catch { /* not paired yet or host old — retry */ }
  logsTimer = setTimeout(pollLogs, 2000);
}

function toggleLogs(open) {
  logsOpen = open ?? !logsOpen;
  $('#logsPanel').hidden = !logsOpen;
  $('#logsDockBtn').classList.toggle('active', logsOpen);
  if (logsOpen) pollLogs(); else clearTimeout(logsTimer);
}
$('#logsDockBtn').addEventListener('click', () => toggleLogs());
$('#logsMinBtn').addEventListener('click', () => toggleLogs(false));

/* ============================ connection PIN gate ============================ */
async function ensureAuthenticated() {
  const status = await api.get('/api/auth/status');
  state.auth = status;
  if (!status.pinRequired || status.authenticated) return;
  $('#loginGate').hidden = false;
  await new Promise(resolve => {
    const submit = async () => {
      $('#loginError').textContent = '';
      try {
        await api.post('/api/auth/login', { pin: $('#loginPin').value });
        $('#loginPin').value = '';
        $('#loginGate').hidden = true;
        $('#loginBtn').removeEventListener('click', submit);
        resolve();
      } catch (e) { $('#loginError').textContent = e.message; }
    };
    $('#loginBtn').addEventListener('click', submit);
    $('#loginPin').addEventListener('keydown', e => { if (e.key === 'Enter') submit(); }, { once: true });
    $('#loginPin').focus();
  });
}

async function ensureServer() {
  if (!isRemotePwa) return;
  const gate = $('#serverGate');
  const input = $('#serverAddress');
  const errorBox = $('#serverError');

  const tryConnect = async () => {
    if (!API_ORIGIN) throw new Error('Enter the secure local server address.');
    const response = await fetch(API_ORIGIN + '/api/pair/status', { credentials: 'include' });
    if (!response.ok) throw new Error(`Local server returned HTTP ${response.status}.`);
  };

  if (API_ORIGIN) {
    try { await tryConnect(); return; }
    catch { /* show connector with the saved address */ }
  }

  gate.hidden = false;
  input.value = API_ORIGIN || 'https://192.168.124.4';
  await new Promise(resolve => {
    const submit = async () => {
      errorBox.textContent = '';
      try {
        API_ORIGIN = input.value.trim().replace(/\/+$/, '');
        if (!/^https?:\/\//.test(API_ORIGIN))
          API_ORIGIN = 'http://' + API_ORIGIN;
        await tryConnect();
        localStorage.setItem('ionityServer', API_ORIGIN);
        gate.hidden = true;
        $('#serverConnectBtn').removeEventListener('click', submit);
        resolve();
      } catch (e) {
        errorBox.textContent = e.message + ' Check the certificate, firewall, and that both devices are on the same Wi-Fi.';
      }
    };
    $('#serverConnectBtn').addEventListener('click', submit);
    input.addEventListener('keydown', e => { if (e.key === 'Enter') submit(); });
  });
}

/* ============================ live updates (SSE) ============================ */
function connectEvents() {
  const es = new EventSource(apiUrl('/api/system/events' + (DEVICE_TOKEN ? '?dt=' + encodeURIComponent(DEVICE_TOKEN) : '')), { withCredentials: true });
  es.onopen = () => $('#connBadge').classList.remove('off');
  es.onerror = () => $('#connBadge').classList.add('off');
  es.onmessage = ev => {
    try {
      const msg = JSON.parse(ev.data);
      if (msg.type === 'storage-changed') { toast('Storage switched to the ' + (msg.payload.mode === 'GoogleDrive' ? 'cloud folder' : 'local folder')); if (state.view === 'files') { state.path = ''; loadDir(''); } }
      if (msg.type === 'fs-changed' && state.view === 'files' && !state.searchMode && msg.payload.dir === state.path) loadDir(state.path);
      if ((msg.type === 'paste-added' || msg.type === 'paste-removed') && state.view === 'paste') loadPaste();
      if (msg.type === 'paste-added' && state.view !== 'paste') toast('New item in PasteZone from ' + (msg.payload.device || 'a device'));
    } catch { }
  };
}

/* Anti-stale guard: phones drop SSE silently (sleep, Wi-Fi hop). Refresh the
   listing whenever the app returns to the foreground and every 30 s while visible. */
function refreshIfStale() {
  if (document.hidden || state.searchMode) return;
  if (state.view === 'files') loadDir(state.path);
  if (state.view === 'paste') loadPaste();
}
document.addEventListener('visibilitychange', () => { if (!document.hidden) refreshIfStale(); });
window.addEventListener('online', refreshIfStale);
window.addEventListener('pageshow', e => { if (e.persisted) refreshIfStale(); }); // bfcache restore
setInterval(refreshIfStale, 30000);

/* ============================ boot ============================ */
async function boot() {
  await ensureServer();
  await ensurePaired();
  await ensureAuthenticated();
  connectEvents();
  try {
    const info = await api.get('/api/system/info');
    state.sysInfo = info;
    $('#statsBox').innerHTML =
      `<b>${esc(info.host)}</b><br>${info.files} files · ${fmtSize(info.bytes)}<br>` +
      (info.freeBytes ? `${fmtSize(info.freeBytes)} free<br>` : '') +
      (info.replica ? `replica: on<br>` : '') + `<span class="mono small">v${esc(info.version || '')}</span>`;
  } catch { }
  // web+ionity:// deep link forwarded by the PWA protocol handler
  const openParam = new URLSearchParams(location.search).get('open');
  if (openParam) {
    const target = decodeURIComponent(openParam.replace(/^(web\+)?ionity:\/\//i, '')).replace(/^\/+|\/+$/g, '');
    history.replaceState(null, '', location.pathname + (target ? '#' + target : ''));
  }
  const hash = decodeURIComponent(location.hash.slice(1));
  await loadDir(hash || '');
  if ('serviceWorker' in navigator) navigator.serviceWorker.register('sw.js').catch(() => {});
}
boot();
