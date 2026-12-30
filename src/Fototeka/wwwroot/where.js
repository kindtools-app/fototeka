'use strict';
// The bar above the photos: where you are ("Jesteś tu: maj 2023"), what narrows the view (period, folders and every
// filter, each with ✕), how many photos are shown out of all, and "Pokaż wszystko". The same place is marked in the calendar on
// the left (a line under the year or month), and "Kalendarz" / "Foldery" have a dot while something is chosen there.

let hereCell = null; // the marked cell of the calendar
let whereFrame = 0;
let whereFilters = []; // the filters behind the ✕ buttons drawn now

/** The month in view as { y, m }; m = null when years are shown. null = no such place (no photos, AI results by match). */
function hereNow() {
  if (S.view !== 'photos' || !S.list.length || aiActive()) return null;
  const k = zoPlace();
  if (!k) return null;
  const [y, m] = k.split('-').map(Number);
  return { y, m: m || null };
}

// room for every month (app.css .keepw): the filters after it must not move with each month scrolled by
const WHERE_W = esc(MONTHS.map((m) => `${m} 2888`).join('\n'));
/** Only the place: while scrolling. */
function whereHere() {
  const h = S.album ? null : hereNow(), el = $('#whereHere');
  el.hidden = !h;
  if (h) {
    const html = esc(t('Jesteś tu: {0}', '\u0001')).replace('\u0001', `<b class="keepw" data-w="${WHERE_W}">${esc(h.m ? `${MONTHS[h.m - 1]} ${h.y}` : String(h.y))}</b>`);
    if (el.dataset.k !== `${h.y}-${h.m}`) { el.innerHTML = html; el.dataset.k = `${h.y}-${h.m}`; }
  }
  const c = S.cal, sel = !h || c.level === 'days' ? '' : c.level === 'years' ? `[data-y="${h.y}"]` : h.m && c.y === h.y ? `[data-m="${h.m}"]` : '';
  const cell = sel && $('#calBody .cn-cell' + sel);
  if (cell === hereCell) return;
  hereCell?.classList.remove('here');
  hereCell = cell || null;
  hereCell?.classList.add('here');
}

function whereSoon() {
  if (!whereFrame) whereFrame = requestAnimationFrame(() => { whereFrame = 0; whereHere(); });
}

const chipsHtml = new Map(); // box → what is drawn in it: a chip that stays keeps the keyboard
function chipsDraw(box, filters) {
  const html = filters.map((f, i) => `<div class="chip"><span title="${esc(f.label)}">${esc(f.chip)}</span><button data-foff="${i}" title="${et('Usuń filtr')}">✕</button></div>`).join('');
  if (chipsHtml.get(box) !== html) { box.innerHTML = html; chipsHtml.set(box, html); }
}

/** The bar of the Aktywność tab: the filters its numbers follow (not the period, which it does not count by). noFold: the
 * chosen folders show nothing and are left out (calItems, photos.js). */
let calFilters = [];
function calBarSync(noFold) {
  calFilters = activeFilters().filter((f) => !(noFold && f.fold));
  $('#calBar').hidden = !calFilters.length || !S.photos.length;
  chipsDraw($('#calFilters'), calFilters);
}
$('#calFilters').addEventListener('click', (e) => {
  const b = e.target.closest('button');
  if (b) filtersOff([calFilters[+b.dataset.foff]]);
});
$('#calAll').addEventListener('click', () => filtersOff(calFilters));

function whereSync() {
  const P = S.period, F = S.fold, n = S.list.length, all = S.photos.length;
  $('#whereBar').hidden = !all;
  albumBar(); // an open album or an area of the map: its name and dates (picked.js)
  $('#periodChip').hidden = !P;
  if (P) $('#periodText').textContent = $('#periodText').title = periodText(P);
  $('#foldChip').hidden = !F;
  if (F) $('#foldText').textContent = $('#foldText').title = foldText(F);
  whereFilters = S.album ? [] : activeFilters().filter((f) => !f.fold);
  chipsDraw($('#whereFilters'), whereFilters);
  $('#whereCount').textContent = S.album ? (P ? (S.album.area ? t('Widać {0} z {1}', nf.format(n), nf.format(gridItems().length)) : t('Widać {0} z {1} w albumie', nf.format(n), nf.format(gridItems().length))) : n ? countText(S.list) : '') : n === all ? t('Widać wszystkie: {0}', nf.format(all)) : t('Widać {0} z {1}', nf.format(n), nf.format(all));
  $('#whereAll').hidden = (!P && !F && !whereFilters.length) || !!S.album;
  for (const [side, text] of [['cal', P && periodText(P)], ['tree', F && foldText(F)]]) {
    const b = $(`#sideSeg [data-side="${side}"]`);
    b.classList.toggle('dot', !!text);
    b.title = text || '';
  }
  whereHere();
}

/** "Pokaż wszystko": everything on the bar at once; the photos you were looking at stay in view. */
function whereAll() {
  calAnchor = null;
  S.period = null;
  S.cal.level = 'years';
  filtersOff(activeFilters());
}
$('#whereFilters').addEventListener('click', (e) => {
  const b = e.target.closest('button');
  if (b) filtersOff([whereFilters[+b.dataset.foff]]);
});
$('#whereAll').addEventListener('click', whereAll);
$('#photoScroll').addEventListener('scroll', whereSoon, { passive: true });
