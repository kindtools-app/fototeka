'use strict';

const $ = (s) => document.querySelector(s);

// ---------------------------------------------------------------- language
// LANG, DICT (Polish text → text in LANG) and LANGS come from /i18n.js (I18n.cs), loaded before this file.
// The Polish text is the key; {0}, {1}… are replaced by the arguments.
function t(pl, ...args) {
  const s = DICT[pl] ?? pl;
  return args.length ? s.replace(/\{(\d)\}/g, (m, i) => (+i < args.length ? args[+i] : m)) : s;
}
const LOCALE = { pl: 'pl-PL', en: 'en-GB', de: 'de-DE', es: 'es-ES', fr: 'fr-FR', it: 'it-IT' }[LANG] || 'en-GB';
document.documentElement.lang = LANG;
// the word form for n: Polish one / few / many ("zdjęcie / zdjęcia / zdjęć"); other languages one / other
const pluralRules = new Intl.PluralRules(LOCALE);
function plural(n, one, few, many) {
  if (LANG === 'pl') {
    if (n === 1) return one;
    const d = n % 10, dd = n % 100;
    return d >= 2 && d <= 4 && (dd < 12 || dd > 14) ? few : many;
  }
  const forms = (DICT[`${one}|${few}|${many}`] ?? `${one}|${many}`).split('|');
  return pluralRules.select(n) === 'one' ? forms[0] : forms[forms.length - 1];
}
// Static texts of the page (index.html): every text and title / placeholder / aria-label with a letter in it is a key.
// Run once on load, before anything else draws (texts drawn later go through t() themselves).
const HAS_LETTER = /\p{L}/u;
function translatePage(root = document.body) {
  if (LANG === 'pl') return;
  const walk = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
  for (let n = walk.nextNode(); n; n = walk.nextNode()) {
    const s = n.nodeValue, key = s.trim();
    if (!key || !HAS_LETTER.test(key) || n.parentElement.closest('script,style')) continue;
    n.nodeValue = s.replace(key, t(key));
  }
  for (const name of ['title', 'placeholder', 'aria-label'])
    for (const el of root.querySelectorAll(`[${name}]`)) {
      const v = el.getAttribute(name);
      if (HAS_LETTER.test(v)) el.setAttribute(name, t(v));
    }
  document.title = t(document.title);
}
translatePage();
const intlNames = (opts, n, date) => Array.from({ length: n }, (_, i) => new Intl.DateTimeFormat(LOCALE, opts).format(date(i)));
const capFirst = (s) => s.charAt(0).toUpperCase() + s.slice(1);
// month and day names: Polish written out (the forms differ from Intl's), other languages from the browser
const MONTHS = LANG === 'pl'
  ? ['styczeń', 'luty', 'marzec', 'kwiecień', 'maj', 'czerwiec', 'lipiec', 'sierpień', 'wrzesień', 'październik', 'listopad', 'grudzień']
  : intlNames({ month: 'long' }, 12, (i) => new Date(2024, i, 1)).map(capFirst);
const MONTHS_SHORT = LANG === 'pl'
  ? ['sty', 'lut', 'mar', 'kwi', 'maj', 'cze', 'lip', 'sie', 'wrz', 'paź', 'lis', 'gru']
  : intlNames({ month: 'short' }, 12, (i) => new Date(2024, i, 1)).map((s) => s.replace(/\.$/, ''));
// 2024-01-01 is a Monday: weeks start on Monday
const DAYS = LANG === 'pl' ? ['Pn', 'Wt', 'Śr', 'Cz', 'Pt', 'So', 'Nd']
  : intlNames({ weekday: 'short' }, 7, (i) => new Date(2024, 0, 1 + i)).map((s) => capFirst(s.replace(/\.$/, '')));
const DAYS_FULL = LANG === 'pl' ? ['poniedziałek', 'wtorek', 'środa', 'czwartek', 'piątek', 'sobota', 'niedziela']
  : intlNames({ weekday: 'long' }, 7, (i) => new Date(2024, 0, 1 + i));

// ---------------------------------------------------------------- prefs
function pref(key, def) {
  try { const v = localStorage.getItem('fototeka.' + key); return v == null ? def : JSON.parse(v); } catch { return def; }
}
function setPref(key, v) {
  try { localStorage.setItem('fototeka.' + key, JSON.stringify(v)); } catch { /* ignore */ }
}

// every view must be drawn again (new item set)
const allDirty = () => ({ photos: true, dups: true, map: true, cal: true });

/**
 * One photo or video of S.photos. The program sends the short names (Library.cs, ClientItem); "(page)" marks what the page
 * adds itself. PageContractTests compares this list with both sides, so a renamed field cannot go unnoticed.
 * @typedef {Object} Photo
 * @property {number} id   stays the same across rescans
 * @property {string} n    file name
 * @property {string} d    folder
 * @property {number} s    size in bytes
 * @property {string} mt   modification time (ticks; part of the picture addresses)
 * @property {number} ct   when the file was created on this disk (ms)
 * @property {string} t    date and time taken, "2024-05-01T12:34:56"
 * @property {boolean} e   the date comes from EXIF
 * @property {boolean} v   video
 * @property {number} du   video length in seconds
 * @property {number} la   latitude
 * @property {number} lo   longitude
 * @property {string} c    camera
 * @property {number} w    width as displayed
 * @property {number} h    height as displayed
 * @property {boolean} f   favourite
 * @property {boolean} mp  motion photo
 * @property {boolean} ss  screenshot / internet picture
 * @property {boolean} sm  ... marked by the user
 * @property {boolean} o   in "Inne"
 * @property {number} y    (page) year
 * @property {number} m    (page) month
 * @property {string} day  (page) "2024-05-01"
 * @property {boolean} np  (page) cannot be shown: no thumbnail
 */
const S = {
  albumRoots: [], // chosen folders that are Fototeka albums, so not shown
  photos: [],
  byId: new Map(),
  gen: '',        // server state version (changes on every scan / edit)
  loadGen: '',    // version of the last full load; part of thumbnail URLs
  scanGen: null,  // server scan counter of the last full load (a finished rescan changes it)
  firstPoll: true, // first state check after start (no folders yet: the folder popover opens)
  roots: [],
  missing: [],
  kept: [], // folders the user keeps for good: no question when their drive is unplugged
  missingAsked: false,
  kind: 'all',                     // 'all' or the chosen kinds joined with commas, e.g. 'img,vid' (photos.js: KINDS); not kept for the next start, like every other filter
  mapKind: 'all',                  // the map's own choice, same form as kind
  player: pref('player', 'app'),   // app | vlc | default
  vlc: false,             // VLC is installed
  vlcEmbed: false,        // videos play inside the app window through VLC (lightbox.js)
  view: 'photos',
  group: pref('group2', 'auto'), // auto | year | month | none (photos.js: groupNow). New key in 1.1: everyone starts on auto
  order: pref('order', 'desc'),
  tile: pref('tile', 160),
  shape: pref('shape', 'ratio'), // tiles: 'ratio' = each photo in its proportions (justified rows), 'square'
  favOnly: false,
  q: '',                  // search text, lower-case without Polish letters (file / folder names)
  qRaw: '',               // search text as typed (the AI search needs the real words)
  ai: pref('ai', true),   // AI search: by what is in the picture (AiIndex.cs); works once the model is downloaded
  aiModel: null,          // /api/ai/model: { ready, phase, progress, error } (AiModel.cs)
  aiQ: null,              // query the AI results below belong to (null = fetch again)
  aiHits: null,           // Map id → match score
  aiMore: 0,              // "Pokaż więcej" clicks
  aiState: null,          // index progress from the server
  aiErr: '',              // last AI search failure (not kept: the same text is asked again later)…
  aiErrQ: null,           // …and the text it belongs to
  f: { cam: '', gps: '', from: '', to: '', motion: false, noexif: false, noprev: false },
  filter: null,           // only while an area of the map is shown (picked.js): {type:'bounds', b:[s,w,n,e], year, kind}
  period: null,           // {y} | {y,m} | {y,m,d} — chosen in the calendar navigator
  cal: { level: 'years', y: 0, m: 1 },
  fold: null,             // [{d, own, not}…] — folders chosen in the folder tree (tree.js); [] = none
  side: pref('side', 'cal') === 'tree' ? 'tree' : 'cal', // left panel: calendar | folder tree
  album: null,            // {id, name, view, ids, add, miss} — an open album (picked.js)
  list: [],               // items currently shown in the grid (ordered)
  sel: new Set(),         // selected item ids in the grid
  lastSel: -1,
  dirty: allDirty(),
  mapKeepView: false,     // next map render keeps the current position (no fit to all photos)
  // content | similar | bad. Every start begins with identical content, the only list with the automatic clean-up; the choice is not kept
  dupMode: 'content',
  dupGroups: [],
  dupKept: false,         // the groups keep their order on screen (computeDups keep)
  hash: null,             // {groups: [[id…]…]} for content duplicates
  similar: null,          // {groups: [{ids, best}…]} for similar photos / series
  noAskDelete: false,
};

// ---------------------------------------------------------------- helpers
// Page problems go to the program's log (fototeka.log in the data folder, "Dane" next to the exe), at most 20 per session.
let clientLogLeft = 20;
function clientLog(msg) {
  if (clientLogLeft-- <= 0) return;
  try {
    fetch('/api/clientlog', { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-Fototeka': '1' }, body: JSON.stringify({ message: String(msg) }) }).catch(() => {});
  } catch { /* nothing to do */ }
}
window.addEventListener('error', (e) => {
  if (/ResizeObserver loop/.test(e.message)) return; // harmless browser notice
  clientLog(`błąd skryptu: ${e.message} (${e.filename}:${e.lineno})`);
});
window.addEventListener('unhandledrejection', (e) => clientLog('nieobsłużony błąd: ' + (e.reason && (e.reason.stack || e.reason.message) || e.reason)));

async function api(path, opts) {
  const r = await fetch(path, opts);
  let body = null;
  try { body = await r.json(); } catch { /* ignore */ }
  if (!r.ok) throw Object.assign(new Error((body && body.error) || ('HTTP ' + r.status)), { status: r.status });
  return body;
}
// every POST carries X-Fototeka; the server refuses API POSTs without it (protection against other web pages)
const post = (path, data) => api(path, {
  method: 'POST',
  headers: { 'Content-Type': 'application/json', 'X-Fototeka': '1' },
  body: JSON.stringify(data || {}),
});
function showError(err) {
  dialog({ title: t('Błąd'), body: `<p>${esc(err && err.message ? err.message : err)}</p>`, buttons: [{ label: 'OK', value: true, primary: true }] });
}
// fire-and-forget action; errors are shown in a dialog
const fire = (path, data) => post(path, data).catch(showError);
const reveal = (p) => fire('/api/reveal/' + p.id);
const openDefault = (p) => fire('/api/open/' + p.id);

function esc(s) {
  return String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
}
// translated and escaped, for HTML
const et = (pl, ...args) => esc(t(pl, ...args));
const nf = new Intl.NumberFormat(LOCALE);
function fmtSize(b) {
  if (b < 1024) return b + ' B';
  const u = ['KB', 'MB', 'GB', 'TB'];
  let i = -1;
  do { b /= 1024; i++; } while (b >= 1024 && i < u.length - 1);
  return b.toLocaleString(LOCALE, { maximumFractionDigits: b < 10 ? 1 : 0 }) + ' ' + u[i];
}
const dateFmt = new Intl.DateTimeFormat(LOCALE, { day: 'numeric', month: 'long', year: 'numeric' });
function fmtDate(t, withTime = true) {
  const s = dateFmt.format(new Date(+t.slice(0, 4), +t.slice(5, 7) - 1, +t.slice(8, 10)));
  return withTime ? `${s}, ${t.slice(11, 16)}` : s;
}
const zdjec = (n) => `${nf.format(n)} ${plural(n, 'zdjęcie', 'zdjęcia', 'zdjęć')}`;
const plikow = (n) => `${nf.format(n)} ${plural(n, 'plik', 'pliki', 'plików')}`;
const zPlikow = (n) => `${nf.format(n)} ${plural(n, 'pliku', 'plików', 'plików')}`; // after "z": „3 z 22 plików”
const filmow = (n) => `${nf.format(n)} ${plural(n, 'film', 'filmy', 'filmów')}`;
const pad2 = (n) => String(n).padStart(2, '0');
// last part of a folder path: D:\Zdjęcia\2024\ -> 2024
const lastSeg = (path) => path.replace(/[\\/]+$/, '').split(/[\\/]/).pop() || path;
// Pictures (thumbnails, previews, map tiles) are fetched under another host name of the same local server. The browser
// allows only 6 connections per host: with all of them busy on slow thumbnails (videos, a scan running), the
// page's own requests — e.g. the scan progress — waited in line and the progress bar seemed stuck.
const IMG = location.hostname === '127.0.0.1' && location.port ? `http://localhost:${location.port}` : '';
// The server's key for this run (other programs on the PC don't have it): the window opens "/?k=…", the server keeps
// it in a cookie for the page's own requests. Pictures come from the other host name (no cookie there), so their
// addresses carry it. The address bar loses it right away.
const KEY = (document.cookie.split('; ').find((c) => c.startsWith(`fk${location.port}=`)) || '').split('=')[1] || '';
const KEYQ = 'k=' + encodeURIComponent(KEY);
if (new URLSearchParams(location.search).has('k')) {
  const u = new URL(location.href);
  u.searchParams.delete('k');
  history.replaceState(null, '', u.pathname + u.search + u.hash);
}
const thumbUrl = (p) => `${IMG}/api/thumb/${p.id}?v=${S.loadGen}-${p.mt}&${KEYQ}`;
const viewUrl = (p) => `${IMG}/api/view/${p.id}?v=${S.loadGen}-${p.mt}&${KEYQ}`;
const fullUrl = (p) => `${IMG}/api/full/${p.id}?v=${S.loadGen}-${p.mt}&${KEYQ}`; // HEIC / TIFF in full size, for zooming in
const bigTileUrl = (p) => `${IMG}/api/bigthumb/${p.id}?v=${S.loadGen}-${p.mt}&${KEYQ}`; // 1080 px, for big tiles (Api.cs)
const fullPath = (p) => p.d.replace(/\\$/, '') + '\\' + p.n;
// lower-case without Polish diacritics, for search
const norm = (s) => s.toLowerCase().normalize('NFD').replace(/[̀-ͯ]/g, '').replace(/ł/g, 'l');
function fmtDur(s) {
  if (s == null) return '';
  s = Math.round(s);
  const h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60), sec = String(s % 60).padStart(2, '0');
  return h ? `${h}:${String(m).padStart(2, '0')}:${sec}` : `${m}:${sec}`;
}
function countText(list) {
  if (list.length && list.every((p) => p.np)) return plikow(list.length); // nothing in it can be shown: files, not photos
  let v = 0;
  for (const p of list) if (p.v) v++;
  const i = list.length - v;
  const parts = [];
  if (i || !v) parts.push(zdjec(i));
  if (v) parts.push(filmow(v));
  return parts.join(' · ');
}
// a crossed-out picture: a file that can't be shown (year / month cards, Duplikaty → Uszkodzone)
const NO_PICTURE = '<svg class="nopic-ic" viewBox="0 0 24 24" aria-hidden="true"><path d="M3 5h18v14H3zM3 16l5-5 4 4 3-3 6 6M2 2l20 20"/></svg>';
// the same for every tile: worked out once
const TILE_TEXT = {
  motion: `<span class="mpb" title="${esc(t('Zdjęcie ruchome'))}">◉ ${esc(t('ruch'))}</span>`,
  check: `<button class="ck" title="${esc(t('Zaznacz (Ctrl+klik)'))}" tabindex="-1"></button>`,
  fav: esc(t('Ulubione')),
};
function tileHtml(p, attrs) {
  const badge = p.v ? (p.du != null ? `<span class="vb${p.du >= 3599.5 ? ' h' : ''}">${fmtDur(p.du)}</span>` : '') : p.mp ? TILE_TEXT.motion : '';
  const cls = ['tile', p.v && 'video', p.f && 'isfav', p.ss && 'isshot', p.o && 'isother', S.sel.has(p.id) && 'selected'].filter(Boolean).join(' ');
  return `<div class="${cls}" ${attrs} data-id="${p.id}" data-name="${esc(p.n)}" title="${esc(p.n)} · ${esc(fmtDate(p.t))}">`
    + `<img loading="lazy" decoding="async" src="${thumbUrl(p)}" alt="">${badge}`
    + TILE_TEXT.check + `<button class="fav" title="${TILE_TEXT.fav}" tabindex="-1">${p.f ? '♥' : '♡'}</button></div>`;
}
// Open a tile: videos go to an external player when chosen in the toolbar.
function openItem(list, i) {
  const p = list[i];
  if (p.v && S.player !== 'app') { play(p, S.player); return; }
  openLightbox(list, i);
}
function play(p, player) {
  fire(`/api/play/${p.id}?player=${player}`);
}
const level = (c, max) => (c <= 0 ? 0 : Math.min(4, Math.max(1, Math.ceil(4 * Math.log(c + 1) / Math.log(max + 1)))));

// A short message at the bottom; with action {label, run} it has a button (e.g. "Cofnij") and stays longer.
let toastTimer = 0, toastRun = null;
// above the bar of the selected photos: it used to cover its buttons
function toastPlace() {
  const bar = $('#selBar');
  const from = bar.getClientRects().length && $('#lb').hidden ? bar.offsetHeight + 16 : 24;
  const runs = $('#runs'), h = runs.offsetHeight; // work going on with its window closed (jobProgress): the message goes above it
  runs.style.bottom = from + 'px';
  $('#toast').style.bottom = from + (h ? h + 10 : 0) + 'px';
  document.body.classList.toggle('running', runs.childElementCount > 0);
}
function toast(msg, action) {
  const box = $('#toast'), act = $('#toastAct');
  $('#toastText').textContent = msg;
  act.hidden = !action;
  if (action) act.textContent = action.label;
  toastRun = action ? action.run : null;
  toastPlace();
  box.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { box.hidden = true; toastRun = null; }, action ? 10000 : Math.max(2600, msg.length * 60));
}
$('#toastAct').addEventListener('click', () => {
  const run = toastRun;
  toastRun = null;
  $('#toast').hidden = true;
  if (run) run();
});

// thumbnails fade in when loaded; broken ones show the file name
document.addEventListener('load', (e) => {
  if (e.target.tagName === 'IMG' && e.target.parentElement?.classList.contains('tile')) e.target.classList.add('ok');
}, true);
document.addEventListener('error', (e) => {
  if (e.target.tagName === 'IMG' && e.target.parentElement?.classList.contains('tile')) {
    e.target.parentElement.classList.add('broken');
    const p = S.byId.get(+e.target.parentElement.dataset.id);
    if (p && !p.v) markNoPreview([p]); // a video without a thumbnail may still play
  }
}, true);

// tooltip
const tip = $('#tip');
function showTip(e, text) {
  tip.textContent = text;
  tip.hidden = false;
  const x = Math.min(e.clientX + 12, innerWidth - tip.offsetWidth - 6);
  tip.style.left = x + 'px';
  tip.style.top = (e.clientY + 14) + 'px';
}
const hideTip = () => { tip.hidden = true; };

// ---------------------------------------------------------------- modal dialog
// One dialog at a time: a dialog asked for while another one is open waits in a queue and opens when that one
// closes (it used to replace the open one, whose promise then never resolved and whose key handler stayed).
// opts.init(body) runs when the dialog really opens: set up its inputs there, not right after calling dialog().
// The returned promise has .close(value): closes the dialog, or drops it from the queue if it has not opened yet.
const dialogQueue = [];
let closeDialog = null; // closes the dialog currently open (null when none)
// A wheel over a window on top (a dialog, Devices, Settings) must never scroll the photos underneath (Chromium passed it
// on to the photo grid when the pointer was over a part that does not scroll). It scrolls a list in that window when
// one is under the pointer and can still move that way; otherwise it does nothing.
document.addEventListener('wheel', (e) => {
  const layer = e.target instanceof Element && e.target.closest('.modal, .set, .set-back');
  if (!layer) return;
  const vertical = Math.abs(e.deltaY) >= Math.abs(e.deltaX), d = vertical ? e.deltaY : e.deltaX;
  for (let el = e.target; el && el !== layer.parentElement; el = el.parentElement) {
    const overflow = getComputedStyle(el)[vertical ? 'overflowY' : 'overflowX'];
    if (overflow !== 'auto' && overflow !== 'scroll') continue;
    const pos = vertical ? el.scrollTop : el.scrollLeft;
    const max = vertical ? el.scrollHeight - el.clientHeight : el.scrollWidth - el.clientWidth;
    if (d < 0 ? pos > 0 : pos < max - 1) return; // this list scrolls
  }
  e.preventDefault();
}, { passive: false, capture: true });

// A touchpad pinch comes as Ctrl + wheel. Where nothing zooms (the strip of photos beside the map, the menu bar, windows
// on top), the browser would enlarge the whole page, as if the program were a picture (IsZoomControlEnabled = false does
// not cover it). Capture: also where a part of the page keeps the wheel to itself. The photos, the preview and the map
// still get the event and zoom by themselves.
document.addEventListener('wheel', (e) => { if (e.ctrlKey) e.preventDefault(); }, { passive: false, capture: true });

// Windows drawn over the page: Tab goes round inside the top one (it used to walk on to the buttons hidden behind it),
// and after closing, someone using the keyboard is back on the button that opened it, not at the start of the page.
const PANELS = ['#modal', '#fb', '#dev', '#setPanel', '#lb']; // from the top
const panelFrom = new Map(); // panel → what had the focus before it opened
function focusKeep(panel) {
  const a = document.activeElement;
  // a mouse click leaves no focus ring: nothing to come back to, and Space / Enter must not press that button again
  panelFrom.set(panel, a && a !== document.body && a.matches(':focus-visible') ? a : null);
}
function focusBack(panel) {
  const a = panelFrom.get(panel);
  panelFrom.delete(panel);
  if (a && a.isConnected && a.getClientRects().length) a.focus({ preventScroll: true });
}
window.addEventListener('keydown', (e) => {
  if (e.key !== 'Tab' || e.ctrlKey || e.altKey) return;
  const box = PANELS.map((s) => $(s)).find((p) => p && !p.hidden);
  if (!box || $('#addAt').contains(document.activeElement)) return; // the list of albums over the preview (picked.js)
  const all = [...box.querySelectorAll('button, input, select, textarea, a[href], summary, [tabindex="0"]')].filter((x) => !x.disabled && x.getClientRects().length
    // of a group of radio buttons Tab stops only at the chosen one
    && !(x.type === 'radio' && !x.checked && box.querySelector(`input[type=radio][name="${x.name}"]:checked`)));
  if (!all.length) return;
  const first = all[0], last = all[all.length - 1], a = document.activeElement;
  if (box.contains(a) && a !== (e.shiftKey ? first : last)) return; // the browser's own step
  e.preventDefault();
  (e.shiftKey ? last : first).focus();
}, true);

function dialog(opts) {
  const job = { opts, open: false, done: false, resolve: null, close: null };
  const shown = new Promise((resolve) => { job.resolve = resolve; });
  shown.close = (v) => {
    if (job.done) return;
    if (job.open) { job.close(v); return; }
    dialogQueue.splice(dialogQueue.indexOf(job), 1);
    job.done = true;
    job.resolve(v);
  };
  dialogQueue.push(job);
  dialogNext();
  return shown;
}
function dialogNext() {
  if (closeDialog || !dialogQueue.length) return;
  const job = dialogQueue.shift();
  focusKeep('#modal');
  const { title, body, buttons, init } = job.opts;
  const modal = $('#modal');
  $('#modalTitle').textContent = title;
  $('#modalBody').innerHTML = body;
  const acts = $('#modalActs');
  acts.innerHTML = '';
  const close = (v) => {
    if (job.done) return;
    job.done = true;
    modal.hidden = true;
    document.removeEventListener('keydown', onKey, true);
    closeDialog = null;
    focusBack('#modal');
    job.resolve(v);
    setTimeout(dialogNext, 0); // the next one opens after the caller has read this dialog's inputs
  };
  job.open = true;
  job.close = close;
  closeDialog = close;
  const onKey = (e) => {
    e.stopPropagation(); // keys belong to the dialog (also stops handlers on the dialog's own inputs: handle Enter here)
    if (e.key === 'Escape') close(false);
    else if (e.key === 'Enter' && e.target.matches && e.target.matches('#modalBody input[type=text], #modalBody input:not([type])')) {
      e.preventDefault();
      acts.querySelector('.primary')?.click(); // e.g. a folder name: Enter = "Kopiuj"
    }
  };
  // a link at the left end of the buttons (e.g. "Wszystkie zmiany na GitHubie ↗"): runs, the dialog stays open
  if (job.opts.link) {
    const a = document.createElement('button');
    a.type = 'button';
    a.className = 'modal-link';
    a.textContent = job.opts.link.label;
    a.addEventListener('click', job.opts.link.run);
    acts.appendChild(a);
  }
  for (const b of buttons) {
    const el = document.createElement('button');
    el.textContent = b.label;
    if (b.primary) el.className = 'primary';
    if (b.danger) el.className = 'danger';
    el.addEventListener('click', () => close(b.value));
    acts.appendChild(el);
  }
  document.addEventListener('keydown', onKey, true);
  modal.hidden = false;
  modal.firstElementChild.scrollTop = 0; // the box is shared and keeps the last dialog's scroll
  (acts.querySelector('.primary') || acts.firstChild).focus({ preventScroll: true }); // destructive buttons never get default focus; a long text starts at its top
  if (init) init($('#modalBody'));
}
const modalOpen = () => !$('#modal').hidden;
/** A longitude between two borders of a map area. Behind the 180° line (Fiji, Samoa) the map counts on: 179…185 holds -178 too. */
const lngIn = (lo, west, east) => ((lo - west) % 360 + 360) % 360 <= east - west;
// a key pressed in the given tab itself: no window, preview or menu over it, not in a field that uses the keys
function viewKeys(e, view) {
  return S.view === view && !e.defaultPrevented && !e.ctrlKey && !e.altKey && !e.metaKey
    && $('#ss').hidden && $('#ctx').hidden && !PANELS.some((s) => { const p = $(s); return p && !p.hidden; })
    && !(e.target instanceof Element && e.target.matches('input:not([type=checkbox]), select, textarea'));
}

// Progress window of a background copy (an album, moving / copying a selection): bar, file count, MB, current file and
// "Przerwij". Esc only closes the window: the job goes on, a line at the bottom shows how far it is ("Usuwanie do Kosza
// trwa: 460 z 1200", goes(done, all)) and "Pokaż" opens the window again. job: the id from the request that started it (Jobs.cs). Returns the job's last state, or null when it could not be read: a single failed
// question does not end the window (the copy goes on), only about 10 s without any answer, or a job the server does not know.
// patience: a job that ends within so many ms shows no window at all.
async function jobProgress(title, job, goes, patience = 0) {
  const url = `/api/job/${job}`;
  for (const until = Date.now() + patience; Date.now() < until;) {
    try { const st = await api(url); if (st.finished) return st; } catch { break; } // the loop below deals with it
    await new Promise((r) => setTimeout(r, 60));
  }
  let shown = null, box = null, line = null, last = null; // the window, its content, the line at the bottom, the last state
  const draw = () => {
    if (!last) return;
    // a job that counts the bytes inside the file being copied goes by bytes (a big video moves the bar), else by files
    const st = last, bytes = st.bytes + (st.currentBytes || 0);
    const checking = st.checking && t('Sprawdzanie kopii: {0} z {1}', nf.format(st.processed), nf.format(st.total));
    if (line) {
      const text = line.firstElementChild, all = nf.format(st.total);
      text.textContent = checking || goes(nf.format(st.processed), all);
      text.dataset.w = checking ? '' : goes(all, all); // the line keeps its width while the number grows
    }
    if (!box) return;
    const pct = st.currentBytes != null && st.totalBytes ? 100 * Math.min(1, bytes / st.totalBytes)
      : st.total ? 100 * st.processed / st.total : 0;
    const fill = box.querySelector('#alpFill');
    const again = pct < parseFloat(fill.style.width || 0); // the copies are checked, now they go: from the start, not sliding back
    fill.style.transition = again ? 'none' : '';
    fill.style.width = pct.toFixed(1) + '%';
    if (again) fill.getBoundingClientRect(); // the width is taken over before the smooth moving is on again
    box.querySelector('#alpText').textContent = checking
      || t('{0} z {1}', nf.format(st.processed), zPlikow(st.total)) + ' · ' + t('{0} z {1}', fmtSize(bytes), fmtSize(st.totalBytes));
    box.querySelector('#alpCur').textContent = st.current || '';
  };
  const lineOff = () => { if (line) line.remove(); line = null; toastPlace(); };
  const lineOn = () => {
    line = document.createElement('div');
    line.className = 'toast';
    line.innerHTML = `<span class="keepw"></span><button type="button">${esc(t('Pokaż'))}</button>`;
    line.lastElementChild.addEventListener('click', () => { lineOff(); open(); });
    $('#runs').append(line);
    draw();
    toastPlace();
  };
  const open = () => {
    shown = dialog({
      title,
      body: `<div class="alp"><div class="alp-bar"><div id="alpFill"></div></div>
        <p id="alpText">${esc(t('Przygotowanie…'))}</p><p class="muted" id="alpCur"></p></div>`,
      buttons: [{ label: t('Przerwij'), value: 'cancel' }],
      init: (body) => { box = body.firstElementChild; draw(); },
    });
    shown.then((v) => {
      box = null;
      if (v === false) lineOn(); // Esc
      if (v !== 'cancel') return;
      fire(url + '/cancel');
      toast(t('Przerywanie po bieżącym pliku…'));
    });
  };
  open();
  for (let misses = 0; ;) {
    let st;
    try { st = await api(url); misses = 0; } catch (err) {
      if (err.status !== 404 && ++misses < 10) { await new Promise((r) => setTimeout(r, 1000)); continue; }
      clientLog('postęp operacji: ' + err.message);
      shown.close('done');
      lineOff();
      showError(t('Nie udało się odczytać postępu. Operacja mogła się skończyć albo nadal trwa w tle.'));
      poll(); // whatever was moved meanwhile leaves the grid
      return null;
    }
    last = st;
    draw();
    if (st.finished) {
      shown.close('done'); // no-op when the window was closed already
      lineOff();
      return st;
    }
    await new Promise((r) => setTimeout(r, 300));
  }
}

const errorLine = (res) => (res.error ? `<p class="err">${esc(res.error)}</p>` : '');
function failedList(failed) {
  return failed && failed.length
    ? `<p>${esc(t('Nie udało się ({0}):', failed.length))}</p><ul>${failed.map((f) => `<li>${esc(f.name)} — ${esc(f.error)}</li>`).join('')}</ul>`
    : '';
}
