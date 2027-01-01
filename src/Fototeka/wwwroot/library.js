'use strict';
// Library folders, scanning progress and the view tabs.

// ---------------------------------------------------------------- folders + scanning
const filtersPop = $('#filtersPop');

// popovers (Filtry, Dodaj do albumu, Pokaz slajdów): opening one closes the others
function closePops(keep) {
  for (const pop of [filtersPop, $('#addPop'), $('#ssPop')]) if (pop !== keep) pop.hidden = true;
}
// Filtry, Dodaj do albumu, Pokaz slajdów open under their button; in a narrow window their right part was outside it
function popFit(pop) {
  pop.style.translate = '';
  if (pop.hidden) return;
  const r = pop.getBoundingClientRect(), over = Math.min(r.right - (innerWidth - 8), r.left - 8);
  if (over > 0) pop.style.translate = `${-Math.ceil(over)}px`;
}
for (const pop of document.querySelectorAll('.pop')) {
  new MutationObserver(() => popFit(pop)).observe(pop, { attributes: true, attributeFilter: ['hidden'] }); // before it is painted
  addEventListener('resize', () => popFit(pop));
}
$('#filtersBtn').addEventListener('click', (e) => { e.stopPropagation(); closePops(filtersPop); filtersPop.hidden = !filtersPop.hidden; });
document.addEventListener('click', (e) => {
  if (!e.target.closest('.pop-anchor')) filtersPop.hidden = true;
});
// Esc closes the open one, not the selection, the period or the album under it (Dodaj do albumu: picked.js)
document.addEventListener('keydown', (e) => {
  if (e.key !== 'Escape' || modalOpen()) return;
  const pop = [filtersPop, $('#ssPop')].find((p) => !p.hidden);
  if (!pop) return;
  pop.hidden = true;
  pop.parentElement.querySelector('button').focus({ preventScroll: true });
  e.stopImmediatePropagation(); // zoomout.js listens here too
  e.preventDefault();
}, true);

// The folder list is in Settings (settings.js).
function renderRoots() {
  const roots = S.roots;
  $('#rootList').innerHTML = roots.length
    ? roots.map((r, i) => {
      const missing = S.missing.includes(r), away = missing && S.kept.includes(r);
      const note = S.albumRoots.includes(r) ? `<small title="${esc(albumNote())}">${esc(t('kopie z Fototeki, nie są pokazywane'))}</small>` : '';
      const back = away ? `<small>${esc(t('Teraz niedostępny. Zdjęcia wrócą po podłączeniu dysku.'))}</small>` : '';
      return `<div class="root${away ? ' away' : missing ? ' missing' : ''}"><span>${esc(r)}${note}${back}</span><button data-rm="${i}" title="${esc(t('Usuń z listy (pliki nie są usuwane)'))}">${esc(t('Usuń z listy'))}</button></div>`;
    }).join('')
    : `<div class="root-empty">${esc(t('Nie wybrano jeszcze żadnego folderu.'))}</div>`;
}

// Removing a folder takes one click, so it can be taken back from the message at the bottom.
$('#rootList').addEventListener('click', async (e) => {
  const b = e.target.closest('[data-rm]');
  if (!b) return;
  const i = +b.dataset.rm, gone = S.roots[i];
  if (!await setRoots(S.roots.filter((_, k) => k !== i))) return;
  toast(t('Usunięto z listy: {0}', gone), {
    label: t('Cofnij'),
    run: () => { if (!S.roots.includes(gone)) setRoots([...S.roots.slice(0, i), gone, ...S.roots.slice(i)]); },
  });
});

$('#pickBtn').addEventListener('click', () => { closeSettings(); openFolderBrowser(); });


// ---------------------------------------------------------------- tabs
$('#tabs').addEventListener('click', (e) => {
  const b = e.target.closest('button[data-view]');
  if (b) setView(b.dataset.view);
});

/** album: the one to show in the grid (picked.js: openAlbum, openArea). Any other call leaves the open album: "Zdjęcia" is as it was. */
function setView(v, album = null) {
  if (persTabHidden(v)) v = 'photos'; // its tab is hidden in Personalizacja (personalize.js)
  if (S.view === 'photos' && !S.album && (v !== 'photos' || album)) photosPlace = gridPlace();
  if (v === 'map' && S.album && S.album.area && S.dirty.map) S.mapKeepView = true; // back from its photos: the same place, also after deleting some
  leaveAlbum();
  if (v !== 'map') mapLostOff(); // the message instead of the map belongs to one photo (map.js)
  if (album) enterAlbum(album);
  document.body.classList.toggle('in-album', !!album);
  $('#addPop').hidden = true;
  // back in Duplikaty after deleting there: the usual order again (computeDups keep)
  if (v === 'dups' && S.view !== 'dups' && S.dupKept) computeDups();
  S.view = v;
  for (const b of document.querySelectorAll('#tabs button')) b.classList.toggle('active', b.dataset.view === (album ? albumTab() : v));
  for (const sec of document.querySelectorAll('.view')) sec.hidden = sec.id !== 'view-' + v;
  toastPlace(); // the bar with the selection may be gone
  renderCurrent();
  if (v === 'photos' && album) $('#photoScroll').scrollTop = 0;
  else if (v === 'photos' && photosPlace) { const at = photosPlace; photosPlace = null; gridReturn(at); }
}

function renderCurrent() {
  const v = S.view;
  if (v === 'albums') { albumsDraw(); return; } // draws only what changed
  if (!S.dirty[v]) { if (v === 'map' && map) map.invalidateSize(); return; }
  S.dirty[v] = false;
  if (v === 'photos') renderPhotos();
  else if (v === 'dups') renderDups();
  else if (v === 'map') renderMap();
  else if (v === 'cal') renderCal();
}

// ---------------------------------------------------------------- library: folders, scanning, loading
$('#scanBtn').addEventListener('click', async () => {
  S.loadAll = true; // asked for by hand: everything is drawn again, also when nothing changed
  try { await post('/api/scan'); } catch (err) { showError(err); }
  poll(); // always: the bar must follow the server even if the request above failed
});

// On start-up: folders saved earlier that are not there now (drive unplugged, folder moved or deleted). "Zostaw na
// stałe" is remembered (kept-folders.json) and ends the question for that folder; Esc leaves it for the next start.
async function askMissing(missing) {
  const n = missing.length;
  const v = await dialog({
    title: n === 1 ? t('Nie ma teraz tego folderu') : t('Nie ma teraz tych folderów ({0})', n),
    body: `<ul>${missing.map((r) => `<li>${esc(r)}</li>`).join('')}</ul>
      <p>${esc(n === 1
    ? t('Jeśli jest na dysku, który odpinasz, zostaw go na stałe. Fototeka nie zapyta o niego więcej, a zdjęcia wrócą same po podłączeniu dysku.')
    : t('Jeśli są na dysku, który odpinasz, zostaw je na stałe. Fototeka nie zapyta o nie więcej, a zdjęcia wrócą same po podłączeniu dysku.'))}</p>
      <p class="muted">${esc(t('Usunięcie z listy nie usuwa żadnych plików.'))}</p>`,
    buttons: [
      { label: n === 1 ? t('Usuń z listy') : t('Usuń je z listy'), value: 'remove' },
      { label: t('Zostaw na stałe'), value: 'keep', primary: true },
    ],
  });
  if (v === 'remove') await setRoots(S.roots.filter((r) => !missing.includes(r)));
  else if (v === 'keep') {
    try { await post('/api/roots/keep', { roots: missing }); } catch (err) { showError(err); return; }
    S.kept = [...S.kept, ...missing];
    renderRoots();
  }
}

async function setRoots(roots) {
  const seen = new Set();
  roots = roots.filter((r) => { const k = r.toLowerCase().replace(/[\\/]+$/, ''); if (seen.has(k)) return false; seen.add(k); return true; });
  try {
    await post('/api/roots', { roots, known: S.roots }); // known: the server applies only what changed on this screen
    S.roots = roots;
    renderRoots();
    poll();
    return true;
  } catch (err) { showError(err); return false; }
}

// Scan progress. Robust on purpose: a state request that does not answer within 5 s is dropped and asked again,
// and any error below still schedules the next check while a scan is shown — the bar can never freeze for good.
// Only one chain of checks exists: poll() during a running check asks for one more check after it.
let pollTimer = 0, pollFails = 0, pollBusy = false, pollAgain = false;
// "Dodaj do Fototeki" in Explorer's folder menu: the host calls this after adding the folders (Program.AddFromMenu)
window.fotoFoldersAdded = ({ added, already }) => {
  const names = (list) => list.map((p) => p.replace(/[\\/]+$/, '').split(/[\\/]/).pop() || p).join(', ');
  toast(added.length ? t('Dodano do Fototeki: {0}', names(added)) : t('Ten folder już jest w Fototece: {0}', names(already)));
  poll();
};

// The Odśwież button shows the scan ("⟳ Szukam… 42%"), at one width all the time, so nothing next to it moves.
// The words are in .lbl: in a narrow window (body.tight1, main.js) only the ⟳ is left and the tooltip says the rest.
const scanBtn = $('#scanBtn'), scanIdle = { text: scanBtn.textContent.replace(/^⟳\s*/, ''), title: scanBtn.title };
const scanBusyText = (pct) => (pct == null ? t('Szukam…') : t('Szukam… {0}%', pct));
// The ⟳ stays the same element all the time and only the words change: drawn again with every check (each 400 ms), it
// started its turn from the beginning each time and never got all the way round.
scanBtn.innerHTML = '<span><span>⟳</span><span class="lbl"></span></span>';
const scanPill = scanBtn.firstChild, [scanIcon, scanLbl] = scanPill.children;
const scanText = (text) => { scanLbl.textContent = ' ' + text; };
let scanBusy = false; // false = idle, else the percent shown (null = not known yet)
const scanNow = () => scanText(scanBusy === false ? scanIdle.text : scanBusyText(scanBusy));
function scanMinWidth() {
  scanBtn.style.minWidth = '';
  if (document.body.classList.contains('tight1')) return;
  scanPill.className = ''; // measured in the larger type of the idle button
  let w = 0;
  for (const text of [scanIdle.text, scanBusyText(null), scanBusyText(100)]) { scanText(text); w = Math.max(w, scanBtn.offsetWidth); }
  if (scanBusy !== false) scanPill.className = 'badge copying';
  scanNow();
  if (w) scanBtn.style.minWidth = w + 'px';
}
scanNow();
scanMinWidth();
function scanBtnBusy(pct, title) {
  const busy = pct !== false;
  scanBtn.disabled = busy;
  scanBusy = pct;
  scanIcon.classList.toggle('spin', busy); // busy: the ⟳ turns (app.css), so a long search on a slow disk does not look frozen
  for (const c of ['badge', 'copying']) scanPill.classList.toggle(c, busy); // the same shimmering colour as a running copy on Urządzenia
  scanNow();
  scanBtn.title = busy ? title : scanIdle.title;
}

// ---------------------------------------------------------------- start: no folders yet
// Two ways to get photos: copy them from a phone / card (Devices) or show a folder already on the computer (folder
// browser). Shown at every start until the library has a folder (also one added by the first backup), and the same
// two buttons stay in the empty grid after "Później".
const WELCOME_ICONS = {
  dev: '<svg class="ico" width="28" height="28" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="6" y="2" width="12" height="20" rx="2.5"/><path d="M11 18h2"/></svg>',
  folder: '<svg class="ico" width="28" height="28" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/></svg>',
};
function welcomeGo(what) {
  if (what === 'dev') openDevices();
  else if (what === 'folder') { closeSettings(); openFolderBrowser(); }
}
function showWelcome() {
  if (!$('#dev').hidden) return; // opened from the backup reminder: Devices is already the answer
  const card = (k, title, text) => `<button type="button" class="welcome-card" data-welcome="${k}">${WELCOME_ICONS[k]}<b>${esc(title)}</b><span>${esc(text)}</span></button>`;
  const d = dialog({
    title: t('Witaj w Fototece'),
    body: `<p>${et('Skąd wziąć zdjęcia? Możesz skopiować je z telefonu albo pokazać te, które masz już na komputerze.')}</p>`
      + `<div class="welcome-cards">${card('dev', t('Skopiuj z telefonu lub karty'), t('Podłącz telefon kablem USB albo włóż kartę i uruchom kopię. Skopiowane zdjęcia zobaczysz w Fototece.'))}`
      + `${card('folder', t('Dodaj folder z komputera'), t('Wskaż folder, w którym masz już zdjęcia, np. Obrazy. Pliki zostają tam, gdzie są.'))}</div>`,
    buttons: [{ label: t('Później'), value: null }],
    init: (body) => {
      body.querySelectorAll('[data-welcome]').forEach((b) => b.addEventListener('click', () => d.close(b.dataset.welcome)));
      body.querySelector('[data-welcome]').focus();
    },
  });
  d.then(welcomeGo);
}
/** The empty grid while the library has no folder: the same two choices. */
function welcomeEmptyHtml() {
  const btn = (k, label) => `<button type="button" class="welcome-btn" data-welcome="${k}">${WELCOME_ICONS[k]}${esc(label)}</button>`;
  return `<div class="welcome-empty"><b>${et('Nie ma tu jeszcze zdjęć')}</b><span>${et('Skopiuj je z telefonu albo pokaż te, które masz już na komputerze.')}</span>`
    + `<div>${btn('dev', t('Skopiuj z telefonu lub karty'))}${btn('folder', t('Dodaj folder z komputera'))}</div></div>`;
}
/** Before the numbers of Mapa and Duplikaty: they do not follow the filters of "Zdjęcia". */
const wholeLibrary = () => `<b title="${et('Filtry z zakładki „Zdjęcia” tu nie działają')}">${et('Cała biblioteka')}</b>`;
/** Duplikaty, Mapa, Aktywność with no photos at all: the choices, or why there is nothing in the chosen folders. */
// a folder with copies made in Fototeka before 1.7.0 (Albums.cs) and chosen as a library folder: why its photos are not shown (also in folders.js)
const albumNote = () => t('To folder z kopiami zdjęć zrobionymi w Fototece. Fototeka go nie pokazuje, żeby nic nie było podwójnie. Oryginały zobaczysz w ich folderach.');
function noPhotosHtml() {
  if (!S.roots.length) return welcomeEmptyHtml();
  return esc(S.roots.every((r) => S.albumRoots.includes(r)) ? albumNote() : t('Brak zdjęć ani filmów w wybranych folderach.'));
}
for (const el of ['#photoEmpty', '#dupList', '#mapEmpty', '#calYears'])
  $(el).addEventListener('click', (e) => {
    const b = e.target.closest('[data-welcome]');
    if (b) welcomeGo(b.dataset.welcome);
  });

async function poll() {
  clearTimeout(pollTimer);
  if (pollBusy) { pollAgain = true; return; }
  pollBusy = true;
  try { await pollOnce(); pollFails = 0; }
  catch (err) {
    if (++pollFails === 3) clientLog('stan skanowania: ' + (err && err.message || err));
    pollTimer = setTimeout(poll, 1000);
  } finally { pollBusy = false; }
  if (pollAgain) { pollAgain = false; poll(); }
}
// Changes that could not be saved (SaveWatch.cs): p = { reason, drive }, null when everything is on the disk again.
// The server tries again by itself; the window calls this, and /api/state says it to a page that has just loaded.
window.fotoUnsaved = (p) => {
  const bar = $('#unsavedBar'), was = !bar.hidden;
  bar.hidden = !p;
  if (!p) { if (was) toast(t('Zmiany są zapisane')); return; }
  const why = p.reason === 'full' ? t('Dysk {0} jest pełny.', p.drive)
    : p.reason === 'denied' ? t('Windows nie pozwala pisać w folderze z danymi Fototeki.')
      : t('Dysk z danymi Fototeki nie odpowiada albo inny program blokuje plik.');
  $('#unsavedText').innerHTML = `<b>${et('Ostatnie zmiany nie są jeszcze zapisane.')} ${esc(why)}</b><br>`
    + esc((p.reason === 'full' ? t('Zwolnij trochę miejsca.') + ' ' : '') + t('Fototeka sama ponawia próbę co kilkanaście sekund. Do tego czasu jej nie zamykaj.'));
};
$('#unsavedRetry').addEventListener('click', async (e) => {
  const b = e.currentTarget;
  b.disabled = true;
  try { window.fotoUnsaved((await post('/api/unsaved/retry')).unsaved); } catch (err) { showError(err); }
  b.disabled = false;
});

async function pollOnce() {
  let st;
  const ctl = new AbortController();
  const timer = setTimeout(() => ctl.abort(), 5000);
  try { st = await api('/api/state', { signal: ctl.signal }); } finally { clearTimeout(timer); }
  if (st.unsaved || !$('#unsavedBar').hidden) window.fotoUnsaved(st.unsaved);
  const missing = st.missing || [], kept = st.kept || [], away = missing.length || S.missing.length;
  if (JSON.stringify([st.roots, missing, kept]) !== JSON.stringify([S.roots, S.missing, S.kept])) {
    S.roots = st.roots || [];
    S.missing = missing;
    S.kept = kept;
    renderRoots();
  }
  const ask = missing.filter((r) => !kept.includes(r));
  if (ask.length && !S.missingAsked) { S.missingAsked = true; askMissing(ask); }
  // Saved lists that can't be read now (held by an antivirus / backup program, or damaged): not a first start. The
  // server keeps trying, so this asks again until they are there; the user is told when it takes longer than a moment.
  const unread = st.unread || [];
  if (unread.length && !S.unreadTold && (st.unreadDamaged || (S.unreadPolls = (S.unreadPolls || 0) + 1) > 5)) {
    S.unreadTold = true;
    if (st.unreadDamaged) showError(t('Plik z danymi Fototeki jest uszkodzony ({0}). Zmiany nie będą zapisywane. Żeby zacząć od nowa, zamknij Fototekę i usuń ten plik (kopia zostaje obok).', unread.join(', ')));
    else {
      S.unreadBox = dialog({
        title: t('Czekam na dane Fototeki'),
        body: `<p>${esc(t('Inny program (np. antywirus) trzyma teraz dane Fototeki ({0}). Pojawią się same, gdy je zwolni.', unread.join(', ')))}</p>`,
        buttons: [{ label: 'OK', value: true, primary: true }],
      });
    }
  }
  if (!unread.length && S.unreadBox) { S.unreadBox.close(true); S.unreadBox = null; } // they are back: nothing to wait for
  if (!S.roots.length && !st.scanning && S.firstPoll && !unread.length) showWelcome(); // nothing to show yet: where the photos can come from
  if (!unread.length) S.firstPoll = false;
  const prog = $('#progress');
  if (st.scanning) {
    prog.hidden = false;
    const pct = st.total ? (100 * st.done / st.total) : 0;
    $('#progressFill').style.width = pct + '%';
    prog.classList.toggle('indet', !st.total); // still looking for files (count unknown): the line runs to and fro
    scanBtnBusy(st.total ? Math.floor(pct) : null, st.total
      ? t('Skanowanie: {0} / {1} plików', nf.format(st.done), nf.format(st.total))
      : t('Szukanie zdjęć…'));
    pollTimer = setTimeout(poll, 400);
    return;
  }
  prog.hidden = true;
  scanBtnBusy(false);
  if (unread.length && !st.unreadDamaged) pollTimer = setTimeout(poll, 2000);
  // a folder is away: the server notices its return only when asked (Library.MissingRoots), and then scans it. Also
  // once more after it is back, for the scan that starts then.
  else if (away) pollTimer = setTimeout(poll, 5000);
  const changed = st.scan !== S.scanGen || st.gen !== S.gen; // scan: a rescan finished (also after local removals)
  if (st.error && changed) showError(t('Problem przy skanowaniu: {0}', st.error));
  if (changed) await loadPhotos();
  else if (!S.photos.length) renderCurrent();
}

// the list from the server is the one on screen: the same files in the same order, with the same data and marks
const samePhotos = (list) => list.length === S.photos.length
  && list.every((p, i) => { const q = S.photos[i]; for (const k in p) if (p[k] !== q[k]) return false; return true; });

async function loadPhotos() {
  const data = await api('/api/photos');
  const albumChanged = await pickedLoad(); // files found again or missing after the scan (picked.js)
  const first = !S.loadGen, hadAlbums = S.albumRoots;
  // a scan that brought nothing new (an album added, an empty folder): the grid and its thumbnails stay as they are
  const same = !S.loadAll && S.photos.length > 0 && samePhotos(data.photos);
  S.loadAll = false;
  S.gen = data.gen;
  if (!same) S.loadGen = data.gen;
  S.scanGen = data.scan;
  S.roots = data.roots || [];
  S.albumRoots = data.albums || [];
  // an album was added just now, in any way (folder window, Windows dialog, Explorer menu): nothing new appears, so say why
  const album = !first && S.albumRoots.find((r) => !hadAlbums.includes(r));
  if (album) toast(albumNote(), { label: t('Usuń z listy'), run: () => setRoots(S.roots.filter((r) => r !== album)) });
  renderRoots();
  if (same) { pickedDraw(albumChanged); bgHashes(); loadNoPreview(); return; } // the server's background results belong to one scan: asked for again
  const np = new Set(noPreviewItems().map((p) => `${p.id}|${p.mt}|${p.s}`)); // still so when the file has not changed
  S.photos = data.photos.map((p) => Object.assign(p, {
    np: np.has(`${p.id}|${p.mt}|${p.s}`),
    y: +p.t.slice(0, 4),
    m: +p.t.slice(5, 7),
    day: p.t.slice(0, 10),
    _s: norm(p.n + ' ' + p.d), // search text, once per load (not for every photo on every key press)
  }));
  S.byId = new Map(S.photos.map((p) => [p.id, p]));
  // a folder taken off the list in Settings is no longer in the tree: it can't stay chosen
  if (S.fold) {
    const roots = S.roots.map(dirKey);
    const F = S.fold.filter((e) => !e.d || roots.some((r) => foldKey(e) === r || under(foldKey(e), r) || under(r, foldKey(e))));
    if (F.length < S.fold.length) S.fold = F.some((e) => !e.not) ? F : null;
  }
  // S.period stays: a rescan or a finished device backup must not change what is shown
  // ids are stable across rescans (same file = same id): keep the selection and an open preview
  for (const id of [...S.sel]) if (!S.byId.has(id)) S.sel.delete(id);
  for (const id of [...dupSel]) if (!S.byId.has(id)) dupSel.delete(id);
  if (!lb.hidden) {
    const cur = LB.list[LB.i];
    LB.list = LB.list.map((p) => S.byId.get(p.id)).filter(Boolean);
    const i = cur ? LB.list.findIndex((p) => p.id === cur.id) : -1;
    if (!LB.list.length) closeLightbox();
    else if (i < 0) { LB.i = Math.min(LB.i, LB.list.length - 1); showLb(); }
    else { LB.i = i; renderLbInfo(); }
  }
  updateSelBar();
  S.hash = null;
  S.similar = null; // recomputed for the new item set when the tab asks for it
  // AI search: the results on screen stay (scroll position, "Pokaż więcej", selection) while they are asked for
  // again in the background — new photos may match. Results of another text are simply asked for again later.
  if (aiActive() && S.aiQ === S.qRaw) aiFetch(S.qRaw);
  else S.aiQ = null;
  fillCameraFilter();
  computeDups();
  syncNoPreview();
  markDirty();
  bgHashes();
  loadNoPreview();
}

function markDirty() {
  S.dirty = allDirty();
  renderCurrent();
}

/** Items removed on the server (deleted / moved away): drop them locally without a reload. */
function removeLocal(ids, gen) {
  if (gen) S.gen = gen;
  const set = new Set(ids || []);
  if (!set.size) return;
  pickedLost(set);
  S.photos = S.photos.filter((p) => !set.has(p.id));
  for (const id of set) { S.byId.delete(id); S.sel.delete(id); dupSel.delete(id); }
  const dupsShown = S.view === 'dups';
  if (!lb.hidden) {
    const cur = LB.list[LB.i];
    LB.list = LB.list.filter((p) => !set.has(p.id));
    if (!LB.list.length) closeLightbox();
    else {
      LB.i = cur && !set.has(cur.id) ? LB.list.indexOf(cur) : Math.min(LB.i, LB.list.length - 1);
      showLb();
    }
  }
  syncNoPreview();
  computeDups(dupsShown); // in Duplikaty the groups stay where they are (a group of 3 → 2 must not jump away)
  updateSelBar();
  // while the preview is open (deleting one by one) only mark the views; closing the preview re-renders
  if (S.view === 'map') S.mapKeepView = true; // a photo deleted from its side panel: the map stays where it is
  if (!lb.hidden) S.dirty = allDirty();
  else markDirty();
}
