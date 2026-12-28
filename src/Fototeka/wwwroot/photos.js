'use strict';
// Photos view: toolbar, filters, AI search, grid, selection, favourites / marks, rotate (calendar: calnav.js, menu: ctxmenu.js).

// ---------------------------------------------------------------- photos view: toolbar
function initSeg(id, attr, key, onChange, prefKey = key) {
  const seg = $(id);
  const sync = () => { for (const b of seg.children) b.classList.toggle('active', b.dataset[attr] === S[key]); };
  seg.addEventListener('click', (e) => {
    const b = e.target.closest('button');
    if (!b) return;
    S[key] = b.dataset[attr];
    setPref(prefKey, S[key]);
    sync();
    onChange();
  });
  sync();
}
initSeg('#groupSeg', 'group', 'group', () => renderPhotos(), 'group2');
// "Auto" follows the calendar navigator: all years (or only whole years chosen there) → by year; a chosen year,
// month(s) or day(s) → by month
function groupNow() {
  if (S.group !== 'auto') return S.group;
  const ps = periodsOf(S.period);
  return S.cal.level === 'years' && ps.every((P) => P.m == null) ? 'year' : 'month';
}
initSeg('#orderSeg', 'order', 'order', () => renderPhotos());
// Kind tiles are switches: any mix of Zdjęcia / Filmy / Zrzuty ekranu / Inne — in the Zdjęcia tab (S.kind) and, on
// their own, on the map (S.mapKind). A choice is 'all' or the chosen kinds in KINDS order joined with commas
// ("img,other"); a single kind is the same string as before (saved albums still work). The map's older choice "mine"
// (without Inne and screenshots) is photos + videos.
const KINDS = ['img', 'vid', 'shot', 'other'];
const KIND_NAMES = { img: t('zdjęcia'), vid: t('filmy'), shot: t('zrzuty ekranu'), other: t('Inne') };
function kindSet(k = S.kind) {
  if (!k || k === 'all') return new Set(KINDS);
  if (k === 'mine') return new Set(['img', 'vid']);
  return new Set(k.split(',').filter((x) => KINDS.includes(x)));
}
function kindStr(set) { const a = KINDS.filter((x) => set.has(x)); return a.length === 0 || a.length === KINDS.length ? 'all' : a.join(','); }
// "zdjęcia + filmy", or '' for everything
const kindText = (k) => (!k || k === 'all' ? '' : [...kindSet(k)].map((x) => KIND_NAMES[x]).join(' + '));

// One group of kind switches. Click: on / off (the last one stays on, no empty view); Ctrl+click: only this one;
// "Wszystko": everything; from "Wszystko" a click starts a new choice. Returns the function that redraws the buttons.
function initKindSeg(id, key, onChange) {
  const seg = $(id);
  const sync = () => {
    const v = S[key], set = kindSet(v);
    for (const b of seg.children) b.classList.toggle('active', b.dataset.kind === 'all' ? v === 'all' : v !== 'all' && set.has(b.dataset.kind));
  };
  seg.addEventListener('click', (e) => {
    const b = e.target.closest('button');
    if (!b) return;
    const k = b.dataset.kind;
    let next;
    if (k === 'all') next = 'all';
    else if (e.ctrlKey) next = k;
    else {
      const set = S[key] === 'all' ? new Set() : kindSet(S[key]);
      if (set.has(k)) set.delete(k); else set.add(k);
      if (!set.size) return;
      next = kindStr(set);
    }
    if (next === S[key]) return;
    S[key] = next;
    setPref(key, next);
    sync();
    onChange();
  });
  S[key] = kindStr(kindSet(S[key])); // a stored value from an older version is cleaned up
  sync();
  return sync;
}
const syncKindSeg = initKindSeg('#kindSeg', 'kind', () => { S.dirty.map = S.dirty.cal = true; renderPhotos(); });
function setKind(k) { S.kind = k; setPref('kind', k); syncKindSeg(); }
initSeg('#dupModeSeg', 'dupmode', 'dupMode', () => { dupSel.clear(); computeDups(); renderDups(); }, 'dupMode2');

const playerSel = $('#playerSel');
playerSel.value = S.player;
playerSel.addEventListener('change', () => { S.player = playerSel.value; setPref('player', S.player); });
api('/api/players').then((r) => {
  S.vlc = r.vlc;
  S.vlcEmbed = !!(r.embed && window.chrome && window.chrome.webview); // videos play in the window through VLC
  if (!r.vlc) {
    playerSel.querySelector('[value=vlc]').disabled = true;
    playerSel.querySelector('[value=vlc]').textContent = t('w VLC (nie zainstalowano)');
    if (S.player === 'vlc') { S.player = 'default'; playerSel.value = 'default'; }
  }
}).catch(() => {});

// The slider goes from TILE_MIN to the biggest size for the window (tileMax) on a log scale: each step makes the tiles
// the same share bigger, so the small sizes don't shrink into a corner of the slider now that it reaches much further.
const tileSize = $('#tileSize');
const TILE_POS = +tileSize.max; // slider positions 0…TILE_POS
const tileToPos = (v) => Math.round(TILE_POS * Math.log(v / TILE_MIN) / Math.log(tileMax() / TILE_MIN));
const posToTile = (pos) => TILE_MIN * Math.pow(tileMax() / TILE_MIN, pos / TILE_POS);
function syncTileSlider() {
  tileSize.value = Math.min(TILE_POS, tileToPos(tileNow()));
}
syncTileSlider();
function setTile(v) {
  S.tile = Math.round(Math.min(tileMax(), Math.max(TILE_MIN, v)));
  syncTileSlider();
  setPref('tile', S.tile);
  // the photo at the top of the window stays there; already the biggest / smallest, or the same columns: nothing moves
  vgridLayout(false);
}
tileSize.addEventListener('input', () => setTile(posToTile(+tileSize.value)));
// Ctrl + wheel over the photos = the size slider (up = bigger). A mouse notch is two slider steps; a touchpad pinch
// (also Ctrl + wheel, in small deltas) adds up to steps. The page itself never zooms (WebView2 zoom is off).
let wheelZoom = 0;
$('#photoScroll').addEventListener('wheel', (e) => {
  if (!e.ctrlKey) return;
  e.preventDefault();
  wheelZoom += e.deltaMode ? e.deltaY * 40 : e.deltaY;
  const steps = Math.trunc(wheelZoom / 50);
  if (!steps) return;
  wheelZoom -= steps * 50;
  if (zoFromGrid(steps, e)) return; // already the smallest: on into months (zoomout.js)
  // each step about 6 % bigger / smaller (a notch ~13 %), at least 10 px
  const now = tileNow(), n = Math.min(3, Math.abs(steps)), dir = -Math.sign(steps);
  let v = now * Math.pow(1.0625, dir * n);
  if (Math.abs(v - now) < 10 * n) v = now + dir * 10 * n;
  // squares: only a new number of columns changes the picture, so a notch goes on to the next size that gives one
  if (S.shape === 'square') {
    const cols = vgridCols(now), max = tileMax();
    while (vgridCols(v) === cols && v + dir * 10 >= TILE_MIN && v + dir * 10 <= max) v += dir * 10;
  }
  setTile(v);
}, { passive: false });

$('#filterClear').addEventListener('click', () => { S.filter = null; renderPhotos(); });

// search + filters
let qTimer = 0;
$('#q').addEventListener('input', () => {
  clearTimeout(qTimer);
  // the AI search asks the server: wait until typing pauses
  qTimer = setTimeout(() => { setQuery($('#q').value); renderPhotos(); }, aiOn() ? 400 : 150);
});
function setQuery(text) {
  S.qRaw = text.trim();
  S.q = norm(S.qRaw);
}

// ---------------------------------------------------------------- AI search (what is in the picture)
// Results come from the server (/api/ai/search) best match first. The grid shows the clear matches — those close to the
// best score — at most 100 at a time; "Pokaż więcej" widens both limits. Other filters (kind, favourites, dates…) still apply.
const AI_STEP = 100, AI_SPREAD = 0.04, AI_WEAK = 0.275;
const aiReady = () => !!(S.aiModel && S.aiModel.ready);
const aiOn = () => S.ai && aiReady();
const aiActive = () => aiOn() && !!S.qRaw;
// the failure of the AI search for the text shown now ('' when none, or when it belongs to another text)
const aiErrNow = () => (S.aiErrQ === S.qRaw ? S.aiErr : '');
let aiSeq = 0, aiTimer = 0;
let aiPendingQ = null;  // text of the request on its way
let aiSkipFetch = null; // text whose failure the next render shows instead of asking again at once
let aiLastPick = null;  // what the grid shows now (the AI bar is refreshed with it)
function syncAiBtn() {
  const m = S.aiModel;
  $('#aiBtn').classList.toggle('on', aiOn());
  $('#aiBtn').classList.toggle('busy', !!(m && m.phase === 'downloading'));
  $('#q').placeholder = aiOn() ? t('Co na zdjęciu? np. góry, plaża, kot') : t('Szukaj pliku lub folderu…');
}
syncAiBtn();
function aiSwitched() {
  syncAiBtn();
  if (S.qRaw) { S.dirty.map = S.dirty.cal = true; renderPhotos(); }
}
$('#aiBtn').addEventListener('click', async () => {
  if (!aiReady()) { await aiOffer(); $('#q').focus(); return; }
  S.ai = !S.ai;
  setPref('ai', S.ai);
  aiSwitched();
  $('#q').focus();
});

// The model (~225 MB) is downloaded once, only when the user agrees (AiModel.cs); then AI search works offline.
const aiMB = () => Math.round((S.aiModel ? S.aiModel.total : 224494780) / 1e6);
let aiModelTimer = 0;
function aiModelShow(m) {
  const was = aiReady();
  S.aiModel = m;
  clearTimeout(aiModelTimer);
  if (m.phase === 'downloading') aiModelTimer = setTimeout(aiModelLoad, 700);
  syncAiBtn();
  if (typeof aiModelCard === 'function') aiModelCard();
  if (!was && m.ready) { S.ai = true; setPref('ai', true); aiSwitched(); toast(t('Model AI pobrany. Wyszukiwanie AI działa.')); }
  else if (was && !m.ready) aiSwitched();
  else if (m.phase === 'idle' && m.error && !aiErrShown) { aiErrShown = true; showError(new Error(m.error)); }
}
let aiErrShown = false;
function aiModelLoad() { return api('/api/ai/model').then(aiModelShow).catch(() => {}); }
async function aiModelPost(path) {
  aiErrShown = false;
  try { aiModelShow(await post(path, {})); } catch (err) { showError(err); }
}
aiModelLoad();
async function aiOffer() {
  const m = S.aiModel;
  if (m && m.phase === 'downloading') { toast(t('Pobieranie modelu AI… {0}%', m.progress)); return; }
  const go = await dialog({
    title: t('Wyszukiwanie AI'),
    body: `<p>${esc(t('Wyszukiwanie AI szuka po tym, co jest na zdjęciu, np. góry, plaża, kot.'))}</p>
      <p>${esc(t('Potrzebny jest model AI (ok. {0} MB). Fototeka pobierze go raz z GitHuba, a potem wyszukiwanie działa bez internetu. Twoje zdjęcia nigdzie nie są wysyłane.', aiMB()))}</p>`,
    buttons: [
      { label: t('Nie teraz'), value: false },
      { label: t('Pobierz model ({0} MB)', aiMB()), value: true, primary: true },
    ],
  });
  if (go) aiModelPost('/api/ai/model/download');
}
$('#aiMore').addEventListener('click', () => { S.aiMore++; renderPhotos(); });

function sameHits(a, b) {
  if (!a || !b || a.size !== b.size) return false;
  for (const [id, score] of a) if (b.get(id) !== score) return false;
  return true;
}

// Asks the server for the matches of q. The same text asked again (photos reloaded, index growing) keeps the scroll
// position, "Pokaż więcej" and the selection; the grid is drawn again only when the matches really changed.
async function aiFetch(q) {
  const seq = ++aiSeq;
  clearTimeout(aiTimer);
  aiPendingQ = q;
  if (S.aiErrQ === q) { S.aiErr = ''; S.aiErrQ = null; } // asking again: "Szukam…" instead of the old failure
  let r = null, err = '';
  try { r = await api('/api/ai/search?q=' + encodeURIComponent(q)); } catch (e) { err = e.message || String(e); }
  if (seq !== aiSeq) return; // a newer query was typed meanwhile
  aiPendingQ = null;
  if (!aiActive() || S.qRaw !== q) return; // the text changed or AI search was switched off: nothing to show
  if (err) {
    if (S.aiQ === q) return; // a refresh of results already shown: keep them
    // errors are not kept: the failure is shown once, a later render (or the same text typed again) asks again
    S.aiErr = err;
    S.aiErrQ = q;
    aiSkipFetch = q;
  } else {
    if (r.needModel) { aiModelLoad(); return; } // the model was deleted meanwhile: back to file-name search
    const fresh = S.aiQ !== q;
    const hits = new Map(r.hits);
    const same = !fresh && sameHits(S.aiHits, hits);
    S.aiHits = hits;
    S.aiState = r.state || null;
    S.aiQ = q;
    S.aiErr = '';
    S.aiErrQ = null;
    if (fresh) { S.aiMore = 0; $('#photoScroll').scrollTop = 0; } // a new search starts at its best match
    // photos still being indexed: look again in a while, results grow as the index does
    if (S.aiState && S.aiState.running) aiTimer = setTimeout(() => { if (aiActive() && S.qRaw === q) aiFetch(q); }, 8000);
    if (same) { renderAiBar(aiLastPick); return; } // only the indexing progress changed
  }
  S.dirty.cal = true;
  if (S.view === 'photos') renderPhotos(); else { S.dirty.photos = true; if (S.view === 'cal') renderCurrent(); }
}

// Best first; only the clear matches (close to the best score), at most AI_STEP per "Pokaż więcej" click.
function aiPick(list) {
  const H = S.aiHits;
  const sorted = list.slice().sort((a, b) => H.get(b.id) - H.get(a.id));
  if (!sorted.length) return { shown: sorted, more: false, weak: false };
  const top = H.get(sorted[0].id), weak = top < AI_WEAK;
  // nothing clearly matches (e.g. no such photos): a few of the closest are enough
  const cut = top - AI_SPREAD - 0.015 * S.aiMore, limit = (weak ? 30 : AI_STEP) * (1 + S.aiMore);
  let n = 0;
  while (n < sorted.length && n < limit && H.get(sorted[n].id) >= cut) n++;
  return { shown: sorted.slice(0, Math.max(n, 1)), more: n < sorted.length, weak };
}

function renderAiBar(pick) {
  const on = aiActive();
  $('#aiBar').hidden = !on;
  $('#groupSeg').hidden = $('#orderSeg').hidden = on; // results are ordered by match, not by date
  if (!on) return;
  const st = S.aiState;
  const idx = st && st.running ? ` · <span title="${esc(t('Nowe zdjęcia są przeglądane w tle; wyniki odświeżą się same'))}">${esc(t('indeksowanie: {0} z {1}', nf.format(st.done), nf.format(st.total)))}</span>` : '';
  let text;
  const err = aiErrNow();
  if (err) text = `✨ ${esc(err)}`;
  else if (S.aiQ !== S.qRaw) text = '✨ ' + esc(t('Szukam…'));
  else {
    const q = `<b>${esc(S.qRaw)}</b>`;
    text = '✨ ' + (!pick || !pick.shown.length ? t('Brak wyników dla „{0}”', q)
      : pick.weak ? t('Nic wyraźnie nie pasuje do „{0}” — to najbliższe wyniki, od najlepszego', q)
        : t('Najlepiej pasujące do „{0}”, od najlepszego', q));
  }
  $('#aiText').innerHTML = text + idx;
  $('#aiMore').hidden = !(pick && pick.more);
}
$('#favBtn').addEventListener('click', () => {
  S.favOnly = !S.favOnly;
  $('#favBtn').classList.toggle('on', S.favOnly);
  S.dirty.map = S.dirty.cal = true;
  renderPhotos();
});

function fillCameraFilter() {
  const counts = new Map();
  for (const p of S.photos) counts.set(p.c || '', (counts.get(p.c || '') || 0) + 1);
  const cams = [...counts].filter(([c]) => c).sort((a, b) => b[1] - a[1]);
  const sel = $('#fCam');
  sel.innerHTML = `<option value="">${esc(t('dowolny'))}</option>`
    + cams.map(([c, n]) => `<option value="${esc(c)}">${esc(c)} (${nf.format(n)})</option>`).join('')
    + (counts.get('') ? `<option value="__none">${esc(t('bez informacji'))} (${nf.format(counts.get(''))})</option>` : '');
  if (![...sel.options].some((o) => o.value === S.f.cam)) S.f.cam = '';
  sel.value = S.f.cam;
}

// ---------------------------------------------------------------- files that can't be shown
// p.np: an empty (0 bytes) or damaged file, or a format Windows can't open (NoPreview.cs, or a tile that failed here).
// They stay in the grid and in every count; "tylko bez podglądu" in Filtry finds them, and is there only when they exist.
const noPreviewItems = () => S.photos.filter((p) => p.np);
function syncNoPreview() {
  const n = noPreviewItems().length;
  $('#fNoPrevRow').hidden = !n && !S.f.noprev; // while it is on, it can be switched off
  $('#fNoPrevN').textContent = `(${nf.format(n)})`;
  $('#dupBadN').textContent = n ? ` (${nf.format(n)})` : '';
}
/** Marks what can't be shown. A year / month card or the filter that shows such files is drawn again. */
function markNoPreview(items) {
  const fresh = items.filter((p) => p && !p.np);
  if (!fresh.length) return;
  for (const p of fresh) p.np = true;
  syncNoPreview();
  if (S.f.noprev) renderPhotos(); else zoRefresh();
  if (S.dupMode === 'bad') { computeDups(); if (S.view === 'dups') renderDups(); }
}
let noPreviewRun = 0;
async function loadNoPreview() {
  const run = ++noPreviewRun, gen = S.loadGen;
  try {
    let st = await post('/api/nopreview/start');
    while (!st.ready) {
      await new Promise((r) => setTimeout(r, 1500));
      if (run !== noPreviewRun || gen !== S.loadGen) return;
      st = await api('/api/nopreview');
    }
    if (run === noPreviewRun && gen === S.loadGen) markNoPreview(st.ids.map((id) => S.byId.get(id)));
  } catch (err) { clientLog('pliki bez podglądu: ' + (err && err.message || err)); }
}
// The line above the grid with the filter on. Only empty files are offered for selecting: there is nothing in them to
// save. A damaged one may still be rescued, and one in an unknown format may be fine.
function renderNoPreviewBar() {
  $('#npBar').hidden = !S.f.noprev;
  if (!S.f.noprev) return;
  const n = S.list.length, empty = S.list.filter((p) => !p.s).length;
  $('#npText').textContent = `${nf.format(n)} ${plural(n, 'plik bez podglądu', 'pliki bez podglądu', 'plików bez podglądu')}`
    + (empty ? ' · ' + t('w tym puste: {0}', nf.format(empty)) : '');
  $('#npEmpty').hidden = !empty;
}
$('#npEmpty').addEventListener('click', () => { clearSel(); selectItems(S.list.filter((p) => !p.s), true); updateSelBar(); });

function readFilters() {
  S.f = {
    cam: $('#fCam').value,
    gps: $('#fGps').value,
    from: $('#fFrom').value,
    to: $('#fTo').value,
    motion: $('#fMotion').checked,
    noexif: $('#fNoExif').checked,
    noprev: $('#fNoPrev').checked,
  };
  const n = Object.values(S.f).filter(Boolean).length;
  $('#filtersBadge').textContent = n ? n : '';
  syncNoPreview();
  renderPhotos();
}
for (const id of ['#fCam', '#fGps', '#fFrom', '#fTo', '#fMotion', '#fNoExif', '#fNoPrev']) $(id).addEventListener('change', readFilters);
const NO_FILTERS = { cam: '', gps: '', from: '', to: '', motion: false, noexif: false, noprev: false };
// the inputs and the badge of "Filtry" follow S.f
function syncFilterInputs() {
  const F = S.f;
  $('#fCam').value = F.cam; $('#fGps').value = F.gps; $('#fFrom').value = F.from; $('#fTo').value = F.to;
  $('#fMotion').checked = F.motion; $('#fNoExif').checked = F.noexif; $('#fNoPrev').checked = F.noprev;
  $('#filtersBadge').textContent = Object.values(F).filter(Boolean).length || '';
  syncNoPreview();
}
// "Filtry" back to nothing (inputs, state, badge); the caller draws the grid
function resetFilters() {
  S.f = { ...NO_FILTERS };
  syncFilterInputs();
}
$('#fClear').addEventListener('click', () => { resetFilters(); renderPhotos(); });

// "Pokaż zdjęcia z widocznego obszaru" on the map: the grid shows exactly what the map counted — the area with the
// map's own choice of files; the Zdjęcia-tab kind, favourites, search, filters and calendar period are switched off.
function applyMapFilter(f) {
  if (S.kind !== 'all') setKind('all');
  S.favOnly = false; $('#favBtn').classList.remove('on');
  clearTimeout(qTimer); // a search still being typed must not come back
  $('#q').value = ''; setQuery('');
  resetFilters();
  S.period = null; S.cal.level = 'years';
  S.filter = f;
  S.dirty.photos = S.dirty.cal = true;
  setView('photos');
  $('#photoScroll').scrollTop = 0;
}

// Kind (Wszystko / Zdjęcia / Filmy / Zrzuty ekranu / Inne) and the favourites switch: used by the grid, the map and the
// calendar, so a count shown there matches the grid it opens.
// Screenshots / internet pictures are not mixed into photos / videos; the user's own "Inne" category wins over everything.
function kindOf(p) { return p.o ? 'other' : p.ss ? 'shot' : p.v ? 'vid' : 'img'; }
const kindSets = new Map(); // choice → Set (asked for every photo)
// p is of one of the kinds of the choice k (S.kind, S.mapKind, a map area's kind)
function kindHas(k, p) {
  if (!k || k === 'all') return true;
  let set = kindSets.get(k);
  if (!set) kindSets.set(k, set = kindSet(k));
  return set.has(kindOf(p));
}
const kindOk = (p) => kindHas(S.kind, p) && (!S.favOnly || p.f);
// "only screenshots, favourites, „beach”" — shown on the calendar while such a filter is on, or ''
function kindNote() {
  const parts = limitParts();
  return parts.length ? t('Tylko: {0} (przyciski w zakładce Zdjęcia)', parts.join(', ')) : '';
}

// What hides photos right now, for "Filtr: …" under the calendar: kinds, favourites, the search text, the Filtry popover
// and an area from the map.
function limitParts() {
  const F = S.f, parts = [];
  if (S.kind && S.kind !== 'all') { const ks = kindSet(S.kind); parts.push(...KINDS.filter((k) => ks.has(k)).map((k) => KIND_NAMES[k])); }
  if (S.favOnly) parts.push(t('ulubione'));
  if (S.qRaw) parts.push(`„${S.qRaw}”`);
  if (F.cam || F.gps || F.from || F.to || F.motion || F.noexif || F.noprev) parts.push(t('filtry'));
  if (S.filter) parts.push(t('obszar z mapy'));
  return parts;
}

// Everything that narrows the grid now, one entry each: its name and how to switch it off. off() changes only S (so the
// empty grid can count what would be left without it); filtersOff() also brings the page's own buttons and inputs along.
function activeFilters() {
  const F = S.f, out = [];
  const add = (label, off) => out.push({ label, off });
  const field = (name, label) => { if (F[name]) add(label, () => { S.f = { ...S.f, [name]: NO_FILTERS[name] }; }); };
  if (S.qRaw) add(t('Szukane: „{0}”', S.qRaw), () => setQuery(''));
  if (S.kind !== 'all') add(capFirst(t('tylko {0}', kindText(S.kind))), () => { S.kind = 'all'; });
  if (S.favOnly) add(t('Tylko ulubione'), () => { S.favOnly = false; });
  field('cam', t('Aparat: {0}', F.cam === '__none' ? t('bez informacji') : F.cam));
  field('gps', capFirst(F.gps === 'yes' ? t('tylko z GPS') : t('tylko bez GPS')));
  field('from', t('Od {0}', F.from && fmtDate(F.from, false)));
  field('to', t('Do {0}', F.to && fmtDate(F.to, false)));
  field('motion', capFirst(t('tylko zdjęcia ruchome')));
  field('noexif', capFirst(t('tylko bez daty EXIF')));
  field('noprev', capFirst(t('tylko bez podglądu')));
  if (S.filter) add(t('Obszar z mapy'), () => { S.filter = null; });
  return out;
}
function filtersOff(list) {
  clearTimeout(qTimer); // a search still being typed must not come back
  for (const f of list) f.off();
  setKind(S.kind);
  $('#favBtn').classList.toggle('on', S.favOnly);
  $('#q').value = S.qRaw;
  syncFilterInputs();
  S.dirty.map = S.dirty.cal = true;
  renderPhotos();
}
/** How many items the grid would show with one of the filters off (P: only in that period). */
function countWithout(f, P) {
  const { kind, favOnly, q, qRaw, f: F, filter } = S;
  try {
    f.off();
    const list = calItems();
    return P ? list.reduce((n, p) => n + (inPeriod(p, P) ? 1 : 0), 0) : list.length;
  } finally { Object.assign(S, { kind, favOnly, q, qRaw, f: F, filter }); }
}

function filtered() {
  const f = S.filter, F = S.f, ai = aiActive(), q = ai ? '' : S.q;
  const hits = ai ? (S.aiQ === S.qRaw && S.aiHits) || new Map() : null; // AI: only what the server found for this text
  return S.photos.filter((p) => {
    if (!kindOk(p)) return false;
    if (q && !p._s.includes(q)) return false; // _s: normalized name + folder (loadPhotos)
    if (hits && !hits.has(p.id)) return false;
    if (F.cam && (F.cam === '__none' ? p.c : p.c !== F.cam)) return false;
    if (F.gps === 'yes' && p.la == null) return false;
    if (F.gps === 'no' && p.la != null) return false;
    if (F.from && p.day < F.from) return false;
    if (F.to && p.day > F.to) return false;
    if (F.motion && !p.mp) return false;
    if (F.noexif && p.e) return false;
    if (F.noprev && !p.np) return false;
    if (f && f.type === 'bounds') {
      const [s, w, n, e] = f.b;
      if (p.la == null || p.la < s || p.la > n || p.lo < w || p.lo > e || (f.year && p.y !== f.year)) return false;
      if (!kindHas(f.kind, p)) return false;
    }
    return true;
  });
}

// what the grid shows without a chosen period: the calendar counts exactly these, so a day opens as many as it says
function calItems() {
  if (!aiActive()) return filtered();
  return S.aiQ === S.qRaw ? aiPick(filtered()).shown : [];
}

function sortList(list) {
  const dir = S.order === 'asc' ? 1 : -1;
  return list.slice().sort((a, b) => (a.t < b.t ? -dir : a.t > b.t ? dir : a.n.localeCompare(b.n)));
}

// ---------------------------------------------------------------- photos view: grid
// Text of the empty grid: why nothing is shown.
function photosEmptyText(ai, pick, base, P) {
  if (!S.photos.length) return t('Brak zdjęć ani filmów w wybranych folderach.'); // no folder at all: welcomeEmptyHtml (library.js)
  const err = ai && aiErrNow();
  // the server's message usually says it already ("Wyszukiwanie AI nie działa: …")
  if (err) return err.startsWith(t('Wyszukiwanie AI nie działa: {0}', '')) ? err : t('Wyszukiwanie AI nie działa: {0}', err);
  if (ai && !pick) return t('Szukam zdjęć, na których widać „{0}”…', S.qRaw);
  if (S.kind === 'other' && !S.photos.some((p) => p.o)) return /* only "Inne" chosen, and it is empty */ t('Kategoria „Inne” jest pusta. Zaznacz zdjęcia (np. rachunki, dokumenty) i kliknij „🗂 Do Inne” na dolnym pasku, wybierz to z menu pod prawym przyciskiem albo naciśnij I w podglądzie.');
  if (S.favOnly && !S.photos.some((p) => p.f)) return t('Nie masz jeszcze ulubionych — kliknij ♡ na kafelku albo F w podglądzie.');
  if (P && base.length) return t('Brak zdjęć z okresu: {0}. Prawy klik w kalendarzu cofa poziom wyżej.', periodText(P));
  return ''; // only the filters: photosEmptyHtml says it
}

// The empty grid with filters on: why nothing is shown, each filter with its own ✕ and one button for all of them.
let emptyFilters = []; // the filters behind the ✕ buttons drawn now
function photosEmptyHtml(ai, pick, base, P) {
  const text = photosEmptyText(ai, pick, base, P);
  // the AI search is still looking (or failed): the filters are not the reason
  emptyFilters = S.photos.length && !(ai && !pick) ? activeFilters() : [];
  const n = emptyFilters.length;
  if (!n) return esc(text || t('Brak zdjęć'));
  const { from, to } = S.f, swapped = from && to && from > to;
  let head = text ? `<span>${esc(text)}</span>` : `<b>${esc(n > 1 ? t('Żadne zdjęcie nie pasuje do {0} filtrów', n) : t('Żadne zdjęcie nie pasuje do filtra'))}</b>`;
  let hint = '';
  if (swapped) {
    head = `<b>${et('Data „od” jest późniejsza niż „do”')}</b>`;
    hint = t('Od {0}', fmtDate(from, false)) + ' · ' + t('Do {0}', fmtDate(to, false));
  } else if (n > 1) {
    // the filter whose removal brings back the most
    let best = null, most = 0;
    for (const f of emptyFilters) { const c = countWithout(f, P); if (c > most) { most = c; best = f; } }
    if (best) hint = t('Bez filtra „{0}” byłoby tu: {1}.', best.label, plikow(most));
  }
  return `<div class="empty-f">${head}${hint ? `<span>${esc(hint)}</span>` : ''}`
    + `<div>${emptyFilters.map((f, i) => `<button type="button" class="chip-btn" data-foff="${i}" title="${et('Usuń filtr')}">${esc(f.label)} ✕</button>`).join('')}</div>`
    + `<div>${swapped ? `<button type="button" class="primary" data-fswap>${et('Zamień daty')}</button>` : ''}`
    + `<button type="button"${swapped ? '' : ' class="primary"'} data-fall>${et('Wyczyść filtry')}</button></div></div>`;
}
$('#photoEmpty').addEventListener('click', (e) => {
  const b = e.target.closest('button');
  if (!b) return;
  if (b.dataset.foff != null) filtersOff([emptyFilters[+b.dataset.foff]]);
  else if (b.hasAttribute('data-fall')) filtersOff(emptyFilters);
  else if (b.hasAttribute('data-fswap')) { S.f = { ...S.f, from: S.f.to, to: S.f.from }; filtersOff([]); }
});

function renderPhotos() {
  S.dirty.cal = true; // the calendar counts what passes the same search and filters
  // a hidden grid cannot be laid out (no width): draw it when the view is shown again
  if (S.view !== 'photos') { S.dirty.photos = true; return; }
  S.dirty.photos = false;
  updateAlbumBtn(); // "📁 Utwórz album" is shown with the favourites filter (albums.js)
  const empty = $('#photoEmpty');
  // calendar navigator counts everything that passes the other filters; the grid shows the chosen period
  const ai = aiActive();
  if (ai && S.aiQ !== S.qRaw) {
    if (aiSkipFetch === S.qRaw) aiSkipFetch = null; // this render shows the failure; the next one asks again
    else if (aiPendingQ !== S.qRaw) aiFetch(S.qRaw); // shows "Szukam…" until the answer comes
  }
  const pick = ai && S.aiQ === S.qRaw ? aiPick(filtered()) : null;
  const base = ai ? (pick ? pick.shown : []) : sortList(filtered());
  aiLastPick = pick;
  renderAiBar(pick);
  renderCalNav(base);
  const P = S.period;
  const list = P ? base.filter((p) => inPeriod(p, P)) : base;
  S.list = list;
  if (typeof zoRefresh === 'function') zoRefresh(); // months / years cards, when shown (zoomout.js)

  // selection only keeps what is visible, so actions never touch hidden files
  const visible = new Set(list.map((p) => p.id));
  for (const id of [...S.sel]) if (!visible.has(id)) S.sel.delete(id);
  S.lastSel = -1;
  updateSelBar();
  renderNoPreviewBar();

  $('#filterChip').hidden = !S.filter;
  if (S.filter) $('#filterText').textContent = t('Obszar z mapy') + (S.filter.year ? ` (${S.filter.year})` : '') + (kindText(S.filter.kind) ? ' · ' + t('tylko {0}', kindText(S.filter.kind)) : '');
  $('#periodChip').hidden = !P;
  if (P) $('#periodText').textContent = periodText(P);

  if (!list.length) {
    vgridClear();
    empty.hidden = false;
    if (!S.photos.length && !S.roots.length) empty.innerHTML = welcomeEmptyHtml();
    else empty.innerHTML = photosEmptyHtml(ai, pick, base, P);
    return;
  }
  empty.hidden = true;

  const group = ai ? 'none' : groupNow(); // AI results: one list, best match first
  const keyOf = group === 'year' ? (p) => String(p.y)
    : group === 'month' ? (p) => p.t.slice(0, 7)
      : () => '';
  const titleOf = (k, p) => (group === 'year' ? k : group === 'month' ? `${MONTHS[p.m - 1]} ${p.y}` : '');

  vgridSet(list, keyOf, titleOf, group === 'none'); // grid.js: draws only the rows near the visible area
}

$('#photoGrid').addEventListener('click', (e) => {
  const gck = e.target.closest('.gck');
  if (gck) { selectGroup(VG.groups[+gck.dataset.g]); return; }
  const el = e.target.closest('.tile');
  if (!el) return;
  const i = +el.dataset.i;
  const p = S.list[i];
  if (e.target.closest('.fav')) { setFav([p], !p.f); return; }
  if (e.shiftKey && S.lastSel >= 0) { rangeSel(S.lastSel, i); return; }
  if (e.target.closest('.ck') || e.ctrlKey || e.metaKey) { toggleSel(i); return; }
  openItem(S.list, i);
});

// ---------------------------------------------------------------- selection
function tileEls(id) { return document.querySelectorAll(`.tile[data-id="${id}"]`); }
// Many items at once (select all, favourites of a big selection): one pass over the tiles instead of a page
// search per item — with thousands of photos the per-item search froze the window for seconds.
function eachTile(ids, fn) {
  if (ids.size <= 16) { for (const id of ids) for (const el of tileEls(id)) fn(el, id); return; }
  for (const el of document.querySelectorAll('.tile[data-id]')) { const id = +el.dataset.id; if (ids.has(id)) fn(el, id); }
}
function selectItems(items, on) {
  const ids = new Set();
  for (const p of items) { if (on) S.sel.add(p.id); else S.sel.delete(p.id); ids.add(p.id); }
  eachTile(ids, (el) => el.classList.toggle('selected', on));
}

function setSel(p, on) {
  if (on) S.sel.add(p.id); else S.sel.delete(p.id);
  for (const el of tileEls(p.id)) el.classList.toggle('selected', on);
}
function toggleSel(i) {
  const p = S.list[i];
  setSel(p, !S.sel.has(p.id));
  S.lastSel = i;
  updateSelBar();
}
function rangeSel(a, b) {
  const [lo, hi] = a < b ? [a, b] : [b, a];
  selectItems(S.list.slice(lo, hi + 1), true); // one pass over the tiles (Shift+click across thousands)
  S.lastSel = b;
  updateSelBar();
}
// ○ in a month / year header: the whole group; when all of it is selected already, the click unselects it
function selectGroup(g) {
  if (!g) return;
  selectItems(S.list.slice(g.start, g.end), vgGroupSel(g) !== 2);
  updateSelBar();
}
function clearSel() {
  const ids = new Set(S.sel);
  S.sel.clear();
  eachTile(ids, (el) => el.classList.remove('selected'));
  S.lastSel = -1;
  updateSelBar();
}
function selectedItems() { return S.list.filter((p) => S.sel.has(p.id)); }

function updateSelBar() {
  const items = selectedItems();
  const n = items.length;
  $('#selBar').hidden = !n;
  toastPlace();
  document.body.classList.toggle('selecting', n > 0);
  vgridSyncChecks(); // ○ / – / ✓ of the month / year headers
  if (!n) return;
  // every text keeps the room of its longest form (app.css .keepw): the buttons stay where they are while selecting
  keepText('#selInfo', t('Zaznaczono {0} ({1})', plikow(n), fmtSize(items.reduce((a, p) => a + p.s, 0))),
    t('Zaznaczono {0} ({1})', plikow(+'8'.repeat(String(S.list.length).length)), '8888 MB'));
  const either = (sel, on, a, b) => keepText(sel, on ? a : b, on ? b : a);
  either('#selFav', items.every((p) => p.f), t('♡ Usuń z ulubionych'), t('♥ Do ulubionych'));
  either('#selShot', items.every((p) => p.ss), t('📷 To zdjęcia'), t('▭ To zrzuty ekranu'));
  either('#selOther', items.every((p) => p.o), t('🗂 Usuń z Inne'), t('🗂 Do Inne'));
}

function keepText(sel, text, longest) {
  $(sel).textContent = text;
  $(sel).dataset.w = longest;
}

$('#selClear').addEventListener('click', clearSel);
$('#selFav').addEventListener('click', () => { const items = selectedItems(); setFav(items, !items.every((p) => p.f)); });
$('#selShot').addEventListener('click', () => { const items = selectedItems(); setShot(items, !items.every((p) => p.ss)); });
$('#selOther').addEventListener('click', () => { const items = selectedItems(); setOther(items, !items.every((p) => p.o)); });
$('#selTrash').addEventListener('click', () => trashItems(selectedItems()));
$('#selCopy').addEventListener('click', () => transfer(selectedItems(), false));
$('#selMove').addEventListener('click', () => transfer(selectedItems(), true));

async function transfer(items, move) {
  if (!items.length) return;
  let dest;
  try { dest = (await post('/api/pickdest')).path; } catch (err) { showError(err); return; }
  if (!dest) return;
  if (move) {
    const ok = await dialog({
      title: t('Przenieść pliki?'),
      body: `<p>${esc(t('{0} {1} do:', plikow(items.length), plural(items.length, 'zostanie przeniesiony', 'zostaną przeniesione', 'zostanie przeniesionych')))}</p><ul><li>${esc(dest)}</li></ul><p class="muted">${esc(t('Pliki o tej samej nazwie w folderze docelowym nie zostaną nadpisane — nowe dostaną dopisek (2), (3)…'))}</p>`,
      buttons: [{ label: t('Anuluj'), value: false }, { label: t('Przenieś'), value: true, primary: true }],
    });
    if (!ok) return;
  }
  // runs in the background with a progress window and "Przerwij" (Transfer.cs)
  let job;
  try { job = (await post('/api/transfer', { ids: items.map((p) => p.id), dest, move })).job; } catch (err) { showError(err); return; }
  const res = await jobProgress(move ? t('Przenoszenie do: {0}', dest) : t('Kopiowanie do: {0}', dest), job);
  if (!res) return;
  if (res.rescan) poll(); else removeLocal(res.removed, res.gen);
  if (!move) clearSel();
  if (res.error || res.cancelled || res.failed.length) {
    const title = res.cancelled ? (move ? t('Przenoszenie przerwane') : t('Kopiowanie przerwane'))
      : move ? t('Przenoszenie zakończone') : t('Kopiowanie zakończone');
    dialog({
      title,
      body: `<p>${move ? t('Przeniesiono: {0}.', `<b>${plikow(res.done)}</b>`) : t('Skopiowano: {0}.', `<b>${plikow(res.done)}</b>`)}</p>`
        + (res.error ? `<p class="err">${esc(res.error)}</p>` : '') + failedList(res.failed),
      buttons: [{ label: 'OK', value: true, primary: true }],
    });
  } else toast(move ? t('Przeniesiono {0} do {1}', plikow(res.done), dest) : t('Skopiowano {0} do {1}', plikow(res.done), dest));
}

async function trashItems(items) {
  if (!items.length) return;
  if (!(items.length === 1 && S.noAskDelete)) {
    const one = items.length === 1;
    let noAsk = null;
    const ok = await dialog({
      init: (body) => { noAsk = body.querySelector('#dlgNoAsk'); },
      title: one ? t('Usunąć plik?') : t('Usunąć {0}?', plikow(items.length)),
      body: `<p>${esc(one ? t('„{0}” trafi do Kosza Windows.', items[0].n) : t('{0} ({1}) {2} do Kosza Windows.', plikow(items.length), fmtSize(items.reduce((a, p) => a + p.s, 0)), plural(items.length, 'trafi', 'trafią', 'trafi')))}</p>`
        + `<p class="muted">${esc(t('Pliki można przywrócić z Kosza.'))}</p>`
        + (one ? `<label class="check"><input type="checkbox" id="dlgNoAsk"> ${esc(t('Nie pytaj więcej przy usuwaniu pojedynczych plików (do zamknięcia programu)'))}</label>` : ''),
      buttons: [{ label: t('Anuluj'), value: false }, { label: t('Usuń do Kosza'), value: true, danger: true }],
    });
    if (!ok) return;
    if (one && noAsk && noAsk.checked) S.noAskDelete = true;
  }
  let res;
  try { res = await post('/api/trash', { ids: items.map((p) => p.id) }); } catch (err) { showError(err); return; }
  removeLocal(res.removed, res.gen);
  if (res.rescan) poll(); // some files were no longer where the list had them: the rescan shows where they are
  if (res.failed && res.failed.length) dialog({ title: t('Nie wszystko usunięto'), body: failedList(res.failed), buttons: [{ label: 'OK', value: true, primary: true }] });
  else toast(t('Usunięto do Kosza: {0}', plikow(res.done)));
}

// ---------------------------------------------------------------- marks: favourites, screenshots, "Inne"
// Screenshots: manual correction of the automatic detection. "Inne": the user's own category (receipts, documents…).
// grid: the mark decides what the grid shows now (the items leave / join it). map: the map's "Pokaż" choice uses it.
const byKind = () => S.kind !== 'all' || !!(S.filter && kindText(S.filter.kind)); // the grid is narrowed by kind
const MARKS = {
  fav: {
    url: '/api/fav', prop: 'f', cls: 'isfav', map: false,
    grid: () => S.favOnly,
    msg: (on, n) => (n < 2 ? '' : on ? t('Dodano do ulubionych: {0}', plikow(n)) : t('Usunięto z ulubionych: {0}', plikow(n))),
  },
  shot: {
    url: '/api/screenshot', prop: 'ss', cls: 'isshot', map: true,
    grid: byKind,
    msg: (on, n) => (on ? t('Oznaczono jako zrzut ekranu: {0}', plikow(n)) : t('Oznaczono jako zdjęcie: {0}', plikow(n))),
  },
  other: {
    url: '/api/other', prop: 'o', cls: 'isother', map: true,
    grid: byKind,
    msg: (on, n) => (on ? t('Przeniesiono do „Inne”: {0}', plikow(n)) : t('Usunięto z „Inne”: {0}', plikow(n))),
  },
};

async function setMark(kind, items, on) {
  if (!items.length) return;
  // what each item was before: true / false, or null = a screenshot / photo recognised automatically
  const before = kind === 'fav' ? null : items.map((p) => [p.id, kind === 'other' ? !!p.o : p.sm ? !!p.ss : null]);
  if (!await applyMark(kind, items, on)) return;
  const msg = MARKS[kind].msg(on, items.length);
  if (msg) toast(msg, before && { label: t('Cofnij'), run: () => undoMark(kind, before) });
}
/** Every item back to exactly what it was. By id: the list may have been loaded again meanwhile. */
async function undoMark(kind, before) {
  for (const was of [true, false, null]) {
    const items = before.filter(([, v]) => v === was).map(([id]) => S.byId.get(id)).filter(Boolean);
    if (items.length && !await applyMark(kind, items, was)) return;
  }
  toast(t('Cofnięto'));
}
/** Saves the mark and shows it everywhere; false when it could not be saved. */
async function applyMark(kind, items, on) {
  const m = MARKS[kind];
  let r;
  try { r = await post(m.url, { ids: items.map((p) => p.id), on }); } catch (err) { showError(err); return false; }
  if (kind === 'shot') {
    // the server answers with the resulting marks (automatic detection + manual correction)
    const byId = new Map(r.items.map((x) => [x.id, x]));
    for (const p of items) {
      const x = byId.get(p.id);
      if (x) { p.ss = x.ss; p.sm = x.sm; }
    }
  } else for (const p of items) p[m.prop] = on;
  eachTile(new Set(items.map((p) => p.id)), (el, id) => {
    const set = !!S.byId.get(id)?.[m.prop];
    el.classList.toggle(m.cls, set);
    if (kind === 'fav') { const b = el.querySelector('.fav'); if (b) b.textContent = set ? '♥' : '♡'; }
  });
  updateSelBar();
  if (!lb.hidden && items.includes(LB.list[LB.i])) renderLbInfo();
  S.dirty.cal = true; // the calendar counts by kind and favourites
  if (m.map && S.mapKind !== 'all') { S.dirty.map = true; S.mapKeepView = true; }
  if (m.grid()) {
    // drawn now only when the grid is on screen; under the preview it waits until the preview closes
    if (S.view === 'photos' && lb.hidden) renderPhotos(); else S.dirty.photos = true;
  } else if (kind === 'fav') updateAlbumBtn();
  return true;
}
function setFav(items, on) { return setMark('fav', items, on); }
function setShot(items, on) { return setMark('shot', items, on); }
function setOther(items, on) { return setMark('other', items, on); }

// ---------------------------------------------------------------- rotate
async function rotateItem(p, dir, force = false) {
  if (p.v) return;
  let r;
  try { r = await post(`/api/rotate/${p.id}?dir=${dir}${force ? '&force=true' : ''}`); } catch (err) { showError(err); return; }
  if (r.needsReencode) {
    const ok = await dialog({
      title: t('Obrót wymaga ponownego zapisu'),
      body: `<p>${esc(t('To zdjęcie nie ma znacznika orientacji EXIF, więc nie da się go obrócić bez ponownej kompresji JPEG.'))}</p><p class="muted">${esc(t('Zostanie zapisane w jakości 95% (różnica zwykle niewidoczna). Metadane zostaną zachowane.'))}</p>`,
      buttons: [{ label: t('Anuluj'), value: false }, { label: t('Obróć mimo to'), value: true, primary: true }],
    });
    if (ok) rotateItem(p, dir, true);
    return;
  }
  Object.assign(p, r.item);
  if (r.gen > S.gen) S.gen = r.gen; // two photos turned at once: the answers may come in the other order
  // the turned file is no longer identical to its copies (Duplikaty would offer it and the server refuse)
  if (S.hash) S.hash.groups = S.hash.groups.map((ids) => ids.filter((id) => id !== p.id));
  computeDups(S.view === 'dups');
  if (S.view === 'dups') renderCurrent();
  for (const el of tileEls(p.id)) {
    el.querySelector('img.big')?.remove(); // the sharp version of a big tile: made again, turned
    delete el.dataset.sharp;
    const img = el.querySelector('img'); img.classList.remove('ok'); img.src = thumbUrl(p);
  }
  vgridSharpenSoon();
  if (!lb.hidden && LB.list[LB.i] === p) { lbShowTurned(p); renderLbInfo(); }
}
