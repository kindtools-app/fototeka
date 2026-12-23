'use strict';
// Zooming out past the smallest tiles (Ctrl + wheel down over the photos): the grid turns into month cards, then into
// year cards; Ctrl + wheel up or a click on a card goes back in, to that month (or year) in the grid. The cards are
// built from the grid's own list (S.list: the same filters, period and order), so nothing new is loaded but the
// cover thumbnails. The photo grid is not cleared meanwhile: its list squeezes to no height (keeps its width, so its
// layout stays valid) and the cards take its place.

const ZO = { level: null, lock: 0, wheel: 0 };
const zoEl = $('#zoGrid');

/** Whether the grid can turn into months now (AI results are ordered by match, not by date). */
function zoCanEnter() { return S.view === 'photos' && S.list.length > 0 && !aiActive(); }

/** Groups of S.list by month ('2026-12') or year ('2026'), in the list's order. */
function zoGroups(level) {
  const out = [];
  S.list.forEach((p, i) => {
    const k = level === 'years' ? String(p.y) : p.t.slice(0, 7);
    const g = out[out.length - 1];
    if (g && g.k === k) g.end = i + 1;
    else out.push({ k, y: p.y, m: level === 'years' ? null : p.m, start: i, end: i + 1 });
  });
  return out;
}

function zoCard(g, big) {
  const items = S.list.slice(g.start, g.end), good = items.filter((p) => !p.np); // files that can't be shown never stand on the cover, and are named there only when there is nothing else
  const cover = good.filter((p) => !p.v).concat(good.filter((p) => p.v)).slice(0, 4), n = items.length;
  const cells = !cover.length ? `<span class="zo-none">${NO_PICTURE}${nf.format(n)} ${esc(plural(n, 'plik bez podglądu', 'pliki bez podglądu', 'plików bez podglądu'))}</span>`
    : [0, 1, 2, 3].map((k) => (cover[k] ? `<img loading="lazy" decoding="async" data-id="${cover[k].id}" src="${thumbUrl(cover[k])}" alt="">` : '<span></span>')).join('');
  const name = g.m == null ? String(g.y) : MONTHS[g.m - 1];
  return `<button type="button" class="zo-card${big ? ' big' : ''}" data-k="${g.k}" data-i="${g.start}">`
    + `<span class="zo-cover">${cells}</span><span class="zo-name"><b>${esc(name)}</b> <small>${esc(countText(items))}</small></span></button>`;
}

function zoRender() {
  const level = ZO.level;
  const hint = level === 'years'
    ? t('Kliknij rok albo przybliż (Ctrl + kółko), żeby zobaczyć jego miesiące. Esc: powrót do zdjęć.')
    : t('Kliknij miesiąc albo przybliż (Ctrl + kółko), żeby zobaczyć jego zdjęcia. Oddalaj dalej, żeby zobaczyć lata. Esc: powrót do zdjęć.');
  let html = `<div class="zo-hint">${esc(hint)}</div>`;
  if (level === 'years') html += `<div class="zo-cards">${zoGroups('years').map((g) => zoCard(g, true)).join('')}</div>`;
  else {
    // months under their year's header, like the grid's groups
    let y = null;
    for (const g of zoGroups('months')) {
      if (g.y !== y) { html += `${y === null ? '' : '</div>'}<h2 class="vh zo-year" data-y="${g.y}">${g.y}</h2><div class="zo-cards">`; y = g.y; }
      html += zoCard(g, false);
    }
    if (y !== null) html += '</div>';
  }
  zoEl.innerHTML = html;
}

/** origin: the point the change zooms around (the cursor), so the picture grows from / shrinks to it */
function zoAnimate(el, cls, origin) {
  if (matchMedia('(prefers-reduced-motion: reduce)').matches) return;
  const r = el.getBoundingClientRect();
  el.style.transformOrigin = origin ? `${origin.x - r.left}px ${origin.y - r.top}px` : '50% 30%';
  el.classList.remove('zo-anim-out', 'zo-anim-in');
  void el.offsetWidth; // start the animation again
  el.classList.add(cls);
}

/** Where an element of the cards is, in the cards' scroll. */
function zoTop(el) { return el.getBoundingClientRect().top - zoEl.getBoundingClientRect().top + zoEl.scrollTop; }

/** Shows months or years. period: the calendar's choice that goes with it (as a click in the calendar on the left
 * would make it: a year = its months, nothing = all years); undefined = the period stays. */
function zoShow(level, origin, period) {
  const was = ZO.level;
  ZO.level = level;
  ZO.lock = performance.now() + 350; // one wheel spin does not run through months and years at once
  $('#photoScroll').classList.add('zo-hide');
  zoEl.hidden = false;
  if (period !== undefined) {
    setPeriod(period, period ? 'months' : 'years'); // draws the grid again, and the cards with it (zoRefresh)
    zoEl.scrollTop = 0;
  } else {
    zoRender();
    // from the grid: the month at the top of the grid stays in view
    const a = !was && vgridAnchor(), p = a && S.list[a.i];
    const el = p && zoEl.querySelector(`.zo-card[data-k="${p.t.slice(0, 7)}"]`);
    zoEl.scrollTop = el ? Math.max(0, zoTop(el) - 60) : 0;
  }
  // zooming out: the new cards come from bigger to their size; zooming in (years → months): from smaller
  zoAnimate(zoEl, was === 'years' && level === 'months' ? 'zo-anim-in' : 'zo-anim-out', origin);
}

/** Hides the cards and shows the photo grid again (nothing drawn yet). */
function zoClose() {
  ZO.level = null;
  ZO.lock = performance.now() + 350;
  zoEl.hidden = true;
  zoEl.innerHTML = '';
  $('#photoScroll').classList.remove('zo-hide');
}

/** Back to the photo grid; period as in zoShow (a month: only its photos, grouped by month). */
function zoExit(origin, period) {
  if (!ZO.level) return;
  zoClose();
  const sc = $('#photoScroll');
  if (period !== undefined) setPeriod(period, period ? (period.m ? 'days' : 'months') : 'years'); // draws the grid afresh, at the top
  else vgridLayout(true);
  zoAnimate(sc, 'zo-anim-in', origin);
}

/** A period chosen while the cards are shown (setPeriod: the calendar on the left, its arrows, "a level up"):
 * a year shows its months as cards, a month, a day or a Ctrl choice shows its photos; all years keep the cards. */
function zoForPeriod(P) {
  if (!ZO.level || !P) return;
  if (!P.list && !P.m) { ZO.level = 'months'; zoEl.scrollTop = 0; return; } // setPeriod draws them (zoRefresh)
  zoClose(); // setPeriod draws the grid of that month / day
  zoAnimate($('#photoScroll'), 'zo-anim-in', null);
}

/** The card a zoom-in goes into: the one under the cursor, else the first one in view. */
function zoTarget(e) {
  const c = e && e.target.closest && e.target.closest('.zo-card');
  if (c) return c;
  const top = zoEl.getBoundingClientRect().top;
  return [...zoEl.querySelectorAll('.zo-card')].find((el) => el.getBoundingClientRect().bottom > top + 20) || null;
}

function zoIn(card, origin) {
  if (!card) { zoExit(origin); return; }
  const [y, m] = card.dataset.k.split('-').map(Number);
  if (ZO.level === 'years') zoShow('months', origin, { y });
  else zoExit(origin, { y, m });
}

/** Nothing left in the chosen period (its last photo was just deleted): out at once, whatever the size of the tiles,
 * to the months of that year, or to all years when the year is empty too. true = handled here. */
function zoFromEmpty(origin) {
  const P = S.period;
  if (S.view !== 'photos' || S.list.length || !P || aiActive()) return false;
  const left = filtered();
  if (!left.length) return false; // the filters leave nothing anywhere: no cards to show
  if (!P.list && P.m && left.some((p) => p.y === P.y)) zoShow('months', origin, { y: P.y });
  else zoShow('years', origin, null);
  return true;
}

/** Ctrl + wheel over the grid when it is already at its smallest; true = handled here. */
function zoFromGrid(steps, e) {
  if (steps > 0 && performance.now() >= ZO.lock && zoFromEmpty({ x: e.clientX, y: e.clientY })) return true;
  if (steps <= 0 || tileNow() > TILE_MIN || performance.now() < ZO.lock || !zoCanEnter()) return false;
  const P = S.period, origin = { x: e.clientX, y: e.clientY };
  // in a month (or a day): out to the months of its year, like "a level up" in the calendar
  if (P && !P.list && P.m) zoShow('months', origin, { y: P.y });
  else zoShow('months', origin);
  return true;
}

zoEl.addEventListener('wheel', (e) => {
  if (!e.ctrlKey) return;
  e.preventDefault();
  ZO.wheel += e.deltaMode ? e.deltaY * 40 : e.deltaY;
  const steps = Math.trunc(ZO.wheel / 50);
  if (!steps) return;
  ZO.wheel -= steps * 50;
  if (performance.now() < ZO.lock) return;
  const origin = { x: e.clientX, y: e.clientY };
  if (steps > 0) { if (ZO.level === 'months') zoShow('years', origin, null); return; }
  zoIn(zoTarget(e), origin);
}, { passive: false });

// a cover picture that can't be shown: the next photo of that month / year takes its place
zoEl.addEventListener('error', (e) => {
  const p = S.byId.get(+e.target.dataset.id);
  if (p && !p.v) markNoPreview([p]);
}, true);

zoEl.addEventListener('click', (e) => {
  const c = e.target.closest('.zo-card');
  if (c) zoIn(c, { x: e.clientX, y: e.clientY });
});

document.addEventListener('keydown', (e) => {
  if (e.key !== 'Escape' || !ZO.level || modalOpen() || (typeof settingsOpen === 'function' && settingsOpen())) return;
  e.stopPropagation();
  zoExit(null, null); // back to all photos
}, true);

/** The grid was drawn again (filters, period, new files): the cards follow it, or go away when nothing fits. */
function zoRefresh() {
  if (!ZO.level) return;
  if (!zoCanEnter()) { zoExit(null); return; }
  const st = zoEl.scrollTop;
  zoRender();
  zoEl.scrollTop = st;
}
