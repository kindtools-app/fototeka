'use strict';

// ---------------------------------------------------------------- duplicates
const dupSel = new Set(); // ids of files selected for move / delete

// keep: the groups stay in the order they are shown (after deleting / moving copies in Duplikaty). Sorted by wasted
// space, a group of 3 that loses one copy would jump far down the list and look gone; it is sorted again only when
// the user comes back to the tab, changes the mode or the library is reloaded.
function computeDups(keep = false) {
  const prev = keep ? dupRanks() : null;
  S.dupKept = keep;
  let groups;
  if (S.dupMode === 'similar') {
    // series / near-identical shots (Similar.cs): in shooting order, newest series first, with the suggested best shot
    groups = (S.similar ? S.similar.groups : []).map((g) => {
      const items = g.ids.map((id) => S.byId.get(id)).filter(Boolean).sort((a, b) => a.t.localeCompare(b.t));
      items.best = S.byId.get(g.best);
      return items;
    }).filter((g) => g.length > 1).sort((a, b) => b[0].t.localeCompare(a[0].t));
    S.dupGroups = prev ? keepOrder(groups, prev) : groups;
    S.dirty.dups = true;
    updateDupBadge();
    return;
  } else if (S.dupMode === 'bad') {
    // files that can't be shown (photos.js: p.np), the empty ones apart: nothing in those to save
    const bad = noPreviewItems().sort((a, b) => (a.d + a.n).localeCompare(b.d + b.n));
    S.dupGroups = [bad.filter((p) => !p.s), bad.filter((p) => p.s)].filter((g) => g.length);
    updateDupBadge();
    S.dirty.dups = true;
    return;
  }
  groups = (S.hash ? S.hash.groups : []).map((ids) => ids.map((id) => S.byId.get(id)).filter(Boolean))
    .filter((g) => g.length > 1)
    .map((g) => g.sort((a, b) => (a.d + a.n).localeCompare(b.d + b.n)))
    .sort((a, b) => (b.length - 1) * b[0].s - (a.length - 1) * a[0].s);
  S.dupGroups = prev ? keepOrder(groups, prev) : groups;
  updateDupBadge();
  S.dirty.dups = true;
}

/** The two views of files with identical content: the list of groups and „Według folderów” (dupfolders.js). */
const sameDups = () => S.dupMode === 'content' || S.dupMode === 'folders';
const grup = (n) => `${nf.format(n)} ${plural(n, 'grupa', 'grupy', 'grup')}`;
// The badge on the Duplikaty tab: groups of files with identical content (real copies, whatever their names),
// in every mode. Empty until the checksums are known (bgHashes, after each scan).
function updateDupBadge() {
  const n = S.hash ? S.hash.groups.filter((ids) => ids.filter((id) => S.byId.has(id)).length > 1).length : 0;
  $('#dupBadge').textContent = n ? nf.format(n) : '';
  $('#dupContentN').textContent = n ? ` (${grup(n)})` : '';
}

// After every (re)load: checksums of files that share their size with another file, in the background, so the badge
// shows copies without opening Duplikaty. Results are kept on the server: usually only new files are read.
let bgHashRun = 0;
let hashOld = false; // a photo was turned: S.hash stays on screen (without it) until the new groups come
let hashTimer = 0;
/** After a turned photo: it may be identical to another file again (turned back, or both turned). Once for several turns. */
function hashAgain() {
  hashOld = true;
  bgHashRun++; // groups being waited for now are from before the turn
  clearTimeout(hashTimer);
  hashTimer = setTimeout(bgHashes, 1000);
}
async function bgHashes() {
  const run = ++bgHashRun, gen = S.loadGen;
  if (!S.photos.length) return;
  const stale = () => run !== bgHashRun || gen !== S.loadGen;
  try {
    let st = await post('/api/hash/start');
    while (!st.ready) {
      await new Promise((r) => setTimeout(r, 1500));
      if (stale()) return;
      st = await api('/api/hash');
    }
    if (stale() || (S.hash && !hashOld)) return; // a newer load, or Duplikaty already got them
    S.hash = { groups: st.groups };
    hashOld = false;
    computeDups(S.view === 'dups'); // in Duplikaty the groups stay where they are
    if (S.view === 'dups' && sameDups() && !dupJob) renderDups();
  } catch (err) { clientLog('sumy kontrolne w tle: ' + (err && err.message || err)); }
}

// id → position of its group on screen now
function dupRanks() {
  const r = new Map();
  S.dupGroups.forEach((g, i) => { for (const p of g) r.set(p.id, i); });
  return r;
}
// each group where one of its files was shown before (new groups after them, in their own order; the sort is stable)
function keepOrder(groups, ranks) {
  const rank = (g) => g.reduce((m, p) => Math.min(m, ranks.get(p.id) ?? Infinity), Infinity);
  return groups.map((g) => [rank(g), g]).sort((a, b) => (a[0] === b[0] ? 0 : a[0] < b[0] ? -1 : 1)).map(([, g]) => g);
}

// The copy that stays when auto-selecting (usually the original), in this order:
// 1. a name that does not look like a copy ("IMG - Copy.jpg", "IMG - Kopia.jpg", "IMG (2).jpg", "IMG copy 2.jpg"…),
// 2. the shortest folder path (not a backup copy deep in another folder), 3. the file made first on this disk (p.ct: a copy
// renamed by hand has a later one; a file without it comes last), 4. the shortest file name, 5. alphabetical.
const COPY_NAME = /(?:[\s_.-]|^)(?:copy|kopia|kopie|copie|copia|copiar|cópia|kopya)(?:[\s_.-]*\(?\d+\)?)?(?:\.[^.]+)?$|[\s_-]*\(\d+\)(?:\.[^.]+)?$|~\d+(?:\.[^.]+)?$/i;
const looksLikeCopy = (n) => COPY_NAME.test(n);
function keeperRank(a, b) {
  return (looksLikeCopy(a.n) - looksLikeCopy(b.n)) || (a.d.length - b.d.length)
    || ((a.ct ?? Infinity) - (b.ct ?? Infinity)) || (a.n.length - b.n.length)
    || (a.d + a.n < b.d + b.n ? -1 : a.d + a.n > b.d + b.n ? 1 : 0);
}
function keeperOf(g) {
  return g.reduce((best, p) => (keeperRank(p, best) < 0 ? p : best), g[0]);
}

// ---- background jobs on the server (content checksums, similar photos)
// Start the job, ask for its state every 500 ms and show the progress in the list; stop when the job is ready or the
// user leaves (another tab or another duplicates mode) — a timer left running used to overwrite another mode's list.
let dupJob = null; // {mode, timer, start}
function dupJobStop() {
  if (dupJob) clearTimeout(dupJob.timer);
  dupJob = null;
}
function dupJobRun(mode, { start, state, progress, done }) {
  if (dupJob && dupJob.mode === mode) return; // already running for this mode
  dupJobStop();
  const job = dupJob = { mode, timer: 0, start: true };
  const here = () => dupJob === job && S.view === 'dups' && S.dupMode === mode;
  const leave = () => { if (dupJob === job) { dupJobStop(); S.dirty.dups = true; } }; // asked again when the user comes back
  const tick = async () => {
    if (!here()) { leave(); return; }
    let st;
    try { st = job.start ? await post(start) : await api(state); }
    catch (err) {
      if (!here()) { leave(); return; }
      dupJobStop();
      $('#dupList').innerHTML = `<div class="empty">${esc(err.message)}</div>`;
      return;
    }
    if (dupJob !== job) return;
    if (st.ready) {
      dupJobStop();
      done(st);
      computeDups();
      if (S.view === 'dups') renderDups();
      return;
    }
    if (!here()) { leave(); return; }
    job.start = !st.running; // not started (e.g. a scan was running): ask to start again
    $('#dupList').innerHTML = progress(st);
    job.timer = setTimeout(tick, 500);
  };
  tick();
}
const dupJobPct = (st) => (st.total ? `${nf.format(st.done)} / ${nf.format(st.total)} (${Math.round(100 * st.done / st.total)}%)` : '');

function ensureSimilar() {
  dupJobRun('similar', {
    start: '/api/similar/start',
    state: '/api/similar',
    progress: (st) => `<div class="empty">${esc(t('Szukanie podobnych zdjęć i serii…'))} ${dupJobPct(st)}<br><small>${esc(t('Pierwsze porównanie trwa dłużej. Następnym razem pójdzie szybko.'))}</small></div>`,
    done: (st) => { S.similar = { groups: st.groups }; },
  });
}

function ensureHashes() {
  dupJobRun(S.dupMode, { // „Identyczna zawartość” or „Według folderów”
    start: '/api/hash/start',
    state: '/api/hash',
    progress: (st) => `<div class="empty">${esc(t('Porównywanie zawartości plików…'))} ${dupJobPct(st)}<br><small>${esc(t('Sprawdzane są tylko pliki, które mają taki sam rozmiar jak inny plik. Wyniki są zapamiętywane, więc następnym razem pójdzie szybciej.'))}</small></div>`,
    done: (st) => { S.hash = { groups: st.groups }; },
  });
}

const dupSummary = (text = '') => { $('#dupSummary').innerHTML = S.photos.length ? [wholeLibrary(), text && esc(text)].filter(Boolean).join(' · ') : ''; };
const DUP_AUTO_TITLE = $('#dupAuto').title; // translated with the page (translatePage)
function renderDups() {
  S.dirty.dups = false;
  const folders = S.dupMode === 'folders', content = sameDups(), similar = S.dupMode === 'similar', bad = S.dupMode === 'bad';
  $('#dupNote').innerHTML = bad ? et('Zanim usuniesz uszkodzony plik, sprawdź, czy masz dobrą kopię, np. w telefonie.') : similar
    ? t('{0}: prawie identyczne ujęcia zrobione w odstępie do 5 minut. ★ = podpowiedź najlepszego (najostrzejsze ujęcie).', `<b>${esc(t('Podobne zdjęcia i serie'))}</b>`)
    : folders ? et('Znikną tylko duplikaty, reszta zdjęć zostaje.') : et('Pliki z dokładnie taką samą zawartością, także pod innymi nazwami') + '.';
  $('#dupFold').hidden = true;
  $('#dupScroll').hidden = false;
  const groups = S.dupGroups;
  const list = $('#dupList');
  if (content && !S.hash && S.photos.length) {
    $('#dupBar').hidden = true;
    dupSummary();
    ensureHashes();
    return;
  }
  $('#dupAuto').textContent = bad ? t('Zaznacz puste') : similar ? t('Zaznacz słabsze ujęcia (zostaw ★ najlepsze)') : t('Zaznacz kopie (zostaw 1 w grupie)');
  $('#dupAuto').title = bad ? t('Pusty plik ma 0 bajtów, nie ma w nim zdjęcia') : DUP_AUTO_TITLE;
  $('#dupAuto').disabled = bad && !groups.some((g) => !g[0].s);
  $('#dupBack').hidden = !folders;
  $('#dupAuto').hidden = folders;
  $('#dupClean').hidden = !content || folders; // series are not copies: there the user picks
  $('#dupMove').textContent = bad ? t('Przenieś zaznaczone do…') : t('Przenieś zaznaczone do „duplicates”');
  if (similar && !S.similar && S.photos.length) {
    $('#dupBar').hidden = true;
    dupSummary();
    ensureSimilar();
    return;
  }
  $('#dupBar').hidden = !groups.length;
  if (!groups.length) {
    dupSummary();
    // nothing of this kind: offer the other kinds right here
    const others = [['content', t('Identyczna zawartość')], ['similar', t('Podobne / serie')], ['bad', t('Uszkodzone')]].filter(([m]) => m !== S.dupMode && !(folders && m === 'content'));
    const tryOthers = S.photos.length
      ? `<div class="empty-try">${esc(t('Sprawdź też:'))} ${others.map(([m, l]) => `<button class="chip-btn" data-try="${m}">${esc(l)}</button>`).join('')}</div>` : '';
    list.innerHTML = `<div class="empty">${!S.photos.length ? noPhotosHtml() : esc(bad ? t('Nie znaleziono uszkodzonych ani pustych plików.') : similar ? t('Nie znaleziono serii ani podobnych zdjęć.') : t('Nie znaleziono duplikatów.'))}${tryOthers}</div>`;
    return;
  }
  const only = folders ? foldPicked() : null; // the files chosen there; without them the folders themselves
  let files = 0, waste = 0;
  for (const g of groups) { files += g.length; waste += g.reduce((a, p) => a + p.s, 0) - (g.best || keeperOf(g)).s; }
  dupSummary(bad ? `${plikow(files)} · ${fmtSize(sizeOf(groups.flat()))}` : similar
    ? `${nf.format(groups.length)} ${plural(groups.length, 'seria', 'serie', 'serii')} · ${plikow(files)} · ${t('bez najlepszych ujęć: {0}', fmtSize(waste))}`
    : `${grup(groups.length)} · ${plikow(files)} · ${t('zbędne kopie zajmują {0}', fmtSize(waste))}`);
  if (folders && !only) { foldDraw(); return; }
  const T = {
    sel: esc(t('Zaznacz do przeniesienia / usunięcia')),
    best: `<b class="best" title="${esc(t('Podpowiedź: najostrzejsze ujęcie, bez prześwietlenia'))}">★ ${esc(t('najlepsze'))}</b> · `,
    fileDate: ` (${esc(t('data pliku'))})`,
    reveal: esc(t('Pokaż w folderze')),
  };

  if (bad) {
    list.innerHTML = groups.map((g, gi) => `
    <div class="dup">
      <div class="dup-h"><b>${g[0].s ? et('Nie da się otworzyć') : et('Puste (0 B)')}</b><span>${plikow(g.length)}</span></div>
      ${g.map((p, i) => `
        <div class="dup-r${dupSel.has(p.id) ? ' sel' : ''}" data-id="${p.id}">
          <input type="checkbox" data-sel="${p.id}" data-g="${gi}" ${dupSel.has(p.id) ? 'checked' : ''} title="${T.sel}">
          <div class="tile nopic" data-g="${gi}" data-i="${i}" data-id="${p.id}">${NO_PICTURE}</div>
          <div class="path"><b>${esc(p.n)}</b><div>${esc(p.d)}</div><div>${fmtSize(p.s)} · ${esc(fmtDate(p.t))}${p.e ? '' : T.fileDate}</div></div>
          <button data-reveal="${p.id}">${T.reveal}</button>
        </div>`).join('')}
    </div>`).join('');
    updateDupSel();
    return;
  }

  list.innerHTML = groups.map((g, gi) => {
    if (only && !g.some((p) => only.has(p.id))) return '';
    const names = [...new Set(g.map((p) => p.n))];
    const title = similar ? esc(t('Seria: {0}', fmtDate(g[0].t)))
      : names.length === 1 ? esc(names[0]) : esc(names.slice(0, 3).join(' · ')) + (names.length > 3 ? ' …' : '');
    const head = similar ? `${g.length} ${plural(g.length, 'zdjęcie', 'zdjęcia', 'zdjęć')} · ${fmtSize(g.reduce((a, p) => a + p.s, 0))}`
      : `${fmtSize(g[0].s)} · ${content ? `${nf.format(g.length)} ${plural(g.length, 'taki sam plik', 'takie same pliki', 'takich samych plików')}` : plikow(g.length)}${names.length > 1 ? ' · ' + esc(t('różne nazwy')) : ''}`;
    return `
    <div class="dup">
      <div class="dup-h"><b>${title}</b><span>${only ? esc(foldStays(g)) : head}</span></div>
      ${g.map((p, i) => (only && !only.has(p.id) ? '' : `
        <div class="dup-r${dupSel.has(p.id) ? ' sel' : ''}" data-id="${p.id}">
          <input type="checkbox" data-sel="${p.id}" data-g="${gi}" ${dupSel.has(p.id) ? 'checked' : ''} title="${T.sel}">
          ${tileHtml(p, `data-g="${gi}" data-i="${i}"`)}
          <div class="path">${esc(fullPath(p))}<div>${g.best === p ? T.best : ''}${esc(fmtDate(p.t))}${p.e ? '' : T.fileDate}${p.c ? ' · ' + esc(p.c) : ''}${similar ? ` · ${p.w ? `${p.w}×${p.h} · ` : ''}${fmtSize(p.s)}` : ''}</div></div>
          <button data-reveal="${p.id}">${T.reveal}</button>
        </div>`)).join('')}
    </div>`;
  }).join('');
  updateDupSel();
}

function updateDupSel() {
  let n = 0, size = 0;
  for (const g of S.dupGroups) for (const p of g) if (dupSel.has(p.id)) { n++; size += p.s; }
  $('#dupSelInfo').textContent = n ? t('Zaznaczono {0} ({1})', plikow(n), fmtSize(size)) : '';
  $('#dupMove').disabled = !n;
  $('#dupTrash').disabled = !n;
}

function setRowSel(id, on) {
  if (on) dupSel.add(id); else dupSel.delete(id);
  const row = document.querySelector(`.dup-r[data-id="${id}"]`);
  if (row) { row.classList.toggle('sel', on); row.querySelector('input').checked = on; }
}

/** Exactly these files are ticked. One pass over the rows: with thousands of copies, a search for each file takes seconds. */
function setDupSel(items) {
  dupSel.clear();
  for (const p of items) dupSel.add(p.id);
  for (const row of $('#dupList').querySelectorAll('.dup-r')) {
    const on = dupSel.has(+row.dataset.id);
    row.classList.toggle('sel', on);
    row.querySelector('[data-sel]').checked = on;
  }
  updateDupSel();
}

$('#dupList').addEventListener('click', (e) => {
  const r = e.target.closest('[data-reveal]');
  if (r) { reveal(S.byId.get(+r.dataset.reveal)); return; }
  let cb = e.target.closest('[data-sel]');
  // #11: a click anywhere on the grey row (not the thumbnail, a button or a text selection) toggles its checkbox
  if (!cb && !e.target.closest('.tile, button')) {
    const row = e.target.closest('.dup-r');
    if (row && !String(window.getSelection())) {
      cb = row.querySelector('[data-sel]');
      cb.checked = !cb.checked;
    }
  }
  if (cb) {
    const id = +cb.dataset.sel;
    const g = S.dupGroups[+cb.dataset.g];
    if (cb.checked && S.dupMode !== 'bad' && g.every((p) => p.id === id || dupSel.has(p.id))) {
      cb.checked = false;
      dialog({ title: t('Jedna kopia musi zostać'), body: `<p>${esc(t('W tej grupie zaznaczone są już wszystkie pozostałe kopie. Odznacz najpierw inną kopię, jeśli chcesz zostawić właśnie tę.'))}</p>`, buttons: [{ label: 'OK', value: true, primary: true }] });
      return;
    }
    setRowSel(id, cb.checked);
    updateDupSel();
    return;
  }
  const el = e.target.closest('.tile');
  if (el) openItem(S.dupGroups[+el.dataset.g], +el.dataset.i);
});

$('#dupAuto').addEventListener('click', () => {
  if (S.dupMode === 'bad') {
    setDupSel(S.dupGroups.flat().filter((p) => !p.s));
    return;
  }
  setDupSel(S.dupGroups.flatMap((g) => {
    const keep = g.best || keeperOf(g); // series: the suggested best shot stays
    return g.filter((p) => p !== keep);
  }));
});
$('#dupNone').addEventListener('click', () => setDupSel([]));

// ---- #9: the confirmation before moving / deleting copies: the key facts at a glance, the paths folded away
const DUP_ICONS = {
  trash: '<path d="M3 6h18M8 6V4h8v2M6 6l1 14h10l1-14"/>',
  move: '<path d="M3 7h6l2 2h10v10H3z"/><path d="M12 12v4M10 14h4"/>',
  copies: '<rect x="4" y="4" width="10" height="12" rx="1.5"/><rect x="10" y="8" width="10" height="12" rx="1.5"/>',
  size: '<rect x="3" y="6" width="18" height="12" rx="2"/><path d="M7 10v4M11 10v4"/>',
  restore: '<path d="M3 12a9 9 0 1 0 3-6.7"/><path d="M3 4v5h5"/>',
  folder: '<path d="M3 7h6l2 2h10v10H3z"/>',
  ok: '<path d="M4 12l5 5L20 6"/>',
};
const dupIco = (k, size = 22) => `<svg width="${size}" height="${size}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${DUP_ICONS[k]}</svg>`;
const dupFact = (icon, cls, big, small) => `<div class="dfact ${cls}">${dupIco(icon)}<div><b>${esc(big)}</b><span>${esc(small)}</span></div></div>`;
const kopii = (n) => `${nf.format(n)} ${plural(n, 'kopia', 'kopie', 'kopii')}`;
const kopieAcc = (n) => `${nf.format(n)} ${plural(n, 'kopię', 'kopie', 'kopii')}`; // „Usunąć 1 kopię…”

// facts: [icon, cls, big, small] ×3; the strip of thumbnails, "one copy stays", and the folded list of paths
function dupDialogBody(items, facts, extra = '') {
  const strip = items.slice(0, 7).map((p) => `<img src="${thumbUrl(p)}" alt="" title="${esc(p.n)}">`).join('')
    + (items.length > 7 ? `<span class="dmore">+${nf.format(items.length - 7)}</span>` : '');
  return `<div class="dfacts">${facts.map((f) => dupFact(...f)).join('')}</div>`
    + `<div class="dstrip">${strip}</div>`
    + `<div class="dkeep">${dupIco('ok', 16)}${esc(t('W każdej grupie zostaje co najmniej jedna kopia.'))}</div>`
    + extra
    + `<details class="dlist"><summary>${esc(t('Pokaż listę plików'))}</summary><ul>${items.map((p) => `<li>${esc(fullPath(p))}</li>`).join('')}</ul></details>`;
}
const groupsOf = (items) => { const ids = new Set(items.map((p) => p.id)); return S.dupGroups.filter((g) => g.some((p) => ids.has(p.id))).length; };
const sizeOf = (items) => items.reduce((a, p) => a + p.s, 0);

// Where moved copies go: <library folder>\duplicates, one for each library folder they come from (as Library.RootOf: the
// deepest one that holds the file).
function dupFolders(items) {
  const roots = S.roots.map((r) => r.replace(/[\\/]+$/, '')).sort((a, b) => b.length - a.length);
  const found = new Set();
  for (const p of items) {
    const path = fullPath(p).toLowerCase();
    const root = roots.find((r) => path.startsWith(r.toLowerCase() + '\\'));
    if (root !== undefined) found.add(root + '\\duplicates');
  }
  return [...found].sort((a, b) => a.localeCompare(b));
}
function dupPlace(items) {
  const dirs = dupFolders(items);
  if (!dirs.length) return '';
  const later = t('Usuniesz je stamtąd, kiedy zechcesz.');
  return dirs.length === 1
    ? `<div class="dplace">${t('Trafią do folderu {0}.', `<b>${esc(dirs[0])}</b>`)} ${esc(later)}</div>`
    : `<div class="dplace">${esc(t('Trafią do folderów:'))}<ul>${dirs.map((d) => `<li><b>${esc(d)}</b></li>`).join('')}</ul>${esc(later)}</div>`;
}

function confirmDups(action, items) {
  const n = items.length, size = fmtSize(sizeOf(items)), from = t('grupy duplikatów: {0}', nf.format(groupsOf(items)));
  return dialog(action === 'move'
    ? {
      title: t('Przenieść {0} do „duplicates”?', kopieAcc(n)),
      body: dupDialogBody(items, [
        ['move', '', plikow(n), from],
        ['size', '', size, t('do przejrzenia')],
        ['folder', 'green', t('Zostają na dysku'), t('Fototeka ich nie pokaże')],
      ], dupPlace(items)),
      buttons: [{ label: t('Anuluj'), value: false }, { label: t('Przenieś {0}', kopieAcc(n)), value: true, primary: true }],
    }
    : {
      title: t('Usunąć {0} do Kosza?', kopieAcc(n)),
      body: dupDialogBody(items, [
        ['trash', 'red', plikow(n), from],
        ['size', '', size, t('po opróżnieniu Kosza')],
        ['restore', 'green', t('Do Kosza'), t('można przywrócić')],
      ], `<p class="muted dnote">${esc(t('Na dyskach bez Kosza (np. sieciowych) Windows zapyta, czy usunąć pliki na stałe.'))}</p>`),
      buttons: [{ label: t('Anuluj'), value: false }, { label: t('Usuń do Kosza'), value: true, danger: true }],
    });
}

// Moves / deletes the given copies (already confirmed), then shows what happened (with "Cofnij" after a move)
async function runDups(action, items, keep = null) {
  let res;
  try {
    const { job } = await post('/api/dups/apply', { ids: items.map((p) => p.id), action, mode: S.dupMode === 'folders' ? 'content' : S.dupMode, keep, job: true });
    res = await jobProgress(action === 'move' ? t('Przenoszenie do: {0}', '„duplicates”') : t('Usuwanie do Kosza'), job, action === 'move' ? moveGoes : trashGoes, 500);
  } catch (err) { showError(err); return; }
  if (!res) return; // its progress is not known (said already)
  for (const p of items) dupSel.delete(p.id);
  const gone = new Set(res.removed);
  const doneSize = fmtSize(sizeOf(items.filter((p) => gone.has(p.id))));
  // the copy that stays took over ♥ / "Inne" of the ones that went
  for (const m of res.marked || []) { const p = S.byId.get(m.id); if (p) Object.assign(p, m); }
  removeLocal(res.removed, res.gen);

  const body = `<p>${action === 'move'
    ? t('Przeniesiono {0} ({1}) do „duplicates”.', `<b>${plikow(res.done)}</b>`, doneSize)
    : t('Usunięto do Kosza: {0}.', `<b>${plikow(res.done)}</b>`)}</p>`
    + (action === 'move' && res.done ? `<p class="muted">${esc(t('Folder „duplicates” jest pomijany przy skanowaniu.'))}</p>` : '')
    + (res.cancelled ? `<p>${esc(t('Pozostałe kopie zostały na miejscu.'))}</p>` : '')
    + errorLine(res) + failedList(res.failed);
  const buttons = [];
  if (res.undo) buttons.push({ label: t('Cofnij'), value: 'undo' });
  (res.folders || []).forEach((f, i) => buttons.push({ label: (res.folders.length > 1 ? t('Otwórz „duplicates” {0}', i + 1) : t('Otwórz folder „duplicates”')), value: 'f' + i }));
  buttons.push({ label: 'OK', value: 'ok', primary: true });
  const title = !res.cancelled ? t('Gotowe') : action === 'move' ? t('Przenoszenie przerwane') : t('Usuwanie przerwane');
  dialog({ title, body, buttons }).then((v) => {
    if (v === 'undo') undoDups(res.undo);
    else if (typeof v === 'string' && v[0] === 'f') fire('/api/openfolder', { path: res.folders[+v.slice(1)] });
  });
}

async function undoDups(token) {
  let res;
  try { res = await post('/api/dups/undo', { token }); } catch (err) { showError(err); return; }
  poll(); // the files come back with the rescan
  dialog({
    title: t('Cofnięto'),
    body: `<p>${t('Wróciło na swoje miejsca: {0}.', `<b>${plikow(res.done)}</b>`)}</p>${failedList(res.failed)}`,
    buttons: [{ label: 'OK', value: true, primary: true }],
  });
}

async function applyDups(action) {
  const items = [];
  for (const g of S.dupGroups) for (const p of g) if (dupSel.has(p.id)) items.push(p);
  if (!items.length) return;
  // no copy is left behind here: the same questions as for photos selected in the grid
  if (S.dupMode === 'bad') { if (action === 'move') moveTo(items); else trashItems(items); return; }
  if (await confirmDups(action, items)) runDups(action, items, S.dupMode === 'folders' ? foldMainPath() : null);
}

// ---- #10: automatic clean-up. Only files with identical content (SHA-256) — never a file that only has the same
// name and size. In every group the original stays (keeperOf, as "Zaznacz kopie"); nothing is deleted for good.
async function autoClean() {
  if (S.dupMode !== 'content' || !S.hash) return; // the button is there only with the list of identical files
  const items = [];
  for (const g of S.dupGroups) { const keep = keeperOf(g); for (const p of g) if (p !== keep) items.push(p); }
  if (!items.length) {
    dialog({ title: t('Posprzątaj duplikaty automatycznie'), body: `<p>${esc(t('Nie ma kopii o identycznej zawartości.'))}</p>`, buttons: [{ label: 'OK', value: true, primary: true }] });
    return;
  }
  cleanDups(t('Posprzątaj duplikaty automatycznie'), items);
}
/** Asks what to do with the copies (aside or to the Recycle Bin), then does it. keep: the main folder, if there is one. */
async function cleanDups(title, items, keep = null) {
  const n = items.length, groups = groupsOf(items);
  const opt = (v, on, title, badge, sub, more = '') => `<label class="dopt"><input type="radio" name="dupCleanAct" value="${v}"${on ? ' checked' : ''}><div><b>${esc(title)}${badge ? `<span class="drec">${esc(badge)}</span>` : ''}</b><span>${esc(sub)}</span>${more}</div></label>`;
  const extra = `<div class="dsec">${esc(t('Co zrobić z kopiami?'))}</div>`
    + opt('move', true, t('Przenieś do folderu „duplicates”'), t('bezpieczne'), t('Zostają na dysku, ale Fototeka ich nie pokaże.'), dupPlace(items))
    + opt('trash', false, t('Usuń do Kosza'), '', t('Miejsce zwolni się po opróżnieniu Kosza. Do tego czasu pliki można przywrócić.'));
  let action = 'move';
  const label = (v) => (v === 'trash' ? t('Usuń {0} do Kosza', duplikatow(n)) : t('Przenieś {0}', duplikatow(n)));
  const act = await dialog({
    title,
    body: dupDialogBody(items, [
      ['copies', '', kopii(n), t('identycznych plików')],
      ['size', '', fmtSize(sizeOf(items)), t('zajmują')],
      ['ok', 'green', `${nf.format(groups)} ${plural(groups, 'oryginał', 'oryginały', 'oryginałów')}`, t('zostaje na miejscu')],
    ], extra),
    buttons: [{ label: t('Anuluj'), value: false }, { label: label('move'), value: 'go', primary: true }],
    init: (body) => {
      // the main button says what will happen; "Usuń" turns it red
      const btn = $('#modalActs .primary');
      // on the two choices, not on the window: that one stays and shows the next questions too
      body.querySelectorAll('input[name=dupCleanAct]').forEach((r) => r.addEventListener('change', () => {
        action = r.value === 'trash' ? 'trash' : 'move';
        btn.textContent = label(action);
        btn.classList.toggle('danger', action === 'trash');
      }));
    },
  });
  if (act === 'go') runDups(action, items, keep);
}
$('#dupClean').addEventListener('click', autoClean);

$('#dupMove').addEventListener('click', () => applyDups('move'));
$('#dupTrash').addEventListener('click', () => applyDups('trash'));

$('#dupList').addEventListener('click', (e) => {
  const b = e.target.closest('[data-try]');
  if (b) $(`#dupModeSeg [data-dupmode="${b.dataset.try}"]`).click();
});
