'use strict';
// Albums: the "Albumy" tab (covers), an open album, and adding photos to one from the grid. Two kinds on one list:
// - photos the user picked by hand: the server remembers which files belong to the album (PhotoAlbums.cs), nothing is copied;
// - ✦: a saved view (smart.js) that grows by itself. What the user added to it or took out by hand is remembered too, and
//   goes before what the view matches.
//
// An open album uses the grid of "Zdjęcia" (S.view stays 'photos'), without the left panel and the toolbars: only its
// photos, none of the filters chosen there. Everything about "Zdjęcia" (filters, period, folders, search, selection, the
// place in the grid) waits in photosWere until any other view is opened (setView, library.js).
//
// "Pokaż zdjęcia z widocznego obszaru" on the map opens the same way, as an album ✦ that is not on the list (openArea): it
// belongs to "Mapa" and leaving it goes back there.
//
// S.album: null | { id, name, view (✦) or null, ids: Set of photo ids, add: ids added by hand (✦ with an AI search), miss };
//          an area of the map: { area: { b: [s, w, n, e], year, kind }, name, view }, no id and no ids: S.filter does the choosing

let pickedList = []; // { id, name, ids: [photo id…], missing }; ✦ also: view, out: [photo id…]; ids are then those added by hand
let pickedErr = ''; // why the list could not be read ('' = it was)

const inAlbum = (p) => !S.album || !!S.album.area || S.album.ids.has(p.id);
const albumTab = () => (S.album.area ? 'map' : 'albums'); // the tab an open album belongs to
const albumOf = (id) => pickedList.find((a) => a.id === id);

/** The lists as the server has them now; true when the open album changed (the grid is then drawn again by the caller). */
function pickedTake(r) {
  const was = S.album && JSON.stringify(albumOf(S.album.id));
  pickedList = [...r.albums, ...r.views];
  pickedErr = '';
  if (!was) return false;
  const a = albumOf(S.album.id);
  if (!a) { setView('albums'); return false; }
  if (JSON.stringify(a) === was) return false;
  S.album = pickedOpen(a);
  return true;
}

async function pickedLoad() {
  try { return pickedTake(await api('/api/picked')); } catch (err) { pickedErr = err.message || String(err); return false; }
}
function pickedDraw(changed) {
  if (changed) renderPhotos();
  albumsDraw();
}
/** Photos were deleted or moved out of the library: what is missing now? */
function pickedLost(ids) {
  if (pickedList.some((a) => a.ids.some((id) => ids.has(id)))) pickedLoad().then(pickedDraw);
}

/** A change on the server; its answer (null = failed, already told) and the list drawn anew. */
async function pickedDo(what, body) {
  let r;
  try { r = await post('/api/picked' + what, body); } catch (err) {
    showError(err);
    if (err.status !== 409) pickedLoad().then(pickedDraw);
    return null;
  }
  pickedDraw(pickedTake(r));
  return r;
}
const pickedUndo = (token, msg) => ({ label: t('Cofnij'), run: async () => { if (await pickedDo('/undo', { token })) toast(msg); } });

// ---------------------------------------------------------------- what is in an album
let marksGen = 0; // favourites, screenshots, "Inne" changed (photos.js)
let aiSeen = null; // the last AI album: its matches, for its cover ({ q, hits, gen })
let itemsMemo = { key: [], of: new Map() };
/** The photos of an album; null = not known (✦ with an AI search that was not asked yet). Kept until something it depends on changes. */
function albumItems(a) {
  const key = [S.photos, pickedList, S.aiHits, S.aiQ, aiSeen, marksGen];
  if (key.some((x, i) => x !== itemsMemo.key[i])) itemsMemo = { key, of: new Map() };
  let items = itemsMemo.of.get(a.id);
  if (items === undefined) {
    const mine = a.ids.map((id) => S.byId.get(id)).filter(Boolean);
    if (!a.view) items = mine;
    else if ((items = viewItems(a.view))) items = byHand(items, a.ids, a.out);
    itemsMemo.of.set(a.id, items);
  }
  return items;
}
/** What a view matches, without the photos taken out by hand and with those added. */
function byHand(items, add, out) {
  const gone = new Set(out), r = items.filter((p) => !gone.has(p.id)), has = new Set(r.map((p) => p.id));
  for (const id of add) { const p = S.byId.get(id); if (p && !has.has(id)) r.push(p); }
  return r;
}

const isAi = (v) => !!(v && v.ai && v.q);
function pickedOpen(a) {
  const A = { id: a.id, name: a.name, view: a.view || null, ids: new Set(), add: isAi(a.view) ? a.ids : [], miss: a.missing };
  albumFill(A);
  return A;
}
/** The ids of an open album. AI: all that may be in it; the matches themselves come from the search (gridItems). */
function albumFill(A = S.album) {
  const a = albumOf(A.id);
  if (!a) return;
  A.ids = new Set((isAi(a.view) ? byHand(viewItems({ ...a.view, ai: false, q: '' }), a.ids, a.out) : albumItems(a)).map((p) => p.id));
}

// ---------------------------------------------------------------- opening and closing
// what of S belongs to "Zdjęcia" and must not leak into an album, or be lost in it
const PHOTOS_STATE = ['kind', 'favOnly', 'q', 'qRaw', 'ai', 'aiQ', 'aiHits', 'aiMore', 'aiState', 'aiErr', 'aiErrQ', 'f', 'filter', 'period', 'fold', 'sel'];
let photosWere = null;
let photosPlace = null; // where in the grid "Zdjęcia" was left (gridPlace, zoomout.js)

function openAlbum(id) {
  const a = albumOf(id);
  if (!a) return;
  if (!lb.hidden) closeLightbox(); // from the message after adding a photo in the preview
  if (isAi(a.view) && !aiReady()) { aiOffer(); return; } // its photos can't be found without the model
  setView('photos', a);
}

/** The photos of a part of the map, exactly those the map counted there: its own year and kinds, none of the filters of "Zdjęcia". */
const areaView = (area) => ({ kind: 'all', fav: false, q: '', ai: false, f: {}, period: null, fold: null, area });
function openArea(area) { setView('photos', { area, view: areaView(area), name: t('Zdjęcia z obszaru mapy'), add: [], miss: 0 }); }

/** From setView only. */
function enterAlbum(a) {
  clearTimeout(qTimer); // a search still being typed
  if ($('#q').value.trim() !== S.qRaw) setQuery($('#q').value);
  if (ZO.level) zoClose(); // years / months cards: an album opens as photos
  vgridUnpin();
  photosWere = { gen: S.loadGen, cal: { ...S.cal } };
  for (const k of PHOTOS_STATE) photosWere[k] = S[k];
  aiForget();
  applyViewState(a.area ? { ...a.view, ai: S.ai } : isAi(a.view) ? { ai: true, q: a.view.q } : { ai: S.ai });
  S.aiMore = 0;
  S.period = null;
  S.sel = new Set();
  S.lastSel = -1;
  S.album = a.area ? a : pickedOpen(a);
  S.dirty.photos = true;
}

/** "Zdjęcia" as it was before the album was opened. From setView only. */
function leaveAlbum() {
  if (!S.album) return;
  if (ZO.level) zoClose();
  vgridUnpin();
  if (aiActive() && S.aiQ === S.qRaw) aiSeen = { q: S.aiQ, hits: S.aiHits, gen: S.loadGen };
  aiForget();
  S.album = null;
  const { gen, cal, ...was } = photosWere;
  Object.assign(S, was);
  Object.assign(S.cal, cal);
  if (gen !== S.loadGen) S.aiQ = null; // the library was read again: the search too
  for (const id of [...S.sel]) if (!S.byId.has(id)) S.sel.delete(id);
  S.lastSel = -1;
  syncAiBtn();
  S.dirty.photos = S.dirty.cal = true;
  if (aiActive() && S.aiState && S.aiState.running) aiFetch(S.qRaw);
}

/** Albums hidden in Personalizacja: nothing of them may stay on. */
function albumsHidden() {
  $('#addPop').hidden = true;
  if (S.album || S.view === 'albums') setView('photos');
}

/** The bar of an open album (whereSync, where.js). */
function albumBar() {
  const A = S.album;
  $('#albumBar').hidden = !A;
  $('#areaMake').hidden = !A || !A.area || !S.list.length;
  if (!A) return;
  $('#albBack').textContent = '← ' + (A.area ? t('Mapa') : t('Albumy'));
  $('#albMore').hidden = !!A.area;
  if (A.area) {
    const { year, kind } = A.area;
    $('#albName').textContent = $('#albName').title = A.name;
    $('#albRange').textContent = $('#albRange').title = [year ? t('rok {0}', year) : t('wszystkie lata'), kindText(kind) && t('tylko {0}', kindText(kind))].filter(Boolean).join(' · ');
    $('#albumMiss').hidden = true;
    return;
  }
  const about = A.view ? t('✦ nowe dochodzą same') + ` (${viewAbout(A.view)})` : '';
  $('#albName').textContent = $('#albName').title = (A.view ? '✦ ' : '') + A.name;
  $('#albRange').textContent = $('#albRange').title = [ssRange(S.period ? gridItems() : S.list), about].filter(Boolean).join(' · ');
  $('#albumMiss').hidden = !A.miss;
  $('#albumMiss').textContent = capFirst(missText(A.miss));
}

async function showMissing() {
  const a = S.album;
  if (!a) return;
  let list;
  try { list = await api('/api/picked/missing?id=' + encodeURIComponent(a.id)); } catch (err) { showError(err); return; }
  const more = list.length - 200;
  const out = await dialog({
    title: t('W albumie brakuje: {0}', plikow(list.length)),
    body: `<p>${et('Tych plików nie ma teraz w Fototece. Zostały przeniesione lub usunięte poza nią, dysk jest odłączony albo ich folder nie jest już na liście folderów. Gdy wrócą na miejsce, same pokażą się w albumie.')}</p>`
      + `<ul>${list.slice(0, 200).map((p) => `<li>${esc(p)}</li>`).join('')}${more > 0 ? `<li>+${nf.format(more)}</li>` : ''}</ul>`,
    buttons: [{ label: t('Zamknij'), value: false }, { label: t('Wyjmij brakujące z albumu'), value: true }],
  });
  if (!out) return;
  const r = await pickedDo('/forget', { id: a.id });
  if (r) toast(t('Wyjęto z albumu: {0}', plikow(r.done)), r.token && pickedUndo(r.token, t('Przywrócono w albumie: {0}', plikow(r.done))));
}

// ---------------------------------------------------------------- adding and taking out
async function addToAlbum(id, items) {
  const sel = isSelection(items);
  const a = albumOf(id), has = a && a.view && albumFace(a).ids; // only the page knows what a view matches
  if (has) items = items.filter((p) => !has.has(p.id));
  const r = has && !items.length ? { id, done: 0 } : await pickedDo('/add', { id, ids: items.map((p) => p.id) });
  if (r) pickedAdded(r, sel);
}
function pickedAdded(r, sel) {
  const a = albumOf(r.id);
  if (!a) return;
  if (sel) clearSel();
  toast(r.done ? t('Dodano do albumu „{0}”: {1}', a.name, plikow(r.done)) : t('Te zdjęcia już są w albumie „{0}”', a.name),
    S.album && S.album.id === a.id ? null : { label: t('Otwórz album'), run: () => openAlbum(a.id) });
  albumsDraw();
}

async function takeOut(items) {
  items = items.filter(inAlbum);
  if (!S.album || !items.length) return;
  const r = await pickedDo('/remove', { id: S.album.id, ids: items.map((p) => p.id) });
  if (!r) return;
  selectItems(items, false);
  updateSelBar();
  toast(t('Wyjęto z albumu: {0}. Pliki zostają na dysku.', plikow(r.done)), r.token && pickedUndo(r.token, t('Przywrócono w albumie: {0}', plikow(r.done))));
}

const albumNamed = (name) => pickedList.find((a) => a.name.toLocaleLowerCase() === name.trim().toLocaleLowerCase());
/** view: the album is made from what is in view (items), and may go on taking in what matches it (✦). */
async function newAlbum(items, view = null) {
  const sel = !view && isSelection(items);
  const about = view && viewAbout(view);
  let input = null, grow = null;
  const shown = dialog({
    title: items.length ? t('Stwórz album') : t('Nowy album'),
    body: `<p>${view ? t('Z tego, co teraz widać: {0} ({1}). Pliki nie są kopiowane.', `<b>${esc(countText(items))}</b>`, esc(about))
      : items.length ? t('Trafi do niego: {0}. Pliki nie są kopiowane, zostają na swoim miejscu.', `<b>${plikow(items.length)}</b>`)
        : et('Zdjęcia dodasz później: zaznacz je i kliknij „Dodaj do albumu…” na górze.')}</p>
      <label class="field">${et('Nazwa albumu')}<input type="text" id="paName" maxlength="80" spellcheck="false"></label><p class="muted al-same" id="paSame"></p>`
      + (view ? `<label class="check al-grow"><input type="checkbox" id="paGrow"><span>${et('Dodawaj nowe pasujące zdjęcia')}<small>${esc(t('Album będzie rósł sam, gdy przybędzie zdjęć: {0}.', about))}</small></span></label>` : ''),
    buttons: [{ label: t('Anuluj'), value: false }, { label: t('Stwórz album'), value: true, primary: true }],
    init: (body) => {
      input = body.querySelector('#paName');
      grow = body.querySelector('#paGrow');
      const name = capFirst(view ? about.replace(/[„”]|✨|📁 /g, '').trim() : S.period ? periodText(S.period) : '').slice(0, 80);
      input.value = name && !albumNamed(name) ? name : t('Nowy album');
      const hint = () => {
        const old = albumNamed(input.value), more = items.length && !(grow && grow.checked); // photos can go to an album that is there; a view can't
        body.querySelector('#paSame').textContent = !old ? '' : more ? t('Album „{0}” już istnieje. Zdjęcia zostaną do niego dodane.', old.name) : t('Album „{0}” już istnieje.', old.name);
        $('#modalActs .primary').disabled = !!old && !more;
      };
      input.addEventListener('input', hint);
      if (grow) grow.addEventListener('change', hint);
      hint();
      input.focus();
      input.select();
    },
  });
  if (!(await shown) || !input) return;
  const name = input.value.trim(), old = albumNamed(name);
  if (!name) return;
  if (old) { addToAlbum(old.id, items); return; }
  const r = await pickedDo('', grow && grow.checked ? { name, view } : { name, ids: items.map((p) => p.id) });
  if (!r) return;
  if (sel) clearSel();
  toast(t('Stworzono album „{0}”', name), { label: t('Otwórz album'), run: () => openAlbum(r.id) });
}

/** "＋ Stwórz album" above the photos: from what is in view. With photos selected it is "Dodaj do albumu (8)…". */
function makeAlbum() {
  closePops();
  const v = currentView();
  if (viewText(v) === t('Wszystko')) toast(t('Zaznacz zdjęcia albo wybierz np. rok, folder lub ulubione.'));
  else if (!S.list.length) toast(t('Nie ma tu zdjęć, z których można zrobić album.'));
  else newAlbum(S.list.slice(), v);
}
$('#makeBtn').addEventListener('click', (e) => { if (S.sel.size) addPopToggle(e); else makeAlbum(); });
// the same for an area of the map: always a new album, of what is selected or of all of it
$('#areaMake').addEventListener('click', () => {
  if (S.sel.size) newAlbum(selectedItems()); else newAlbum(S.list.slice(), { ...S.album.view, period: S.period });
});

async function renameAlbum(id) {
  const a = albumOf(id);
  if (!a) return;
  let input = null;
  const shown = dialog({
    title: t('Zmień nazwę albumu'),
    body: `<label class="field">${et('Nazwa albumu')}<input type="text" id="paName" maxlength="80" spellcheck="false"></label>`,
    buttons: [{ label: t('Anuluj'), value: false }, { label: t('Zmień nazwę'), value: true, primary: true }],
    init: (body) => { input = body.querySelector('#paName'); input.value = a.name; input.focus(); input.select(); },
  });
  if (!(await shown) || !input) return;
  const name = input.value.trim();
  if (name && name !== a.name) await pickedDo('/rename', { id, name }); // a taken name: the server says so
}

async function deleteAlbum(id) {
  const a = albumOf(id);
  if (!a) return;
  const items = albumItems(a);
  const ok = await dialog({
    title: t('Usunąć album „{0}”?', a.name),
    body: `<p>${et('Z listy zniknie tylko album. Zdjęcia z niego zostaną na dysku.')}</p>${items && items.length ? `<p class="muted">${esc(countText(items))}</p>` : ''}`,
    buttons: [{ label: t('Anuluj'), value: false }, { label: t('Usuń album'), value: true, danger: true }],
  });
  const r = ok && await pickedDo('/delete', { id });
  if (r) toast(t('Usunięto album „{0}”. Zdjęcia zostają na dysku.', a.name), pickedUndo(r.token, t('Przywrócono album „{0}”', a.name)));
}

/** The photos of an album ✦ with an AI search, asked for when they are not known yet; null = failed or none (already told). */
async function aiAlbumItems(a) {
  const q = a.view.q.trim();
  toast(t('Szukam…'));
  try {
    const r = await api('/api/ai/search?q=' + encodeURIComponent(q));
    if (r.needModel) { aiModelLoad(); return null; }
    aiSeen = { q, hits: new Map(r.hits), gen: S.loadGen };
  } catch (err) { showError(err); return null; }
  albumsDraw(); // its cover too
  const items = albumItems(a) || [];
  if (!items.length) toast(t('Brak wyników dla „{0}”', q));
  return items.length ? items : null;
}

/** "⋯" on a cover (also its right click) and beside the name of an open album. */
function albumMenu(id, x, y) {
  const a = albumOf(id);
  if (!a) return;
  // an open album: its grid (or what is selected in it), as the button above the photos does. A cover: the whole album
  const open = S.album && S.album.id === id, show = open ? ssSource().list : ssPlayable(sortList(albumItems(a) || []));
  // to a folder, e.g. on a pendrive: always the whole album. Copying only: from a menu of an album, moving its files off their
  // folders would be easy to do by mistake (user 2026-12-30)
  const files = (open && isAi(a.view) ? gridItems() : albumItems(a)) || [];
  const ask = !open && isAi(a.view) && aiReady() && !albumItems(a); // not searched since the start: when chosen
  const run = {
    show: async () => {
      const items = ask && await aiAlbumItems(a);
      if (!ask || items) ssStart(open ? null : { list: ask ? ssPlayable(sortList(items)) : show, name: a.name });
    },
    copy: async () => { const items = ask ? await aiAlbumItems(a) : files; if (items) copyTo(items, a.name); },
    name: () => renameAlbum(id),
    del: () => deleteAlbum(id),
  };
  ctxShow(a.name, [
    ...((ask || show.length) && !partHidden('slideshow') ? [{ act: 'show', ic: '▶', label: t('Pokaz slajdów') }] : []),
    ...(ask || files.length ? [{ act: 'copy', ic: '📁', label: t('Kopiuj do…'), tip: t('Powstanie folder o nazwie albumu. Oryginały zostają na miejscu.') }, null] : []),
    { act: 'name', ic: '✎', label: t('Zmień nazwę…') },
    { act: 'del', ic: '🗑', label: t('Usuń album…'), danger: true },
  ], x, y);
  CTX = { run: (act) => run[act]() };
}

const albumMenuAt = (id, btn) => { const r = btn.getBoundingClientRect(); albumMenu(id, r.left, r.bottom + 4); };

// ---------------------------------------------------------------- the covers
let faceMemo = { of: null, faces: new Map() };
/** items (null = not known), ids, up to 4 photos for the cover (from the whole album, not four of one day). */
function albumFace(a) {
  const items = albumItems(a);
  if (faceMemo.of !== itemsMemo.of) faceMemo = { of: itemsMemo.of, faces: new Map() };
  let f = faceMemo.faces.get(a.id);
  if (!f) {
    const good = (items || []).filter((p) => !p.np);
    const cover = good.length < 4 ? good.slice(0, 1) : [0, 1, 2, 3].map((i) => good[Math.floor(i * good.length / 4)]);
    f = { items, ids: items && new Set(items.map((p) => p.id)), cover, text: items ? countText(items) : '' };
    faceMemo.faces.set(a.id, f);
  }
  return f;
}
const thumbImg = (p) => `<img src="${thumbUrl(p)}" data-id="${p.id}" alt="" loading="lazy" decoding="async">`;
const missText = (n) => t('brakuje: {0}', plikow(n));

function cardHtml(a) {
  const f = albumFace(a), sub = [f.text, a.missing && missText(a.missing)].filter(Boolean).join(', ');
  return `<div class="alb-card"><button type="button" class="alb-open" data-album="${esc(a.id)}" title="${esc(a.name)}${a.view ? '&#10;' + esc(viewText(a.view)) : ''}">`
    + `<span class="alb-cv${f.cover.length === 4 ? ' four' : ''}">${f.cover.map(thumbImg).join('') || (a.view ? '✦' : '🖼')}</span><b>${a.view ? '✦ ' : ''}${esc(a.name)}</b>`
    + `<small>${[sub, a.view && t('nowe dochodzą same')].filter(Boolean).map(esc).join('<br>')}</small></button>`
    + `<button type="button" class="alb-more" data-more="${esc(a.id)}" title="${et('Więcej')}" aria-label="${esc(t('Więcej'))}: ${esc(a.name)}" aria-haspopup="menu">⋯</button></div>`;
}

function albumsDraw() {
  if (!$('#addPop').hidden) addPopDraw();
  if (S.view !== 'albums') return;
  const box = $('#albCards'), n = selectedItems().length;
  const html = pickedErr ? `<p class="err">${et('Nie udało się wczytać albumów.')} ${esc(pickedErr)}</p>`
    : pickedList.map(cardHtml).join('')
      + `<div class="alb-card"><button type="button" class="alb-open" data-new><span class="alb-cv plus">＋</span><b>${n ? et('Stwórz album z zaznaczonych') : et('Nowy album')}</b><small>${esc(n ? t('{0} z zakładki „Zdjęcia”', plikow(n)) : t('zdjęcia dodasz później'))}</small></button></div>`;
  if (box.drawn === html && box.firstChild) return; // nothing new: the covers are not loaded again
  // drawn again: the keyboard stays where it was
  const el = document.activeElement, had = el && box.contains(el) ? { ...el.dataset } : null;
  box.innerHTML = box.drawn = html;
  if (had) [...box.querySelectorAll('button')].find((b) => Object.keys(had).length && Object.keys(had).every((k) => b.dataset[k] === had[k]))?.focus({ preventScroll: true });
}

$('#albCards').addEventListener('click', (e) => {
  const b = e.target.closest('button');
  if (!b) return;
  if (b.dataset.more) albumMenuAt(b.dataset.more, b);
  else if (b.dataset.album) openAlbum(b.dataset.album);
  else newAlbum(selectedItems());
});
$('#albCards').addEventListener('contextmenu', (e) => {
  e.preventDefault();
  const b = e.target.closest('.alb-card')?.querySelector('[data-album]');
  if (b) albumMenu(b.dataset.album, e.clientX, e.clientY);
});
// a picture that can't be shown: another photo of the album takes its place
$('#albCards').addEventListener('error', (e) => {
  const p = S.byId.get(+e.target.dataset.id);
  if (!p || p.v) { e.target.classList.add('none'); return; }
  markNoPreview([p]);
  marksGen++;
  albumsDraw();
}, true);
$('#albScroll').addEventListener('scroll', closeCtx, { passive: true });
$('#albBack').addEventListener('click', () => setView(albumTab()));
$('#albMore').addEventListener('click', (e) => { if (S.album) albumMenuAt(S.album.id, e.currentTarget); });
$('#albumMiss').addEventListener('click', showMissing);

// ---------------------------------------------------------------- "Dodaj do albumu…", "Wyjmij z albumu"
// In "Zdjęcia" the only button is the one above the photos. An open album has no toolbar, so there it is on the bar at the bottom.
const makeTip = $('#makeBtn').title;
let addBtn = null; // the one the list was opened with; null = opened from a menu (addPopAt)…
let addFor = null; // …and then the photos to add; null = the selected ones
const addItems = () => addFor || selectedItems();
let addDigits = 0;
let photoBarsFit = () => {}; // main.js: how much of the two toolbars fits
/** The selection changed (updateSelBar, photos.js). */
function albumsSel() {
  $('#addAnchor').hidden = !S.album;
  $('#selOut').hidden = !S.album || !!S.album.area;
  $('#selAdd').textContent = S.album && S.album.area ? t('Dodaj do albumu…') : t('Dodaj do innego albumu…');
  const n = S.sel.size;
  // the room of the longest number the library can give: nothing moves while selecting. Written also while nothing is
  // selected: the toolbar must know how wide the button will be (photoBarsFit, main.js)
  const digits = String(S.photos.length).length, most = nf.format(+'8'.repeat(digits));
  keepText('#makeAdd', t('Dodaj do albumu ({0})…', nf.format(n)), t('Dodaj do albumu ({0})…', most));
  keepText('#makeAddS', t('Do albumu ({0})…', nf.format(n)), t('Do albumu ({0})…', most));
  if (digits !== addDigits) { addDigits = digits; photoBarsFit(); }
  $('#makeBtn').title = n ? `${t('Dodaj do albumu…')}\n${$('#selAdd').title}` : makeTip;
  if (!S.sel.size && !addFor) $('#addPop').hidden = true; else if (!$('#addPop').hidden) addPopDraw();
}
function addPopDraw() {
  const items = addItems();
  $('#addPop').innerHTML = `<div class="sm-h">${esc(t('Dodaj do albumu: {0}', plikow(items.length)))} <small>${et('pliki zostają na miejscu')}</small></div>`
    + (pickedErr ? `<p class="err">${et('Nie udało się wczytać albumów.')} ${esc(pickedErr)}</p>` : `<button class="primary al-new" data-to="">＋ ${et('Nowy album…')}</button>`
      + pickedList.filter((a) => !S.album || a.id !== S.album.id).map((a) => {
        const f = albumFace(a), has = f.ids ? items.reduce((n, p) => n + (f.ids.has(p.id) ? 1 : 0), 0) : 0;
        const note = has === items.length ? t('już w tym albumie') : has ? t('{0} już w albumie', nf.format(has)) : '';
        return `<button class="al-open" data-to="${esc(a.id)}" title="${esc(a.name)}"><span class="al-cv">${f.cover.length ? thumbImg(f.cover[0]) : a.view ? '✦' : '🖼'}</span><b>${a.view ? '✦ ' : ''}${esc(a.name)}</b><span>${f.items ? nf.format(f.items.length) : ''}</span>${note ? `<small>${esc(note)}</small>` : ''}</button>`;
      }).join(''));
}
async function addPopToggle(e) {
  e.stopPropagation();
  const pop = $('#addPop');
  if (!pop.hidden) { pop.hidden = true; return; }
  addBtn = e.currentTarget;
  addFor = null;
  closePops(pop); // one popover at a time
  if (pickedErr) await pickedLoad();
  addPopDraw();
  // under the button above the photos, over the one at the bottom; as high as there is room for
  addBtn.parentElement.append(pop);
  const r = addBtn.getBoundingClientRect();
  pop.style.maxHeight = Math.min(430, addBtn === $('#selAdd') ? r.top - 60 : innerHeight - r.bottom - 20) + 'px';
  pop.hidden = false;
  popFit(pop);
}
/** The same list for the given photos, at the place of a menu: right click on a photo, "Więcej" in the preview. */
function addPopAt(items, x, y) {
  // after the click that chose it in the menu: that click would close it at once
  setTimeout(async () => {
    const pop = $('#addPop'), at = $('#addAt');
    closePops();
    if (pickedErr) await pickedLoad();
    addBtn = null;
    addFor = items;
    addPopDraw();
    at.append(pop);
    pop.style.maxHeight = Math.min(430, innerHeight - 16) + 'px';
    at.style.left = x + 'px';
    at.style.top = '0px';
    pop.hidden = false;
    at.style.top = Math.max(8, Math.min(y, innerHeight - pop.offsetHeight - 8)) + 'px';
    popFit(pop);
    pop.querySelector('button')?.focus({ preventScroll: true });
  });
}
$('#selAdd').addEventListener('click', addPopToggle);
$('#addPop').addEventListener('click', (e) => {
  e.stopPropagation();
  const b = e.target.closest('[data-to]');
  if (!b) return;
  $('#addPop').hidden = true;
  if (b.dataset.to) addToAlbum(b.dataset.to, addItems()); else newAlbum(addItems());
});
document.addEventListener('click', (e) => { if (!e.target.closest('.pop-anchor')?.contains($('#addPop'))) $('#addPop').hidden = true; });
// Esc closes the list, not the selection under it
document.addEventListener('keydown', (e) => {
  if ($('#addPop').hidden || !$('#modal').hidden) return;
  if (e.key !== 'Escape') {
    // opened from a menu: the keys belong to it, not to the preview or the photos under it
    if (addBtn || ['Tab', 'Enter', ' '].includes(e.key)) return;
    e.stopPropagation();
    const step = { ArrowDown: 1, ArrowUp: -1 }[e.key], all = [...$('#addPop').querySelectorAll('button')];
    if (!step || !all.length) return;
    e.preventDefault();
    all[(all.indexOf(document.activeElement) + step + all.length) % all.length].focus();
    return;
  }
  $('#addPop').hidden = true;
  if (addBtn) addBtn.focus({ preventScroll: true });
  e.stopPropagation();
  e.preventDefault();
}, true);
$('#selOut').addEventListener('click', () => takeOut(selectedItems()));
pickedLoad().then(pickedDraw);
