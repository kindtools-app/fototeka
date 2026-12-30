'use strict';

// ---------------------------------------------------------------- devices: automatic backup
// Phones (MTP), memory cards, USB sticks and cameras. Per device: auto backup on/off, copy or move, destination.
const DEV = { list: [], jobs: new Map(), timer: 0, fast: false, open: new Map() }; // open: device id → its settings are unfolded
const DEV_ICON = { phone: '📱', drive: '💾' };

// (fototeka#92) What the "Urządzenia" button says while something runs, in its coloured badge instead of its name: "⟳ Szukam zdjęć…",
// "⟳ Kopia 45%", for a moment "✓ Skopiowano 32", then "Urządzenia" again. The percentage counts up smoothly to each new
// value (the server is asked every 1.5 s) instead of jumping; the badge is built once per state, so the turning does not
// restart. Narrow window (body.tight2): only ⟳ / ✓ and the percentage; the tooltip says the rest.
const DEVB = { shown: 0, target: null, from: 0, at: 0, raf: 0, text: null, sum: 0, bad: false, timer: 0 };
const devBadgeHtml = (st, pct) => `<span${st.spin ? ' class="spin"' : ''}>${st.sym}</span><span class="w"> ${esc(st.text)}</span><span class="pct">${pct || ''}</span>`;
const DEV_ST = {
  scan: () => ({ sym: '⟳', spin: true, text: t('Szukam zdjęć…') }),
  copy: () => ({ sym: '⟳', spin: true, text: t('Kopia') }),
  sort: () => ({ sym: '⟳', spin: true, text: t('Porządkuję…') }),
  ask: () => ({ sym: '⏸', text: t('Kopia czeka') }),
  done: (n) => ({ sym: '✓', text: t('Skopiowano {0}', nf.format(n)) }),
};
let headerFit = () => {}; // main.js: how much of the header fits
function devBadge(state, pct = null, n = 0) {
  const b = $('#devBadge'), st = state && DEV_ST[state](n), text = st ? st.sym + st.text : '';
  if (DEVB.text !== text) {
    DEVB.text = text;
    b.innerHTML = st ? devBadgeHtml(st) : '';
    $('#devBtn').classList.toggle('busy', !!st);
    b.classList.toggle('done', state === 'done');
    DEVB.target = null;
    devMinWidth();
    headerFit();
  }
  b.classList.toggle('copying', state === 'copy');
  if (pct == null) { if (st) b.querySelector('.pct').textContent = ''; DEVB.target = null; return; }
  if (DEVB.target == null) DEVB.shown = pct; // first value: no count-up from 0
  DEVB.from = DEVB.shown; DEVB.target = pct; DEVB.at = performance.now();
  if (!DEVB.raf) DEVB.raf = requestAnimationFrame(devBadgeStep);
}
// one width from the search to the end of the copy, so the tabs next to it do not move with every change
function devMinWidth() {
  const b = $('#devBadge');
  b.style.minWidth = '';
  if (!DEVB.text) return;
  const now = b.innerHTML;
  let w = 0;
  for (const [st, pct] of [[DEV_ST.scan()], [DEV_ST.copy(), ' 100%'], [DEV_ST.done(999)]]) { b.innerHTML = devBadgeHtml(st, pct); w = Math.max(w, b.offsetWidth); }
  b.innerHTML = now;
  if (w) b.style.minWidth = w + 'px';
}
function devBadgeStep(now) {
  DEVB.raf = 0;
  if (DEVB.target == null) return;
  const k = Math.min(1, (now - DEVB.at) / 1500); // about one refresh interval
  DEVB.shown = DEVB.from + (DEVB.target - DEVB.from) * k;
  const el = $('#devBadge .pct');
  if (el) el.textContent = ' ' + Math.floor(DEVB.shown) + '%';
  if (k < 1) DEVB.raf = requestAnimationFrame(devBadgeStep);
}

// bytes of a backup's new files dealt with so far, the file being read included
// The bytes of the file being read count until it is done, but its temp file is moved away a moment before the file
// is added to doneBytes (and a file already backed up may be read again to compare): the sum can dip for a second.
// The bar only goes forward: the highest value seen in this job is kept.
const devDoneMax = new Map(); // job (start and total) -> bytes
function devBytesDone(j) {
  const v = Math.min(j.totalBytes, j.doneBytes + (j.current ? j.currentBytes : 0));
  const k = j.started + '|' + j.totalBytes, best = Math.max(v, devDoneMax.get(k) || 0);
  devDoneMax.set(k, best);
  return best;
}

function devRunning(d) { return d.job && (d.job.phase === 'scan' || d.job.phase === 'copy' || d.job.phase === 'ask'); }

// Little space would be left on the backup drive after the copy: the backup waits for the user's answer.
async function devAskSpace(d) {
  const s = d.job.space;
  const go = await dialog({
    title: t('Mało miejsca na dysku'),
    body: `<p>${esc(t('Kopia z {0}: nowe zdjęcia i filmy zajmą {1}. Na dysku {2} jest wolne {3}, więc po kopii zostanie tylko {4}.', d.name, fmtSize(s.needed), s.drive, fmtSize(s.free), fmtSize(s.free - s.needed)))}</p>`
      + `<p>${esc(t('Kopiować mimo to?'))}</p>`,
    buttons: [{ label: t('Nie kopiuj'), value: false }, { label: t('Kopiuj'), value: true, primary: true }],
  });
  try { const r = await post('/api/devices/space', { id: d.id, go: !!go }); devUpdate(r.devices, r.reminder); }
  catch { /* the backup was cancelled meanwhile */ }
}

async function devFetch(refresh) {
  try {
    const r = refresh ? await post('/api/devices/refresh') : await api('/api/devices');
    devUpdate(r.devices || [], r.reminder);
  } catch { /* server busy */ }
}

// Called on every refresh: badge, notifications for jobs that started / finished, the open window.
function devUpdate(list, reminder) {
  DEV.list = list;
  if (reminder) DEV.reminder = reminder;
  // (a quick re-check of a locked phone does not count as a running backup)
  const running = list.filter((d) => devRunning(d) && !(d.job.retry && d.job.phase === 'scan'));
  // a turning ⟳ with the percentage while a backup copies: a big video takes minutes and must not look stuck
  const copying = running.filter((d) => d.job.phase === 'copy' && d.job.totalBytes > 0);
  const all = copying.reduce((a, d) => a + d.job.totalBytes, 0);
  const got = copying.reduce((a, d) => a + devBytesDone(d.job), 0);
  const backups = running.filter((d) => d.job.kind !== 'sort'), names = (l) => l.map((d) => d.name).join(', ');
  $('#devBtn').title = backups.length ? t('Trwa kopiowanie: {0}', names(backups))
    : running.length ? t('Trwa porządkowanie folderów: {0}', names(running))
      : t('Telefony, karty pamięci, aparaty — automatyczna kopia zdjęć');
  if (running.length && DEVB.timer) { clearTimeout(DEVB.timer); DEVB.timer = 0; }
  for (const d of list) {
    if (d.job && d.job.phase === 'ask' && d.job.space && DEV.asked !== d.id + d.job.started) {
      DEV.asked = d.id + d.job.started; // once per backup
      devAskSpace(d);
    }
    const prev = DEV.jobs.get(d.id);
    const key = d.job ? d.job.started + d.job.phase : '';
    // a locked phone is tried again every few seconds: quiet, unless a try gets somewhere
    const quiet = d.job && d.job.retry && (devRunning(d) || d.job.waiting);
    if (d.job && prev !== undefined && prev !== key && !quiet) {
      if (devRunning(d) && d.job.auto && !(prev && prev.startsWith(d.job.started))) toast(t('Automatyczna kopia: {0}…', d.name));
      else if (!devRunning(d) && d.job.kind === 'sort') {
        const j = d.job;
        toast(j.phase === 'error' ? t('Porządkowanie {0}: zatrzymane — {1}', d.name, j.message)
          : (j.phase === 'cancelled' ? t('Porządkowanie {0} przerwane: przeniesiono {1} plików do folderów rok\\miesiąc', d.name, nf.format(j.copied))
            : t('Porządkowanie {0}: przeniesiono {1} plików do folderów rok\\miesiąc', d.name, nf.format(j.copied)))
            + (j.failed ? ', ' + t('błędy: {0}', j.failed) : ''));
        if (j.copied > 0) poll();
      }
      else if (!devRunning(d)) {
        const j = d.job;
        if (j.phase === 'done' && !j.failed) DEVB.sum += j.copied; else DEVB.bad = true;
        toast(j.phase === 'error' ? t('Kopia z {0}: błąd — {1}', d.name, j.message)
          : (j.phase === 'cancelled' ? (j.message ? t('Kopia z {0}: {1}', d.name, j.message) : t('Kopia z {0} przerwana: skopiowano {1}, pominięto {2}', d.name, nf.format(j.copied), nf.format(j.skipped)))
            : t('Kopia z {0}: skopiowano {1}, pominięto {2}', d.name, nf.format(j.copied), nf.format(j.skipped)))
            + (j.moved ? ', ' + t('usunięto z urządzenia {0}', nf.format(j.moved)) : '') + (j.failed ? ', ' + t('błędy: {0}', j.failed) : ''));
        // the backup folder may have been added to the library (also when nothing was new: all skipped); the server
        // adds it a moment after it reports the job done, so ask once more a little later
        if (j.copied > 0 || j.skipped > 0) { poll(); setTimeout(poll, 1500); }
      }
    }
    DEV.jobs.set(d.id, key);
  }
  if (running.length) {
    const is = (phase) => backups.some((d) => d.job.phase === phase);
    // files are copied already while a big phone is still being listed: that is a copy too, without a percentage yet
    devBadge(is('copy') || backups.some((d) => d.job.phase === 'scan' && d.job.copied > 0) ? 'copy' : is('scan') ? 'scan' : is('ask') ? 'ask' : 'sort',
      all ? Math.min(99, 100 * got / all) : null);
  } else if (!DEVB.timer) {
    // ✓ only when everything went well and something new was copied; the message (toast) tells the other endings
    if (DEVB.sum && !DEVB.bad) {
      devBadge('done', null, DEVB.sum);
      DEVB.timer = setTimeout(() => { DEVB.timer = 0; devBadge(null); }, 10000);
    } else devBadge(null);
    DEVB.sum = 0; DEVB.bad = false;
  }
  if (!$('#dev').hidden) { devRender(); devRemindRender(); }
  // a backup started or ended: ask more or less often (only once the regular checks run, see main.js)
  if (DEV.timer && DEV.fast !== devFast()) devStartPolling();
}

// often while the window is open or a backup runs, rarely otherwise
const devFast = () => !$('#dev').hidden || DEV.list.some(devRunning);
function devStartPolling() {
  clearInterval(DEV.timer);
  DEV.fast = devFast();
  DEV.timer = setInterval(() => devFetch(false), DEV.fast ? 1500 : 5000);
}

async function openDevices() {
  if ($('#dev').hidden) { focusKeep('#dev'); DEV.open.clear(); }
  $('#dev').hidden = false;
  $('#devList').innerHTML = `<div class="dev-empty">${et('Szukam urządzeń…')}</div>`;
  $('#devList').dataset.ids = ''; // the cards were replaced: the next render must build them again (it stayed on "Szukam…" on reopening)
  await devFetch(true);
  devRender();
  devStartPolling();
}
function closeDevices() { $('#dev').hidden = true; focusBack('#dev'); devStartPolling(); }

// the reminder is off for all devices (at the top): the switch of each device keeps its setting, but does nothing
const devNoRemind = () => !!DEV.reminder && !DEV.reminder.enabled;
const devCfgKey = (d) => [d.connected, d.auto, d.mode, d.dest, d.scope, d.layout, d.addToLibrary, d.remind, d.saved, devRunning(d), d.flat, devNoRemind()].join('|');

function devRender() {
  const box = $('#devList');
  if (!DEV.list.length) {
    box.innerHTML = `<div class="dev-empty">${et('Nie widzę żadnego urządzenia.')}<br>
      ${t('Podłącz {0} kablem USB i wybierz na nim tryb {1} (odblokuj ekran),', `<b>${et('telefon')}</b>`, `<b>${et('„Przesyłanie plików”')}</b>`)}<br>
      ${t('albo włóż {0}, {1} lub podłącz {2}.', `<b>${et('kartę pamięci')}</b>`, `<b>${et('pendrive')}</b>`, `<b>${et('aparat / kamerkę')}</b>`)}</div>`;
    box.dataset.ids = '';
    return;
  }
  const ids = DEV.list.map((d) => d.id + ':' + devCfgKey(d)).join(',');
  if (box.dataset.ids !== ids) {
    // structure changed (device plugged in/out, settings saved): rebuild; otherwise only live parts are refreshed,
    // so an open drop-down is not closed by the refresh
    box.dataset.ids = ids;
    box.innerHTML = DEV.list.map(devCardHtml).join('');
  }
  for (const d of DEV.list) {
    const card = box.querySelector(`.dev-card[data-id="${CSS.escape(d.id)}"]`);
    if (card) devLive(card, d);
  }
}

/** The settings of a device in one sentence; its choices are under "Zmień ustawienia". */
function devSaysHtml(d) {
  const all = d.scope === 'all', to = `<b>${esc(d.dest)}</b>`;
  return d.mode === 'move'
    ? `${all ? t('Przenosi wszystkie zdjęcia i filmy do: {0}', to) : t('Przenosi zdjęcia z aparatu do: {0}', to)} <span class="warn">${et('Po skopiowaniu znikną z urządzenia.')}</span>`
    : all ? t('Kopiuje wszystkie zdjęcia i filmy do: {0}', to) : t('Kopiuje zdjęcia z aparatu do: {0}', to);
}
const devSetText = (open) => (open ? t('Zwiń ustawienia') + ' ▴' : t('Zmień ustawienia') + ' ▾');

function devCardHtml(d) {
  if (!DEV.open.has(d.id)) DEV.open.set(d.id, !d.saved); // a new device: unfolded, and it stays so after the first change
  const open = DEV.open.get(d.id);
  const id = esc(d.id);
  const sel = (name, value, opts) => `<select data-k="${name}">${opts.map(([v, l]) => `<option value="${v}" ${v === value ? 'selected' : ''}>${l}</option>`).join('')}</select>`;
  const running = devRunning(d);
  return `<div class="dev-card${d.connected ? '' : ' off'}" data-id="${id}">
    <div class="dev-top">
      <span class="dev-ic">${DEV_ICON[d.kind] || '💾'}</span>
      <div><div class="dev-name">${esc(d.name)}</div>
        <div class="dev-sub">${d.kind === 'phone' ? et('Telefon / aparat') : et('Karta pamięci / dysk USB')}${d.letter ? ' · ' + esc(d.letter) : ''}</div></div>
      <span class="spacer"></span>
      <span class="dev-st${d.connected ? ' on' : ''}">${d.connected ? et('podłączone') : et('niepodłączone')}</span>
    </div>
    <label class="switch"><input type="checkbox" data-k="auto" ${d.auto ? 'checked' : ''}> ${et('Automatyczna kopia po podłączeniu')}</label>
    <div class="dev-says"><span>${devSaysHtml(d)}</span><button type="button" class="keepw" data-act="set" data-w="${esc(devSetText(true) + '\n' + devSetText(false))}" aria-expanded="${open}">${esc(devSetText(open))}</button></div>
    <div class="dev-grid"${open ? '' : ' hidden'}>
      <span>${et('Co zrobić')}</span><div class="row">${sel('mode', d.mode, [['copy', et('Kopiuj (zdjęcia zostają na urządzeniu)')], ['move', et('Przenieś (usuń z urządzenia po skopiowaniu)')]])}
        ${d.mode === 'move' ? `<span class="warn">${et('pliki są usuwane z urządzenia')}</span>` : ''}</div>
      <span>${et('Skąd')}</span><div class="row">${sel('scope', d.scope, [['dcim', et('Zdjęcia zrobione aparatem')], ['all', et('Wszystkie zdjęcia i filmy na urządzeniu')]])}</div>
      <span>${et('Dokąd')}</span><div class="row"><span class="path" title="${esc(d.dest)}">${esc(d.dest)}</span>
        <button type="button" data-act="dest">${et('Zmień…')}</button><button type="button" data-act="open" title="${et('Otwórz folder w Eksploratorze')}">📂</button></div>
      <span>${et('Foldery')}</span><div class="row">${sel('layout', d.layout, [['month', et('Rok \\ miesiąc (np. 2024\\2024-07)')], ['device', et('Tak jak na urządzeniu')], ['flat', et('Wszystko w jednym folderze (wolne przy tysiącach zdjęć)')]])}</div>
      ${d.flat > 0 && !running ? `<span></span><div class="row dev-flat"><span>${et('Bezpośrednio w folderze kopii leży {0} {1}.', nf.format(d.flat), plural(d.flat, 'zdjęcie', 'zdjęcia', 'zdjęć'))}</span>
        <button type="button" data-act="sort">${et('Uporządkuj w foldery rok \\ miesiąc…')}</button></div>` : ''}
      <span></span><label class="check"><input type="checkbox" data-k="addToLibrary" ${d.addToLibrary ? 'checked' : ''}> ${et('Pokazuj skopiowane zdjęcia w Fototece')}</label>
      <span></span><label class="check${devNoRemind() ? ' off' : ''}" title="${et('Okienko przypomnienia, gdy ostatnia kopia z tego urządzenia jest starsza niż ustawiona u góry liczba dni')}"><input type="checkbox" data-k="remind" ${d.remind ? 'checked' : ''}${devNoRemind() ? ' disabled' : ''}> ${devNoRemind() ? et('Przypominaj o kopii z tego urządzenia (przypomnienia są wyłączone u góry)') : et('Przypominaj o kopii z tego urządzenia')}</label>
    </div>
    <div class="dev-acts">
      <div class="dev-last"></div>
      ${d.saved && !d.connected ? `<button type="button" data-act="forget">${et('Zapomnij urządzenie')}</button>` : ''}
      ${running ? `<button type="button" data-act="cancel">${et('Przerwij')}</button>`
        : `<button type="button" class="primary" data-act="run" ${d.connected ? '' : 'disabled'}>${d.mode === 'move' ? et('Skopiuj i usuń z urządzenia') : et('Uruchom kopię teraz')}</button>`}
    </div>
    <div class="dev-prog" hidden></div>
  </div>`;
}

// last change of each job's counters (device id → { sig, at }): tells a phone that is busy listing from a stalled job
const devStill = new Map();

// live parts of a card: last result and progress
function devLive(card, d) {
  card.querySelector('.dev-last').textContent = d.lastRun
    ? t('Ostatnio: {0} — {1}', fmtDate(d.lastRun), d.lastResult || '') +
      // the last run failed or was cancelled: when the device was last backed up in full (what the reminder counts from)
      (d.lastOk && d.lastOk !== d.lastRun ? ' ' + t('(ostatnia pełna kopia: {0})', fmtDate(d.lastOk)) : '')
    : (d.saved ? t('Kopii jeszcze nie było.') : t('Ustawienia zapiszą się po pierwszej zmianie.'));
  const pr = card.querySelector('.dev-prog');
  const j = d.job;
  if (!j || (!devRunning(d) && j.phase === 'done' && !j.failed)) { pr.hidden = true; return; }
  pr.hidden = false;
  const scanning = j.phase === 'scan';
  // while listing, the total still grows (and files are already copied): no percentage, a moving bar instead
  // by bytes when the sizes are known (a big video moves the bar while it is read), else by files
  const pct = scanning ? 0 : j.totalBytes > 0 ? Math.min(100, Math.floor(100 * devBytesDone(j) / j.totalBytes))
    : j.total ? Math.round(100 * j.done / j.total) : 0;
  const sig = `${j.phase}|${j.total}|${j.done}`, st = devStill.get(d.id);
  if (!st || st.sig !== sig) devStill.set(d.id, { sig, at: Date.now() });
  // a phone lists a big folder (thousands of photos) in one go: the counter stands still meanwhile
  const stuck = scanning && j.kind !== 'sort' && d.kind === 'phone' && st && st.sig === sig && Date.now() - st.at > 8000;
  const head = j.kind === 'sort'
    ? (j.phase === 'scan' ? et('Porządkowanie: liczę zdjęcia w folderze kopii…')
      : j.phase === 'copy' ? et('Porządkowanie: {0} z {1} · przeniesiono {2} do folderów rok\\miesiąc', nf.format(j.done), nf.format(j.total), nf.format(j.copied))
      : j.phase === 'error' ? `<span class="err">${et('Porządkowanie zatrzymane: {0}', j.message)}</span>`
      : j.phase === 'cancelled' ? et('Porządkowanie przerwane (przeniesiono {0}).', nf.format(j.copied))
      : et('Uporządkowano: przeniesiono {0} plików.', nf.format(j.copied)))
    : scanning ? et('Szukam zdjęć na urządzeniu… znaleziono {0}', nf.format(j.total))
      + (j.done ? ' · ' + et('skopiowano {0} ({1}), pominięto {2}', nf.format(j.copied), fmtSize(j.bytes), nf.format(j.skipped)) : '')
      + (stuck ? '<br>' + et('Telefon przygotowuje listę plików dużego folderu. Za pierwszym razem po podłączeniu może to chwilę potrwać.') : '')
    : j.phase === 'copy' ? `${et('{0} z {1}', nf.format(j.done), nf.format(j.total))} · ${et('skopiowano {0} ({1}), pominięto {2}', nf.format(j.copied), fmtSize(j.bytes), nf.format(j.skipped))}${j.moved ? ', ' + et('usunięto z urządzenia {0}', nf.format(j.moved)) : ''}`
    : j.phase === 'ask' ? et('Czekam na Twoją decyzję: po kopii zostanie mało miejsca na dysku {0}.', j.space ? j.space.drive : '')
    : j.phase === 'error' ? `<span class="err">${et('Błąd: {0}', j.message)}</span>`
    : j.phase === 'cancelled' ? (j.message ? esc(j.message) : et('Przerwano.')) : et('Gotowe.');
  // the bar is kept between refreshes, so its width glides to the new value (CSS transition) instead of jumping
  if (!pr.querySelector('.bar')) pr.innerHTML = '<div class="bar"><div></div></div><div class="dev-prog-text"></div>';
  const bar = pr.querySelector('.bar');
  bar.classList.toggle('busy', scanning);
  bar.classList.toggle('live', devRunning(d) && !scanning);
  bar.firstElementChild.style.width = (devRunning(d) ? pct : 100) + '%';
  pr.querySelector('.dev-prog-text').innerHTML = head
    + (j.current && devRunning(d) ? `<br><span title="${esc(j.current)}">${esc(j.current)}</span>${devFileProgress(j)}` : '')
    + (j.failed ? `<div class="err">${et('Nie udało się ({0}):', j.failed)} ${j.errors.map(esc).join('<br>')}</div>` : '');
}

// " · 1,2 GB z 3,4 GB (35%)" for the file being read; only the bytes so far when the device gives no size
function devFileProgress(j) {
  if (j.kind === 'sort' || !j.currentBytes) return '';
  if (j.currentSize > 0)
    return ' · ' + et('{0} z {1} ({2}%)', fmtSize(j.currentBytes), fmtSize(j.currentSize), Math.min(100, Math.floor(100 * j.currentBytes / j.currentSize)));
  return ' · ' + esc(fmtSize(j.currentBytes)) + '…';
}

async function devConfig(id, patch) {
  try { const r = await post('/api/devices/config', { id, ...patch }); devUpdate(r.devices, r.reminder); }
  catch (err) { showError(err); devRender(); }
}

$('#devBtn').addEventListener('click', openDevices);
$('#devClose').addEventListener('click', closeDevices);
$('#dev').addEventListener('mousedown', (e) => { if (e.target.id === 'dev') closeDevices(); });
$('#devList').addEventListener('change', async (e) => {
  const card = e.target.closest('.dev-card');
  const k = e.target.dataset.k;
  if (!card || !k) return;
  const id = card.dataset.id;
  const v = e.target.type === 'checkbox' ? e.target.checked : e.target.value;
  if (k === 'mode' && v === 'move') {
    const ok = await dialog({
      title: t('Przenosić zdjęcia z urządzenia?'),
      body: `<p>${t('Po skopiowaniu i sprawdzeniu każdego pliku Fototeka {0}. Telefony i karty pamięci nie mają Kosza, więc tego nie da się cofnąć na urządzeniu — kopie zostaną w folderze docelowym.', `<b>${et('usunie go z urządzenia')}</b>`)}</p>`,
      buttons: [{ label: t('Anuluj'), value: false }, { label: t('Tak, przenoś'), value: true, danger: true }],
    });
    if (!ok) { e.target.value = 'copy'; return; }
  }
  devConfig(id, { [k]: v });
});
$('#devList').addEventListener('click', async (e) => {
  const b = e.target.closest('[data-act]');
  const card = e.target.closest('.dev-card');
  if (!b || !card) return;
  const id = card.dataset.id;
  if (b.dataset.act === 'set') {
    const open = !DEV.open.get(id);
    DEV.open.set(id, open);
    card.querySelector('.dev-grid').hidden = !open;
    b.textContent = devSetText(open);
    b.setAttribute('aria-expanded', open);
    return;
  }
  try {
    if (b.dataset.act === 'run') { devUpdate((await post('/api/devices/run', { id })).devices); devStartPolling(); }
    else if (b.dataset.act === 'cancel') await post('/api/devices/cancel', { id });
    else if (b.dataset.act === 'forget') devUpdate((await post('/api/devices/forget', { id })).devices);
    else if (b.dataset.act === 'open') await post('/api/devices/opendest', { id });
    else if (b.dataset.act === 'sort') {
      const d = DEV.list.find((x) => x.id === id);
      const ok = await dialog({
        title: t('Uporządkować kopię w foldery rok \\ miesiąc?'),
        body: `<p>${t('{0} {1} z folderu {2} trafi do podfolderów według daty zrobienia, np. {3}.', nf.format(d.flat), plural(d.flat, 'zdjęcie', 'zdjęcia', 'zdjęć'), `<b>${esc(d.dest)}</b>`, '<code>2026\\2026-11</code>')}</p>
          <ul><li>${t('Pliki są tylko {0} — nic nie jest usuwane ani nadpisywane (ta sama nazwa w miesiącu dostaje dopisek „(2)”).', `<b>${et('przenoszone w obrębie tego folderu')}</b>`)}</li>
          <li>${et('Telefon nie jest używany, a lista skopiowanych plików zostaje zaktualizowana, więc następna kopia nie pobierze ich drugi raz.')}</li>
          <li>${t('Każde przeniesienie jest zapisane w dzienniku w folderze danych Fototeki ({0}).', '<code>Dane\\porzadkowanie</code>')}</li>
          <li>${et('Nowe kopie z tego urządzenia też będą trafiać do folderów rok \\ miesiąc.')}</li></ul>`,
        buttons: [{ label: t('Anuluj'), value: false }, { label: t('Uporządkuj'), value: true }],
      });
      if (ok) { devUpdate((await post('/api/devices/sort', { id })).devices); devStartPolling(); }
    }
    else if (b.dataset.act === 'dest') {
      const r = await post('/api/pickdest');
      if (r.path) devConfig(id, { dest: r.path });
    }
  } catch (err) { showError(err); }
});
window.addEventListener('keydown', (e) => {
  if ($('#dev').hidden || !$('#modal').hidden) return;
  if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); closeDevices(); }
  else if (!(e.target instanceof Element && e.target.matches('input[type=text], select'))) e.stopPropagation();
}, true);

// ---- backup reminder (Reminder.cs): a small window, also while Fototeka is closed (Windows Task Scheduler)
const remUnit = (n) => plural(n, 'dzień', 'dni', 'dni');
function devRemindRender() {
  const r = DEV.reminder;
  const box = $('#devRemind');
  if (!r) { box.hidden = true; return; }
  box.hidden = false;
  const key = [r.enabled, r.days, r.snoozeUntil].join('|');
  if (box.dataset.key === key || box.contains(document.activeElement)) return; // don't disturb typing
  box.dataset.key = key;
  box.innerHTML = `<label class="check"><input type="checkbox" id="remOn" ${r.enabled ? 'checked' : ''}> ⏰ ${et('Przypominaj, gdy ostatnia kopia jest starsza niż')}</label>
    <input type="number" id="remDays" aria-label="${et('Przypominaj, gdy ostatnia kopia jest starsza niż')} (${et('dni')})" min="1" max="3650" value="${r.days}" ${r.enabled ? '' : 'disabled'}> <span id="remUnit">${esc(remUnit(r.days))}</span>
    <div class="dev-remind-sub">${et('Okienko pojawia się w rogu ekranu także przy zamkniętej Fototece (raz dziennie).')}${
      r.enabled && r.snoozeUntil && new Date(r.snoozeUntil) > new Date() ? ' ' + et('Odłożone do {0}.', fmtDate(r.snoozeUntil, false)) : ''}</div>`;
}
async function devReminder(patch) {
  try { const r = await post('/api/devices/reminder', patch); $('#devRemind').dataset.key = ''; devUpdate(r.devices, r.reminder); }
  catch (err) { showError(err); $('#devRemind').dataset.key = ''; devRemindRender(); }
}
$('#devRemind').addEventListener('input', (e) => { if (e.target.id === 'remDays') $('#remUnit').textContent = remUnit(+e.target.value); });
$('#devRemind').addEventListener('change', (e) => {
  if (e.target.id === 'remOn') devReminder({ enabled: e.target.checked });
  else if (e.target.id === 'remDays') {
    const n = Math.round(+e.target.value);
    if (n >= 1 && n <= 3650) devReminder({ days: n }); else { e.target.value = DEV.reminder.days; $('#remUnit').textContent = remUnit(DEV.reminder.days); }
  }
});

// started from the reminder ("Otwórz Fototekę"): open the Devices window right away
if (new URLSearchParams(location.search).has('urzadzenia')) setTimeout(openDevices, 0);
