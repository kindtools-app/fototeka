'use strict';
// Calendar navigator in the sidebar of the Zdjęcia tab (years → months → days); the grid shows the chosen period.

// ---------------------------------------------------------------- calendar navigator (sidebar)
// Levels: years → months of a year → days of a month.
// Left click: choose that period and go one level down. Right click (or the title): one level up.
// Ctrl+click: add / remove a year, month or day and stay on the level; Shift+click: everything from the last
// Ctrl / Shift-clicked cell of that level to this one. Such a choice can mix years ("styczeń 2014 + marzec 2020") and is
// listed under the calendar ("Wybrane"), each with ✕; "Wyczyść", Esc or ✕ of the last one ends it. While it exists,
// a plain click on a year or month only goes down (the choice stays); a plain click on a day adds / removes it.
//
// S.period: null | one period {y} | {y,m} | {y,m,d} | {list: [period…]} (the Ctrl / Shift choice, 1 or more)
const inOne = (p, P) => p.y === P.y && (P.m == null || (p.m === P.m && (P.d == null || +p.t.slice(8, 10) === P.d)));
const inPeriod = (p, P) => (P.list ? P.list.some((Q) => inOne(p, Q)) : inOne(p, P));
const periodsOf = (P) => (!P ? [] : P.list || [P]);
function periodText1(P) {
  if (P.d) return fmtDate(`${P.y}-${pad2(P.m)}-${pad2(P.d)}T00:00`, false);
  if (P.m) return `${MONTHS[P.m - 1]} ${P.y}`;
  return t('rok {0}', P.y);
}
// the chip above the grid and saved albums: "styczeń 2014, marzec 2020 +2"
function periodText(P) {
  if (!P.list) return periodText1(P);
  const a = P.list.map(periodText1);
  return a.length <= 2 ? a.join(', ') : `${a.slice(0, 2).join(', ')} +${a.length - 2}`;
}

const samePeriod = (a, b) => a.y === b.y && (a.m ?? null) === (b.m ?? null) && (a.d ?? null) === (b.d ?? null);
// a is a bigger period holding b (the year 2020 holds marzec 2020)
const holds = (a, b) => !samePeriod(a, b) && a.y === b.y && (a.m == null || (a.m === b.m && a.d == null && b.d != null));
// order of the "Wybrane" list: by date, the newest first like the grid's default
const periodKey = (P) => P.y * 10000 + (P.m || 0) * 100 + (P.d || 0);

function setPeriod(P, level) {
  if (P) foldForPeriod();
  if (typeof zoForPeriod === 'function') zoForPeriod(P); // month / year cards shown: follow the calendar (zoomout.js)
  const at = !P && S.period && S.view === 'photos' && !ZO.level ? vgridTopPhoto() : null;
  vgridUnpin();
  S.period = P;
  if (P && !P.list) { S.cal.y = P.y; if (P.m) S.cal.m = P.m; }
  S.cal.level = level;
  S.dirty.photos = true;
  if (S.view !== 'photos') setView('photos'); else renderPhotos();
  $('#photoScroll').scrollTop = 0;
  if (at) vgridJump(S.list.indexOf(at)); // all years again: more photos around the ones you were looking at
  whereSync();
}

// moving around the calendar (title, right click, arrows) while a Ctrl choice exists keeps the choice
function calGo(level, y = S.cal.y, m = S.cal.m) {
  Object.assign(S.cal, { level, y, m });
  renderPhotos(); // Auto grouping follows the level
}

function calUp() {
  const c = S.cal;
  if (S.period && S.period.list) { if (c.level !== 'years') calGo(c.level === 'days' ? 'months' : 'years'); return; }
  if (c.level === 'days') setPeriod({ y: c.y }, 'months');
  else setPeriod(null, 'years');
}

function calStep(d) {
  const c = S.cal;
  let y = c.y, m = c.m;
  if (c.level === 'months') y += d;
  else if (c.level === 'days') { m += d; if (m < 1) { m = 12; y--; } else if (m > 12) { m = 1; y++; } }
  else return;
  if (S.period && S.period.list) { calGo(c.level, y, m); return; }
  setPeriod(c.level === 'months' ? { y } : { y, m }, c.level);
}

/** Ctrl / Shift choice: add or remove cells; the list never holds a period and a part of it at the same time. */
let calAnchor = null; // last Ctrl / Shift-clicked cell {level, y, m, v}
function calPick(cellP, range) {
  const c = S.cal;
  let list;
  if (S.period && S.period.list) list = S.period.list.slice();
  // the period chosen by a plain click becomes the first entry, unless it is only the year / month being looked into
  else list = S.period && !holds(S.period, cellP) && !samePeriod(S.period, cellP) ? [S.period] : [];
  const add = (P) => {
    list = list.filter((Q) => !holds(Q, P) && !holds(P, Q) && !samePeriod(P, Q));
    list.push(P);
  };
  const v = cellP.d ?? cellP.m ?? cellP.y;
  const a = calAnchor;
  if (range && a && a.level === c.level && a.y === (c.level === 'years' ? a.y : c.y) && (c.level !== 'days' || a.m === c.m)) {
    const [lo, hi] = a.v < v ? [a.v, v] : [v, a.v];
    const filled = calCounts();
    for (let x = lo; x <= hi; x++) {
      if (!filled.get(x)) continue; // empty years / months / days are not listed
      add(c.level === 'years' ? { y: x } : c.level === 'months' ? { y: c.y, m: x } : { y: c.y, m: c.m, d: x });
    }
  } else if (list.some((Q) => samePeriod(Q, cellP))) {
    list = list.filter((Q) => !samePeriod(Q, cellP));
  } else add(cellP);
  calAnchor = { level: c.level, y: c.y, m: c.m, v };
  list.sort((p, q) => periodKey(q) - periodKey(p));
  if (list.length) foldForPeriod();
  S.period = list.length ? { list } : null;
  if (!list.length) calAnchor = null;
  S.dirty.photos = true;
  renderPhotos();
}

function calClear() { calAnchor = null; setPeriod(null, 'years'); }

// counts per cell of the level shown (the same items the navigator counted on its last draw)
let calBase = [];
function calCounts() {
  const c = S.cal, m = new Map();
  for (const p of calBase) {
    if (c.level === 'years') m.set(p.y, (m.get(p.y) || 0) + 1);
    else if (c.level === 'months') { if (p.y === c.y) m.set(p.m, (m.get(p.m) || 0) + 1); }
    else if (p.y === c.y && p.m === c.m) { const d = +p.t.slice(8, 10); m.set(d, (m.get(d) || 0) + 1); }
  }
  return m;
}

/** noFold: the chosen folders show nothing, so base holds the photos of all folders (photos.js: calItems) */
function renderCalNav(base, noFold) {
  const nav = $('#calBody');
  const c = S.cal, P = S.period;
  calBase = base;
  hereCell = null; // drawn anew: where.js puts the line back
  $('#sideNav').classList.toggle('nophotos', !S.photos.length);
  if (!S.photos.length) { nav.innerHTML = ''; return; }
  const multi = P && P.list ? P.list : null;
  // a cell is chosen (frame) when it is in the Ctrl choice, or has a dot when a part of it is
  const mark = (cellP) => (!multi ? '' : multi.some((Q) => samePeriod(Q, cellP)) ? ' sel' : multi.some((Q) => holds(cellP, Q)) ? ' has' : '');

  let title, cells = [], cls;
  const cell = (n, label, data, selected, extra = '') =>
    `<button class="cn-cell${n ? ' h' + level(n, cell.max) : ' zero'}${selected}" ${data} title="${esc(extra || label)}: ${n ? plikow(n) : esc(t('brak zdjęć'))}">`
    + `<span>${label}</span>${n ? `<small>${nf.format(n)}</small>` : ''}</button>`;
  const counts = calCounts();

  if (c.level === 'years') {
    title = t('Wszystkie lata');
    cls = 'years';
    const ys = [...counts.keys()];
    if (ys.length) {
      cell.max = Math.max(...counts.values());
      const lo = Math.min(...ys), hi = Math.max(...ys);
      const sorted = ys.sort((a, b) => a - b);
      for (let y = hi; y >= lo; y--) {
        // a few empty years stay (the shape of the calendar), a long empty stretch goes: one scan from 1955 made 50 empty fields
        if (!counts.get(y)) {
          const i = sorted.findIndex((x) => x > y);
          if (sorted[i] - sorted[i - 1] > 10) { y = sorted[i - 1] + 1; continue; }
        }
        const sel = multi ? mark({ y }) : P && P.y === y ? ' sel' : '';
        cells.push(cell(counts.get(y) || 0, String(y), `data-y="${y}"`, sel, t('Rok {0}', y)));
      }
    }
  } else if (c.level === 'months') {
    title = String(c.y);
    cls = 'months';
    cell.max = Math.max(1, ...counts.values());
    for (let m = 1; m <= 12; m++) cells.push(cell(counts.get(m) || 0, MONTHS_SHORT[m - 1], `data-m="${m}"`, mark({ y: c.y, m }), `${MONTHS[m - 1]} ${c.y}`));
  } else {
    title = `${MONTHS[c.m - 1]} ${c.y}`;
    cls = 'days';
    cell.max = Math.max(1, ...counts.values());
    for (const d of DAYS) cells.push(`<div class="cn-dow">${d}</div>`);
    const first = (new Date(c.y, c.m - 1, 1).getDay() + 6) % 7;
    const len = new Date(c.y, c.m, 0).getDate();
    for (let i = 0; i < first; i++) cells.push('<div></div>');
    for (let d = 1; d <= len; d++) {
      const sel = multi ? mark({ y: c.y, m: c.m, d }) : P && P.d === d ? ' sel' : '';
      cells.push(cell(counts.get(d) || 0, String(d), `data-d="${d}"`, sel, fmtDate(`${c.y}-${pad2(c.m)}-${pad2(d)}T00:00`, false)));
    }
  }

  const inP = P ? base.filter((p) => inPeriod(p, P)) : base;
  // what limits the view ("Filtr: zdjęcia, filmy, ulubione") and how many there are in the period without it
  const lim = limitParts(noFold);
  const filterLine = lim.length ? `<span class="cn-filter">${esc(t('Filtr: {0}', lim.join(', ')))}</span><br>` : '';
  const all = P ? S.photos.reduce((a, p) => a + (inPeriod(p, P) ? 1 : 0), 0) : S.photos.length;
  // "(ukrytych przez filtr: 10)": what the filter hides in the period (or the picked days)
  const hidden = lim.length ? all - inP.length : 0;
  const hiddenLine = hidden > 0 ? `<br><span class="cn-filter">${esc(t('(ukrytych przez filtr: {0})', nf.format(hidden)))}</span>` : '';
  let sum;
  if (multi) {
    const rows = multi.map((Q, i) => {
      const n = base.reduce((a, p) => a + (inOne(p, Q) ? 1 : 0), 0);
      return `<div class="cn-item"><span>${esc(periodText1(Q))}</span><small>${nf.format(n)}</small>`
        + `<button class="cn-rm" data-rm="${i}" title="${et('Usuń z wybranych')}">✕</button></div>`;
    });
    sum = `<div class="cn-picked"><div class="cn-pt"><b>${esc(t('Wybrane: {0}', multi.length))}</b>`
      + `<button class="cn-clear" title="${et('Wyczyść wybór (Esc)')}">${et('Wyczyść')}</button></div>${rows.join('')}`
      + `<div class="cn-sum">${filterLine}${esc(t('Razem {0}', countText(inP)))}${hiddenLine}</div></div>`;
  } else {
    sum = `<div class="cn-sum"><b>${esc(P ? periodText(P) : t('Wszystkie lata'))}</b><br>${filterLine}${countText(inP)}${hiddenLine}</div>`
      + (P ? `<button class="cn-all">${esc(t('Pokaż wszystkie lata'))}</button>` : '');
  }
  nav.innerHTML = `
    <div class="calnav">
      <div class="cn-head">
        <button class="cn-arrow" data-step="-1" ${c.level === 'years' ? 'hidden' : ''} title="${et('Poprzedni')}">‹</button>
        <button class="cn-title" title="${esc(t('Poziom wyżej (prawy klik)'))}">${esc(title)}</button>
        <button class="cn-arrow" data-step="1" ${c.level === 'years' ? 'hidden' : ''} title="${et('Następny')}">›</button>
      </div>
      <div class="cn-grid ${cls}">${cells.join('') || `<div class="cn-empty">${esc(t('Brak zdjęć'))}</div>`}</div>
      ${sum}
      <div class="cn-hint">${esc(t('Lewy klik — wybierz i wejdź głębiej'))}<br>${esc(t('Prawy klik — poziom wyżej'))}<br>${esc(t('Ctrl+klik — kilka naraz, Shift+klik — zakres'))}</div>
    </div>`;
}

// the calendar can be folded into a narrow strip (📅 «) and opened again (📅 »); remembered between runs
function setCalHidden(hidden) {
  $('#sideNav').classList.toggle('folded', hidden);
  const b = $('#calToggle');
  b.querySelector('.st-arr').textContent = hidden ? '»' : '«';
  b.title = hidden ? t('Pokaż panel') : t('Ukryj panel');
  b.setAttribute('aria-expanded', String(!hidden));
  setPref('calHidden', hidden);
}
setCalHidden(pref('calHidden', false));

$('#sideNav').addEventListener('click', (e) => {
  const c = S.cal;
  const folded = $('#sideNav').classList.contains('folded');
  if (folded) { setCalHidden(false); return; } // the whole narrow strip opens it
  const b = e.target.closest('button');
  if (!b) return;
  if (b.id === 'calToggle') { setCalHidden(true); return; }
  if (!b.closest('#calBody')) return; // the switch and the folder tree: tree.js
  if (b.classList.contains('cn-title')) { calUp(); return; }
  if (b.classList.contains('cn-all') || b.classList.contains('cn-clear')) { calClear(); return; }
  if (b.dataset.rm) {
    const list = S.period.list.filter((_, i) => i !== +b.dataset.rm);
    if (!list.length) { calClear(); return; }
    S.period = { list };
    S.dirty.photos = true;
    renderPhotos();
    return;
  }
  if (b.dataset.step) { calStep(+b.dataset.step); return; }
  if (!b.classList.contains('cn-cell')) return;
  const cellP = b.dataset.y ? { y: +b.dataset.y } : b.dataset.m ? { y: c.y, m: +b.dataset.m } : { y: c.y, m: c.m, d: +b.dataset.d };
  const zero = b.classList.contains('zero');
  const multi = S.period && S.period.list;
  if (e.ctrlKey || e.metaKey || e.shiftKey || (multi && b.dataset.d)) {
    if (!zero || e.shiftKey) calPick(cellP, e.shiftKey);
    return;
  }
  if (multi) { // plain click with a Ctrl choice: only go down
    if (b.dataset.y) calGo('months', +b.dataset.y);
    else if (b.dataset.m) calGo('days', c.y, +b.dataset.m);
    return;
  }
  calAnchor = null;
  if (b.dataset.y) setPeriod({ y: +b.dataset.y }, 'months');
  else if (b.dataset.m) setPeriod({ y: c.y, m: +b.dataset.m }, 'days');
  else if (b.dataset.d) {
    if (zero) return;
    const d = +b.dataset.d;
    // clicking the selected day again goes back to the whole month
    if (S.period && S.period.d === d && S.period.m === c.m && S.period.y === c.y) setPeriod({ y: c.y, m: c.m }, 'days');
    else setPeriod({ y: c.y, m: c.m, d }, 'days');
  }
});
// Shift+click must not select the page's text
$('#sideNav').addEventListener('mousedown', (e) => { if (e.shiftKey) e.preventDefault(); });
// folded, or the folder tree in its place: right click / mouse back must not change the period of a calendar you can't see
const calOpen = () => !$('#sideNav').classList.contains('folded') && S.side !== 'tree';
$('#sideNav').addEventListener('contextmenu', (e) => { e.preventDefault(); if (calOpen()) calUp(); });
// mouse "back" button over the calendar also goes up
$('#sideNav').addEventListener('mouseup', (e) => { if (e.button === 3) { e.preventDefault(); if (calOpen()) calUp(); } });
$('#periodClear').addEventListener('click', calClear);
