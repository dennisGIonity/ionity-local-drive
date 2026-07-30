/* Ionity Local Drive — unique inline SVG icon set (no emoji, no external deps).
   Every kind/action gets its own distinct glyph in the Ionity palette. */
'use strict';

const IONICON_COLORS = {
  blue: '#0079E3', cyan: '#00D2FF', ice: '#9FD8FF', orange: '#FF9500',
  amber: '#FFB23E', violet: '#7A5CFF', good: '#2BE5A0', bad: '#FF2828', dim: '#5c6c8c'
};

/* base: 24x24 viewBox, stroke style */
function _svg(inner, opts = {}) {
  const { vb = '0 0 24 24', fill = 'none', cls = '' } = opts;
  return `<svg class="ic ${cls}" viewBox="${vb}" fill="${fill}" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${inner}</svg>`;
}
const C = IONICON_COLORS;

/* --------- file-kind icons (each one unique) --------- */
const ICONSVG = {
  folder: _svg(`<path d="M3 7a2 2 0 0 1 2-2h4l2 2.4h8a2 2 0 0 1 2 2V17a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2Z" fill="rgba(0,121,227,.25)" stroke="${C.blue}"/><path d="M3 10h18" stroke="${C.cyan}"/>`),
  folderShared: _svg(`<path d="M3 7a2 2 0 0 1 2-2h4l2 2.4h8a2 2 0 0 1 2 2V17a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2Z" fill="rgba(0,210,255,.18)" stroke="${C.cyan}"/><circle cx="10" cy="14" r="1.6" stroke="${C.ice}"/><circle cx="15" cy="14" r="1.6" stroke="${C.ice}"/><path d="M11.5 14h2" stroke="${C.ice}"/>`),
  image: _svg(`<rect x="3" y="4" width="18" height="16" rx="2" stroke="${C.cyan}"/><circle cx="9" cy="10" r="2" fill="${C.amber}" stroke="none"/><path d="M3 17l5-4 4 3 4-5 5 6" stroke="${C.good}"/>`),
  video: _svg(`<rect x="2.5" y="5" width="14" height="14" rx="2" stroke="${C.violet}"/><path d="M16.5 10l5-3v10l-5-3Z" fill="rgba(122,92,255,.3)" stroke="${C.violet}"/><path d="M8 9.5v5l4-2.5Z" fill="${C.cyan}" stroke="none"/>`),
  audio: _svg(`<path d="M4 14v-4h3l5-4v16l-5-4H4Z" fill="rgba(0,210,255,.2)" stroke="${C.cyan}"/><path d="M15.5 9a4.5 4.5 0 0 1 0 6" stroke="${C.ice}"/><path d="M18 6.5a8 8 0 0 1 0 11" stroke="${C.blue}"/>`),
  pdf: _svg(`<path d="M6 2.5h8l5 5V21a1.5 1.5 0 0 1-1.5 1.5h-11A1.5 1.5 0 0 1 5 21V4a1.5 1.5 0 0 1 1-1.5Z" stroke="${C.bad}"/><path d="M14 2.5V8h5" stroke="${C.bad}"/><text x="12" y="17.5" font-size="6.2" font-weight="700" fill="${C.bad}" stroke="none" text-anchor="middle" font-family="Inter,sans-serif">PDF</text>`),
  archive: _svg(`<rect x="4" y="4" width="16" height="17" rx="2" stroke="${C.amber}"/><path d="M12 4v3m0 2v2m0 2v2" stroke="${C.orange}"/><rect x="10" y="15" width="4" height="4" rx="1" stroke="${C.orange}" fill="rgba(255,149,0,.25)"/>`),
  text: _svg(`<path d="M6 2.5h8l5 5V21a1.5 1.5 0 0 1-1.5 1.5h-11A1.5 1.5 0 0 1 5 21V4a1.5 1.5 0 0 1 1-1.5Z" stroke="${C.ice}"/><path d="M14 2.5V8h5" stroke="${C.ice}"/><path d="M8 12h8M8 15h8M8 18h5" stroke="${C.cyan}"/>`),
  doc: _svg(`<path d="M6 2.5h8l5 5V21a1.5 1.5 0 0 1-1.5 1.5h-11A1.5 1.5 0 0 1 5 21V4a1.5 1.5 0 0 1 1-1.5Z" stroke="${C.blue}" fill="rgba(0,121,227,.12)"/><path d="M14 2.5V8h5" stroke="${C.blue}"/><text x="12" y="18" font-size="6" font-weight="700" fill="${C.blue}" stroke="none" text-anchor="middle" font-family="Inter,sans-serif">W</text>`),
  sheet: _svg(`<rect x="4" y="3" width="16" height="18" rx="2" stroke="${C.good}"/><path d="M4 9h16M4 15h16M10 3v18" stroke="${C.good}" opacity=".7"/>`),
  slides: _svg(`<rect x="3" y="4" width="18" height="12" rx="2" stroke="${C.orange}"/><path d="M12 16v3m-4 2h8m-4-2v2" stroke="${C.orange}"/><path d="M8 8h5M8 11h8" stroke="${C.amber}"/>`),
  code: _svg(`<path d="M8.5 8 4 12l4.5 4M15.5 8 20 12l-4.5 4" stroke="${C.cyan}"/><path d="M13 5l-2.5 14" stroke="${C.violet}"/>`),
  app: _svg(`<rect x="3.5" y="3.5" width="7" height="7" rx="1.5" stroke="${C.blue}"/><rect x="13.5" y="3.5" width="7" height="7" rx="1.5" stroke="${C.cyan}"/><rect x="3.5" y="13.5" width="7" height="7" rx="1.5" stroke="${C.violet}"/><path d="M17 13.5v7m-3.5-3.5h7" stroke="${C.orange}"/>`),
  file: _svg(`<path d="M6 2.5h8l5 5V21a1.5 1.5 0 0 1-1.5 1.5h-11A1.5 1.5 0 0 1 5 21V4a1.5 1.5 0 0 1 1-1.5Z" stroke="${C.dim}"/><path d="M14 2.5V8h5" stroke="${C.dim}"/>`),

  /* --------- UI action icons --------- */
  drive: _svg(`<ellipse cx="12" cy="6" rx="8" ry="3" stroke="${C.cyan}"/><path d="M4 6v12c0 1.66 3.58 3 8 3s8-1.34 8-3V6" stroke="${C.blue}"/><path d="M4 12c0 1.66 3.58 3 8 3s8-1.34 8-3" stroke="${C.blue}"/><circle cx="17" cy="17.5" r="1" fill="${C.good}" stroke="none"/>`),
  paste: _svg(`<rect x="5" y="4" width="14" height="17" rx="2" stroke="${C.cyan}"/><rect x="9" y="2" width="6" height="4" rx="1" fill="rgba(0,210,255,.25)" stroke="${C.cyan}"/><path d="M9 11h6M9 14.5h6M9 18h4" stroke="${C.ice}"/>`),
  ai: _svg(`<path d="M12 3l1.8 4.7L18.5 9.5l-4.7 1.8L12 16l-1.8-4.7L5.5 9.5l4.7-1.8Z" fill="rgba(0,210,255,.2)" stroke="${C.cyan}"/><path d="M18.5 15l.9 2.3 2.3.9-2.3.9-.9 2.3-.9-2.3-2.3-.9 2.3-.9Z" fill="rgba(255,149,0,.3)" stroke="${C.orange}"/>`),
  sync: _svg(`<path d="M4 9a8 8 0 0 1 14-3l2 2" stroke="${C.cyan}"/><path d="M20 4v4h-4" stroke="${C.cyan}"/><path d="M20 15a8 8 0 0 1-14 3l-2-2" stroke="${C.blue}"/><path d="M4 20v-4h4" stroke="${C.blue}"/>`),
  setup: _svg(`<path d="M9 12a3 3 0 1 0 6 0 3 3 0 0 0-6 0Z" stroke="${C.ice}"/><path d="M12 2.8l1 2.6a7 7 0 0 1 2.2.9l2.6-1.1 1.9 2-1.1 2.5a7 7 0 0 1 .9 2.2l2.6 1v2.7l-2.6 1a7 7 0 0 1-.9 2.2l1.1 2.5-1.9 2-2.6-1.1a7 7 0 0 1-2.2.9l-1 2.6h-2.7l-1-2.6a7 7 0 0 1-2.2-.9l-2.6 1.1-1.9-2 1.1-2.5a7 7 0 0 1-.9-2.2l-2.6-1v-2.7l2.6-1a7 7 0 0 1 .9-2.2L4.6 7.2l1.9-2 2.6 1.1a7 7 0 0 1 2.2-.9l1-2.6Z" stroke="${C.blue}" opacity=".85"/>`, { cls: 'ic-setup' }),
  upload: _svg(`<path d="M12 16V5m0 0-4.5 4.5M12 5l4.5 4.5" stroke="${C.cyan}"/><path d="M4 16v3a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-3" stroke="${C.blue}"/>`),
  download: _svg(`<path d="M12 4v11m0 0 4.5-4.5M12 15l-4.5-4.5" stroke="${C.cyan}"/><path d="M4 16v3a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-3" stroke="${C.blue}"/>`),
  newFolder: _svg(`<path d="M3 7a2 2 0 0 1 2-2h4l2 2.4h8a2 2 0 0 1 2 2V17a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2Z" stroke="${C.blue}"/><path d="M12 11v5m-2.5-2.5h5" stroke="${C.good}"/>`),
  note: _svg(`<path d="M5 4a2 2 0 0 1 2-2h7l5 5v13a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2Z" stroke="${C.ice}"/><path d="M15.5 12.5 11 17l-2.5.5.5-2.5 4.5-4.5a1.4 1.4 0 0 1 2 2Z" stroke="${C.amber}"/>`),
  cut: _svg(`<circle cx="6.5" cy="6" r="2.5" stroke="${C.cyan}"/><circle cx="6.5" cy="18" r="2.5" stroke="${C.cyan}"/><path d="M8.7 7.6 20 18M8.7 16.4 20 6" stroke="${C.ice}"/>`),
  copy: _svg(`<rect x="8" y="8" width="12" height="13" rx="2" stroke="${C.cyan}"/><path d="M5 15H4.5A1.5 1.5 0 0 1 3 13.5v-9A1.5 1.5 0 0 1 4.5 3h9A1.5 1.5 0 0 1 15 4.5V5" stroke="${C.blue}"/>`),
  pasteAction: _svg(`<rect x="5" y="4" width="14" height="17" rx="2" stroke="${C.cyan}"/><rect x="9" y="2" width="6" height="4" rx="1" stroke="${C.cyan}"/><path d="M12 10v7m0 0 3-3m-3 3-3-3" stroke="${C.good}"/>`),
  rename: _svg(`<path d="M4 20h16" stroke="${C.blue}"/><path d="M14.5 4.5a2.1 2.1 0 0 1 3 3L8 17l-4 1 1-4Z" stroke="${C.amber}"/>`),
  del: _svg(`<path d="M4 6h16M9 6V4a1 1 0 0 1 1-1h4a1 1 0 0 1 1 1v2" stroke="${C.bad}"/><path d="M6 6l1 14a2 2 0 0 0 2 1.8h6A2 2 0 0 0 17 20l1-14" stroke="${C.bad}"/><path d="M10 10.5v6m4-6v6" stroke="${C.bad}" opacity=".7"/>`),
  refresh: _svg(`<path d="M20 12a8 8 0 1 1-2.34-5.66" stroke="${C.cyan}"/><path d="M20 4v4h-4" stroke="${C.cyan}"/>`),
  grid: _svg(`<rect x="4" y="4" width="6.5" height="6.5" rx="1" stroke="${C.cyan}"/><rect x="13.5" y="4" width="6.5" height="6.5" rx="1" stroke="${C.blue}"/><rect x="4" y="13.5" width="6.5" height="6.5" rx="1" stroke="${C.blue}"/><rect x="13.5" y="13.5" width="6.5" height="6.5" rx="1" stroke="${C.cyan}"/>`),
  listView: _svg(`<path d="M8 6h12M8 12h12M8 18h12" stroke="${C.cyan}"/><circle cx="4.5" cy="6" r="1.2" fill="${C.blue}" stroke="none"/><circle cx="4.5" cy="12" r="1.2" fill="${C.blue}" stroke="none"/><circle cx="4.5" cy="18" r="1.2" fill="${C.blue}" stroke="none"/>`),
  search: _svg(`<circle cx="10.5" cy="10.5" r="6.5" stroke="${C.cyan}"/><path d="m15.5 15.5 5 5" stroke="${C.blue}"/>`),
  menu: _svg(`<path d="M4 7h16M4 12h16M4 17h16" stroke="${C.cyan}"/>`),
  eye: _svg(`<path d="M2.5 12S6 5.5 12 5.5 21.5 12 21.5 12 18 18.5 12 18.5 2.5 12 2.5 12Z" stroke="${C.ice}"/><circle cx="12" cy="12" r="3" stroke="${C.cyan}"/>`),
  link: _svg(`<path d="M10 14a4 4 0 0 0 6 .4l3-3a4 4 0 0 0-5.7-5.6l-1.2 1.2" stroke="${C.cyan}"/><path d="M14 10a4 4 0 0 0-6-.4l-3 3a4 4 0 0 0 5.7 5.6l1.2-1.2" stroke="${C.blue}"/>`),
  open: _svg(`<path d="M3 7a2 2 0 0 1 2-2h4l2 2.4h8a2 2 0 0 1 2 2v1H6.5L4 19H3Z" stroke="${C.blue}"/><path d="M6.5 10.4H23L20 19H4Z" stroke="${C.cyan}" fill="rgba(0,210,255,.12)"/>`),
  close: _svg(`<path d="m6 6 12 12M18 6 6 18" stroke="${C.ice}"/>`),
  terminal: _svg(`<rect x="3" y="4.5" width="18" height="15" rx="2" stroke="${C.cyan}"/><path d="m6.5 9.5 3 2.8-3 2.8" stroke="${C.good}"/><path d="M12 15.5h5" stroke="${C.ice}"/>`),
  minimize: _svg(`<path d="M5 18.5h14" stroke="${C.cyan}" stroke-width="2.2"/>`),
  qr: _svg(`<rect x="3.5" y="3.5" width="7" height="7" rx="1" stroke="${C.cyan}"/><rect x="6" y="6" width="2" height="2" fill="${C.cyan}" stroke="none"/><rect x="13.5" y="3.5" width="7" height="7" rx="1" stroke="${C.blue}"/><rect x="16" y="6" width="2" height="2" fill="${C.blue}" stroke="none"/><rect x="3.5" y="13.5" width="7" height="7" rx="1" stroke="${C.blue}"/><rect x="6" y="16" width="2" height="2" fill="${C.blue}" stroke="none"/><path d="M13.5 13.5h3v3h-3zM17.5 17.5h3v3h-3zM13.5 19.5h2M19.5 13.5v2" stroke="${C.orange}"/>`),
  shield: _svg(`<path d="M12 2.5 20 6v6c0 5-3.5 8.5-8 9.5-4.5-1-8-4.5-8-9.5V6Z" stroke="${C.cyan}" fill="rgba(0,210,255,.08)"/><path d="m8.5 12 2.5 2.5 4.5-5" stroke="${C.good}"/>`),
  globe: _svg(`<circle cx="12" cy="12" r="9" stroke="${C.blue}"/><path d="M3 12h18M12 3c-2.7 2.7-4 5.7-4 9s1.3 6.3 4 9c2.7-2.7 4-5.7 4-9s-1.3-6.3-4-9Z" stroke="${C.cyan}"/>`),
  phone: _svg(`<rect x="7" y="2.5" width="10" height="19" rx="2.5" stroke="${C.cyan}"/><path d="M10.5 5h3" stroke="${C.ice}"/><circle cx="12" cy="18.5" r="1.1" fill="${C.blue}" stroke="none"/>`),
  home: _svg(`<path d="m3.5 11 8.5-7.5L20.5 11" stroke="${C.cyan}"/><path d="M5.5 10v9.5a1 1 0 0 0 1 1H10V15h4v5.5h3.5a1 1 0 0 0 1-1V10" stroke="${C.blue}"/>`),
  dup: _svg(`<rect x="4" y="4" width="11" height="13" rx="2" stroke="${C.cyan}"/><rect x="9" y="8" width="11" height="13" rx="2" stroke="${C.orange}" fill="rgba(255,149,0,.1)"/><path d="m12.2 14.5 1.8 1.8 3.3-3.6" stroke="${C.good}"/>`),
  tag: _svg(`<path d="M3 11V4a1 1 0 0 1 1-1h7l10 10-8 8L3 11Z" stroke="${C.amber}" fill="rgba(255,178,62,.08)"/><circle cx="8" cy="8" r="1.6" stroke="${C.orange}"/>`),
  chart: _svg(`<path d="M4 20V4" stroke="${C.blue}"/><path d="M4 20h16" stroke="${C.blue}"/><path d="M8 16v-5m4 5V8m4 8v-3" stroke="${C.cyan}" stroke-width="2.4"/>`),
  chat: _svg(`<path d="M4 6a2 2 0 0 1 2-2h12a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H9l-5 4V6Z" stroke="${C.cyan}" fill="rgba(0,210,255,.08)"/><circle cx="9" cy="10.5" r="1" fill="${C.ice}" stroke="none"/><circle cx="12.5" cy="10.5" r="1" fill="${C.ice}" stroke="none"/><circle cx="16" cy="10.5" r="1" fill="${C.ice}" stroke="none"/>`),
  send: _svg(`<path d="m3.5 11 17-7-5 17-3.5-6.5L3.5 11Z" stroke="${C.cyan}" fill="rgba(0,210,255,.1)"/><path d="m12 14.5 8.5-10.5" stroke="${C.blue}"/>`),
  back: _svg(`<path d="M15 5l-7 7 7 7" stroke="${C.cyan}"/>`)
};

function icon(name) { return ICONSVG[name] || ICONSVG.file; }
