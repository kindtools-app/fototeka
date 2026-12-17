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
  if (S.dupMode === 'content') {
    groups = S.hash ? S.hash.groups.map((ids) => ids.map((id) => S.byId.get(id)).filter(Boolean)) : [];
  } else if (S.dupMode === 'similar') {
    // series / near-identical shots (Similar.cs): in shooting order, newest series first, with the suggested best shot
    groups = (S.similar ? S.similar.groups : []).map((g) => {
      const items = g.ids.map((id) => S.byId.get(id)).filter(Boolean).sort((a, b) => a.t.localeCompare(b.t));
      items.best = S.byId.get(g.best);
      return items;
    }).filter((g) => g.length > 1).sort((a, b) => b[0].t.localeCompare(a[0].t));
    S.dupGroups = prev ? keepOrder(groups, prev) : groups;
    S.dirty.dups = true;
    return; // (the duplicates badge counts real copies only)
  } else {
    const m = new Map();
    for (const p of S.photos) {
      const k = p.n.toLowerCase() + '|' + p.s;
      const g = m.get(k);
      if (g) g.push(p); else m.set(k, [p]);
    }
    groups = [...m.values()];
  }
  groups = groups
    .filter((g) => g.length > 1)
    .map((g) => g.sort((a, b) => (a.d + a.n).localeCompare(b.d + b.n)))
    .sort((a, b) => (b.length - 1) * b[0].s - (a.length - 1) * a[0].s);
  S.dupGroups = prev ? keepOrder(groups, prev) : groups;
  $('#dupBadge').textContent = S.dupGroups.length ? nf.format(S.dupGroups.length) : '';
  S.dirty.dups = true;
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

// The copy that stays when auto-selecting: shortest folder path (usually the original, not a backup copy).
function keeperOf(g) {
  return g.reduce((best, p) => (p.d.length < best.d.length || (p.d.length === best.d.length && p.d < best.d) ? p : best), g[0]);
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
    progress: (st) => `<div class="empty">${esc(t('Szukanie podobnych zdjęć i serii…'))} ${dupJobPct(st)}<br><small>${esc(t('Każde zdjęcie jest raz zmniejszane do odcisku 9×8 punktów; wyniki są zapamiętywane, więc następnym razem pójdzie szybko.'))}</small></div>`,
    done: (st) => { S.similar = { groups: st.groups }; },
  });
}

function ensureHashes() {
  dupJobRun('content', {
    start: '/api/hash/start',
    state: '/api/hash',
    progress: (st) => `<div class="empty">${esc(t('Porównywanie zawartości plików…'))} ${dupJobPct(st)}<br><small>${esc(t('Sprawdzane są tylko pliki, które mają taki sam rozmiar jak inny plik. Wyniki są zapamiętywane, więc następnym razem pójdzie szybciej.'))}</small></div>`,
    done: (st) => { S.hash = { groups: st.groups }; },
  });
}

function renderDups() {
  S.dirty.dups = false;
  const content = S.dupMode === 'content', similar = S.dupMode === 'similar';
  $('#dupNote').innerHTML = similar
    ? t('{0}: prawie identyczne ujęcia zrobione w odstępie do 5 minut. ★ = podpowiedź najlepszego (największa rozdzielczość i plik).', `<b>${esc(t('Podobne zdjęcia i serie'))}</b>`)
    : content
      ? t('Pliki o {0} (suma kontrolna SHA-256) — nawet jeśli mają różne nazwy.', `<b>${esc(t('identycznej zawartości'))}</b>`)
      : t('Pliki o {0} i {1}.', `<b>${esc(t('tej samej nazwie'))}</b>`, `<b>${esc(t('tym samym rozmiarze'))}</b>`);
  const groups = S.dupGroups;
  const list = $('#dupList');
  if (content && !S.hash && S.photos.length) {
    $('#dupBar').hidden = true;
    $('#dupSummary').textContent = '';
    ensureHashes();
    return;
  }
  $('#dupAuto').textContent = similar ? t('Zaznacz słabsze ujęcia (zostaw ★ najlepsze)') : t('Zaznacz kopie (zostaw 1 w grupie)');
  if (similar && !S.similar && S.photos.length) {
    $('#dupBar').hidden = true;
    $('#dupSummary').textContent = '';
    ensureSimilar();
    return;
  }
  $('#dupBar').hidden = !groups.length;
  if (!groups.length) {
    $('#dupSummary').textContent = '';
    // nothing of this kind: offer the other two kinds right here
    const others = [['name', t('Nazwa + rozmiar')], ['content', t('Identyczna zawartość')], ['similar', t('Podobne / serie')]].filter(([m]) => m !== S.dupMode);
    const tryOthers = S.photos.length
      ? `<div class="empty-try">${esc(t('Sprawdź też:'))} ${others.map(([m, l]) => `<button class="chip-btn" data-try="${m}">${esc(l)}</button>`).join('')}</div>` : '';
    list.innerHTML = `<div class="empty">${esc(!S.photos.length ? t('Najpierw wybierz folder ze zdjęciami.') : similar ? t('Nie znaleziono serii ani podobnych zdjęć.') : t('Nie znaleziono duplikatów.'))}${tryOthers}</div>`;
    return;
  }
  let files = 0, waste = 0;
  for (const g of groups) { files += g.length; waste += g.reduce((a, p) => a + p.s, 0) - (g.best || keeperOf(g)).s; }
  $('#dupSummary').textContent = similar
    ? `${nf.format(groups.length)} ${plural(groups.length, 'seria', 'serie', 'serii')} · ${plikow(files)} · ${t('bez najlepszych ujęć: {0}', fmtSize(waste))}`
    : `${nf.format(groups.length)} ${plural(groups.length, 'grupa', 'grupy', 'grup')} · ${plikow(files)} · ${t('zbędne kopie zajmują {0}', fmtSize(waste))}`;
  const T = {
    sel: esc(t('Zaznacz do przeniesienia / usunięcia')),
    best: `<b class="best" title="${esc(t('Podpowiedź: największa rozdzielczość i plik'))}">★ ${esc(t('najlepsze'))}</b> · `,
    fileDate: ` (${esc(t('data pliku'))})`,
    reveal: esc(t('Pokaż w folderze')),
  };

  list.innerHTML = groups.map((g, gi) => {
    const names = [...new Set(g.map((p) => p.n))];
    const title = similar ? esc(t('Seria: {0}', fmtDate(g[0].t)))
      : names.length === 1 ? esc(names[0]) : esc(names.slice(0, 3).join(' · ')) + (names.length > 3 ? ' …' : '');
    const head = similar ? `${g.length} ${plural(g.length, 'zdjęcie', 'zdjęcia', 'zdjęć')} · ${fmtSize(g.reduce((a, p) => a + p.s, 0))}`
      : `${fmtSize(g[0].s)} · ${g.length} ${plural(g.length, 'kopia', 'kopie', 'kopii')}${names.length > 1 ? ' · ' + esc(t('różne nazwy')) : ''}`;
    return `
    <div class="dup">
      <div class="dup-h"><b>${title}</b><span>${head}</span></div>
      ${g.map((p, i) => `
        <div class="dup-r${dupSel.has(p.id) ? ' sel' : ''}" data-id="${p.id}">
          <input type="checkbox" data-sel="${p.id}" data-g="${gi}" ${dupSel.has(p.id) ? 'checked' : ''} title="${T.sel}">
          ${tileHtml(p, `data-g="${gi}" data-i="${i}"`)}
          <div class="path">${esc(fullPath(p))}<div>${g.best === p ? T.best : ''}${esc(fmtDate(p.t))}${p.e ? '' : T.fileDate}${p.c ? ' · ' + esc(p.c) : ''}${similar ? ` · ${p.w ? `${p.w}×${p.h} · ` : ''}${fmtSize(p.s)}` : ''}</div></div>
          <button data-reveal="${p.id}">${T.reveal}</button>
        </div>`).join('')}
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

$('#dupList').addEventListener('click', (e) => {
  const r = e.target.closest('[data-reveal]');
  if (r) { reveal(S.byId.get(+r.dataset.reveal)); return; }
  const cb = e.target.closest('[data-sel]');
  if (cb) {
    const id = +cb.dataset.sel;
    const g = S.dupGroups[+cb.dataset.g];
    if (cb.checked && g.every((p) => p.id === id || dupSel.has(p.id))) {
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
  for (const g of S.dupGroups) {
    const keep = g.best || keeperOf(g); // series: the suggested best shot stays
    for (const p of g) setRowSel(p.id, p !== keep);
  }
  updateDupSel();
});
$('#dupNone').addEventListener('click', () => {
  for (const id of [...dupSel]) setRowSel(id, false);
  updateDupSel();
});

async function applyDups(action) {
  const items = [];
  for (const g of S.dupGroups) for (const p of g) if (dupSel.has(p.id)) items.push(p);
  if (!items.length) return;
  const n = items.length;
  const files = `${plikow(n)} (${fmtSize(items.reduce((a, p) => a + p.s, 0))})`;
  const more = n - 12;
  const preview = `<ul>${items.slice(0, 12).map((p) => `<li>${esc(fullPath(p))}</li>`).join('')}${more > 0 ? `<li>… ${esc(t('i {0} {1}', nf.format(more), plural(more, 'inny', 'inne', 'innych')))}</li>` : ''}</ul>`;
  const ok = await dialog(action === 'move'
    ? {
      title: t('Przenieść duplikaty?'),
      body: `<p>${t('{0} {1} do folderu {2} w głównym folderze, z którego pochodzi dany plik (podfoldery zostaną zachowane).', plural(n, 'Przeniesiony zostanie', 'Przeniesione zostaną', 'Przeniesionych zostanie'), esc(files), '<b>„duplicates”</b>')}</p>${preview}<p class="muted">${esc(t('Folder „duplicates” jest pomijany przy skanowaniu. Gdy się upewnisz, że niczego nie brakuje, możesz go usunąć ręcznie.'))}</p>`,
      buttons: [{ label: t('Anuluj'), value: false }, { label: t('Przenieś'), value: true, primary: true }],
    }
    : {
      title: t('Usunąć duplikaty do Kosza?'),
      body: `<p>${esc(t('Do Kosza Windows {0} {1}.', plural(n, 'trafi', 'trafią', 'trafi'), files))}</p>${preview}<p class="muted">${esc(t('Pliki można przywrócić z Kosza. Na dyskach bez Kosza (np. sieciowych) Windows zapyta, czy usunąć je na stałe.'))}</p>`,
      buttons: [{ label: t('Anuluj'), value: false }, { label: t('Usuń do Kosza'), value: true, danger: true }],
    });
  if (!ok) return;

  let res;
  try {
    res = await post('/api/dups/apply', { ids: items.map((p) => p.id), action, mode: S.dupMode });
  } catch (err) { showError(err); return; }
  for (const p of items) dupSel.delete(p.id);
  removeLocal(res.removed, res.gen);

  const body = `<p>${action === 'move' ? t('Przeniesiono: {0}.', `<b>${plikow(res.done)}</b>`) : t('Usunięto do Kosza: {0}.', `<b>${plikow(res.done)}</b>`)}</p>${failedList(res.failed)}`;
  const buttons = [];
  (res.folders || []).forEach((f, i) => buttons.push({ label: (res.folders.length > 1 ? t('Otwórz „duplicates” {0}', i + 1) : t('Otwórz folder „duplicates”')), value: 'f' + i }));
  buttons.push({ label: 'OK', value: 'ok', primary: true });
  dialog({ title: t('Gotowe'), body, buttons }).then((v) => {
    if (typeof v === 'string' && v[0] === 'f') fire('/api/openfolder', { path: res.folders[+v.slice(1)] });
  });
}
$('#dupMove').addEventListener('click', () => applyDups('move'));
$('#dupTrash').addEventListener('click', () => applyDups('trash'));

$('#dupList').addEventListener('click', (e) => {
  const b = e.target.closest('[data-try]');
  if (b) $(`#dupModeSeg [data-dupmode="${b.dataset.try}"]`).click();
});
