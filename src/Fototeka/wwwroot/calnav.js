'use strict';
// Calendar navigator in the sidebar of the Zdjęcia tab (years → months → days); the grid shows the chosen period.

// ---------------------------------------------------------------- calendar navigator (sidebar)
// Levels: years → months of a year → days of a month.
// Left click: choose that period and go one level down. Right click (or the title): one level up.
const inPeriod = (p, P) => p.y === P.y && (P.m == null || (p.m === P.m && (P.d == null || +p.t.slice(8, 10) === P.d)));
function periodText(P) {
  if (P.d) return fmtDate(`${P.y}-${pad2(P.m)}-${pad2(P.d)}T00:00`, false);
  if (P.m) return `${MONTHS[P.m - 1]} ${P.y}`;
  return t('rok {0}', P.y);
}

function setPeriod(P, level) {
  S.period = P;
  if (P) { S.cal.y = P.y; if (P.m) S.cal.m = P.m; }
  S.cal.level = level;
  S.dirty.photos = true;
  if (S.view !== 'photos') setView('photos'); else renderPhotos();
  $('#photoScroll').scrollTop = 0;
}

function calUp() {
  const c = S.cal;
  if (c.level === 'days') setPeriod({ y: c.y }, 'months');
  else setPeriod(null, 'years');
}

function calStep(d) {
  const c = S.cal;
  if (c.level === 'months') setPeriod({ y: c.y + d }, 'months');
  else if (c.level === 'days') {
    let y = c.y, m = c.m + d;
    if (m < 1) { m = 12; y--; } else if (m > 12) { m = 1; y++; }
    setPeriod({ y, m }, 'days');
  }
}

function renderCalNav(base) {
  const nav = $('#sideNav');
  const c = S.cal, P = S.period;
  if (!S.photos.length) { nav.innerHTML = ''; return; }

  let title, cells = [], cls;
  const cell = (n, label, data, selected, extra = '') =>
    `<button class="cn-cell${n ? ' h' + level(n, cell.max) : ' zero'}${selected ? ' sel' : ''}" ${data} title="${esc(extra || label)}: ${n ? plikow(n) : esc(t('brak zdjęć'))}">`
    + `<span>${label}</span>${n ? `<small>${nf.format(n)}</small>` : ''}</button>`;

  if (c.level === 'years') {
    title = t('Wszystkie lata');
    cls = 'years';
    const counts = new Map();
    for (const p of base) counts.set(p.y, (counts.get(p.y) || 0) + 1);
    const ys = [...counts.keys()];
    if (ys.length) {
      cell.max = Math.max(...counts.values());
      const lo = Math.min(...ys), hi = Math.max(...ys);
      for (let y = hi; y >= lo; y--) cells.push(cell(counts.get(y) || 0, String(y), `data-y="${y}"`, P && P.y === y, t('Rok {0}', y)));
    }
  } else if (c.level === 'months') {
    title = String(c.y);
    cls = 'months';
    const counts = new Array(13).fill(0);
    for (const p of base) if (p.y === c.y) counts[p.m]++;
    cell.max = Math.max(1, ...counts);
    for (let m = 1; m <= 12; m++) cells.push(cell(counts[m], MONTHS_SHORT[m - 1], `data-m="${m}"`, false, `${MONTHS[m - 1]} ${c.y}`));
  } else {
    title = `${MONTHS[c.m - 1]} ${c.y}`;
    cls = 'days';
    const counts = new Array(32).fill(0);
    for (const p of base) if (p.y === c.y && p.m === c.m) counts[+p.t.slice(8, 10)]++;
    cell.max = Math.max(1, ...counts);
    for (const d of DAYS) cells.push(`<div class="cn-dow">${d}</div>`);
    const first = (new Date(c.y, c.m - 1, 1).getDay() + 6) % 7;
    const len = new Date(c.y, c.m, 0).getDate();
    for (let i = 0; i < first; i++) cells.push('<div></div>');
    for (let d = 1; d <= len; d++) {
      cells.push(cell(counts[d], String(d), `data-d="${d}"`, P && P.d === d, fmtDate(`${c.y}-${pad2(c.m)}-${pad2(d)}T00:00`, false)));
    }
  }

  const inP = P ? base.filter((p) => inPeriod(p, P)) : base;
  nav.innerHTML = `
    <div class="calnav">
      <div class="cn-head">
        <button class="cn-arrow" data-step="-1" ${c.level === 'years' ? 'hidden' : ''} title="${et('Poprzedni')}">‹</button>
        <button class="cn-title" title="${esc(t('Poziom wyżej (prawy klik)'))}">${esc(title)}</button>
        <button class="cn-arrow" data-step="1" ${c.level === 'years' ? 'hidden' : ''} title="${et('Następny')}">›</button>
      </div>
      <div class="cn-grid ${cls}">${cells.join('') || `<div class="cn-empty">${esc(t('Brak zdjęć'))}</div>`}</div>
      <div class="cn-sum">${P ? `<b>${esc(periodText(P))}</b><br>` : `<b>${esc(t('Wszystkie zdjęcia'))}</b><br>`}${countText(inP)}</div>
      ${P ? `<button class="cn-all">${esc(t('Pokaż wszystkie'))}</button>` : ''}
      <div class="cn-hint">${esc(t('Lewy klik — wybierz i wejdź głębiej'))}<br>${esc(t('Prawy klik — poziom wyżej'))}</div>
    </div>`;
}

$('#sideNav').addEventListener('click', (e) => {
  const c = S.cal;
  const b = e.target.closest('button');
  if (!b) return;
  if (b.classList.contains('cn-title')) { calUp(); return; }
  if (b.classList.contains('cn-all')) { setPeriod(null, 'years'); return; }
  if (b.dataset.step) { calStep(+b.dataset.step); return; }
  if (b.dataset.y) setPeriod({ y: +b.dataset.y }, 'months');
  else if (b.dataset.m) setPeriod({ y: c.y, m: +b.dataset.m }, 'days');
  else if (b.dataset.d) {
    if (b.classList.contains('zero')) return;
    const d = +b.dataset.d;
    // clicking the selected day again goes back to the whole month
    if (S.period && S.period.d === d && S.period.m === c.m && S.period.y === c.y) setPeriod({ y: c.y, m: c.m }, 'days');
    else setPeriod({ y: c.y, m: c.m, d }, 'days');
  }
});
$('#sideNav').addEventListener('contextmenu', (e) => { e.preventDefault(); calUp(); });
// mouse "back" button over the calendar also goes up
$('#sideNav').addEventListener('mouseup', (e) => { if (e.button === 3) { e.preventDefault(); calUp(); } });
$('#periodClear').addEventListener('click', () => setPeriod(null, 'years'));

