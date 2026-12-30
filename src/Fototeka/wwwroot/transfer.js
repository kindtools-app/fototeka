'use strict';
// "Kopiuj / przenieś…" in the selection bar (a small menu). The folder is chosen in the Windows window; the files go there in the
// background, with a progress window and "Przerwij" (Transfer.cs).

const moveGoes = (n, all) => t('Przenoszenie trwa: {0} z {1}', n, all), copyGoes = (n, all) => t('Kopiowanie trwa: {0} z {1}', n, all);

/** The folder chosen in the Windows window: { path, shown: do its photos show in Fototeka, free: bytes on its disk }; null = none. */
async function pickDest() {
  try { const r = await post('/api/pickdest'); return r.path ? r : null; } catch (err) { showError(err); return null; }
}
/** A warning when the files do not fit; '' when they do or it is not known. */
function roomHtml(to, items) {
  const need = items.reduce((a, p) => a + p.s, 0);
  return to.free != null && need > to.free
    ? `<p class="mv-note">${esc(t('Na tym dysku może zabraknąć miejsca: potrzeba {0}, wolne jest {1}.', fmtSize(need), fmtSize(to.free)))}</p>` : '';
}
const destHtml = (path) => `<p class="mv-dest">📁 <b>${esc(path)}</b></p>`;

/** folder: the name of an album copied as a whole; its files go to a folder of that name in the chosen one (Transfer.cs). */
async function copyTo(items, folder = '') {
  if (!items.length) return false;
  const to = await pickDest();
  if (!to) return false;
  const room = roomHtml(to, items);
  if (room && !await dialog({
    title: t('Skopiować mimo to?'),
    body: destHtml(to.path) + room + `<p class="muted">${et('Pliki, które już tam są, nie będą kopiowane drugi raz.')}</p>`,
    buttons: [{ label: t('Anuluj'), value: false }, { label: t('Kopiuj'), value: true, primary: true }],
  })) return false;
  return transfer(items, to, false, folder);
}

async function moveTo(items) {
  if (!items.length) return;
  const to = await pickDest();
  if (!to) return;
  // within one drive nothing is copied: no room is needed
  const drive = (path) => path.slice(0, 2).toLowerCase();
  const ok = await dialog({
    title: t('Przenieść {0}?', items.some((p) => p.v) ? plikow(items.length) : countText(items)),
    body: `<p>${et('Pliki znikną z obecnego folderu i trafią do:')}</p>${destHtml(to.path)}${awayHtml(items)}`
      + (to.shown ? '' : `<p class="mv-note">${et('Fototeka nie pokazuje tego folderu, więc przeniesione zdjęcia z niej znikną. Zostaną na dysku.')}</p>`)
      + roomHtml(to, items.filter((p) => drive(p.d) !== drive(to.path)))
      + `<p class="muted">${esc(t('Pliki o tej samej nazwie w folderze docelowym nie zostaną nadpisane — nowe dostaną dopisek (2), (3)…'))}</p>`,
    buttons: [{ label: t('Anuluj'), value: false }, { label: t('Przenieś'), value: true, primary: true }],
  });
  if (ok) transfer(items, to, true);
}

/** false = it did not start or its progress is not known. */
async function transfer(items, to, move, folder = '') {
  let job;
  try {
    const r = await post('/api/transfer', { ids: items.map((p) => p.id), dest: to.path, move, folder });
    job = r.job;
    if (folder) to = { ...to, path: r.dest };
  } catch (err) { showError(err); return false; }
  const res = await jobProgress(move ? t('Przenoszenie do: {0}', to.path) : t('Kopiowanie do: {0}', to.path), job, move ? moveGoes : copyGoes);
  if (!res) return false;
  if (res.rescan) poll(); else removeLocal(res.removed, res.gen);
  const there = res.there ? t('Już tam były: {0}.', plikow(res.there)) : '';
  if (res.error || res.cancelled || res.failed.length) {
    const title = res.cancelled ? (move ? t('Przenoszenie przerwane') : t('Kopiowanie przerwane'))
      : move ? t('Przenoszenie zakończone') : t('Kopiowanie zakończone');
    dialog({
      title,
      body: `<p>${move ? t('Przeniesiono: {0}.', `<b>${plikow(res.done)}</b>`) : t('Skopiowano: {0}.', `<b>${plikow(res.done)}</b>`)} ${there}</p>`
        + errorLine(res) + failedList(res.failed),
      buttons: [{ label: 'OK', value: true, primary: true }],
    });
    return true;
  }
  const what = move ? t('Przeniesiono {0} do {1}', plikow(res.done), to.path) : t('Skopiowano {0} do {1}', plikow(res.done), to.path);
  const note = move ? (to.shown ? '' : t('Fototeka nie pokazuje tego folderu, więc te zdjęcia z niej zniknęły.'))
    : to.shown ? t('Ten folder jest w Fototece, więc kopie pokażą się też w „Duplikatach”.') : '';
  if (res.done) toast([what, there, note].filter(Boolean).join('\n'));
  else toast(t('Wszystkie już tam były: {0}', to.path) + (move ? '' : '\n' + t('Nic nie zostało skopiowane drugi raz.')));
  return true;
}

const COPY_MOVE = [
  { act: 'copy', label: t('Kopiuj do…'), sub: t('Oryginały zostają na miejscu') },
  null,
  { act: 'move', label: t('Przenieś do…'), sub: t('Pliki znikną z obecnego folderu') },
];
async function copyMove(act, items) {
  const sel = isSelection(items);
  if (act === 'move') moveTo(items); else if (await copyTo(items) && sel) clearSel();
}
$('#selTo').addEventListener('click', (e) => barMenu(e.currentTarget, COPY_MOVE, (act) => copyMove(act, selectedItems())));
