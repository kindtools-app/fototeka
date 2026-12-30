'use strict';
// Zooming out past the smallest tiles (Ctrl + wheel down over the photos): the grid turns into month cards, then into
// year cards; Ctrl + wheel up or a click on a card goes back in, to that year's months, then to that month in the grid.
// Going in is a magnifier: it only scrolls there and never hides photos (the period is chosen in the calendar only). Going
// out leaves a chosen month for its year, and a chosen year for all of them. Esc goes back to where going out began. The cards are
// built from the grid's own list (S.list: the same filters, period and order), so nothing new is loaded but the
// cover thumbnails. The photo grid is not cleared meanwhile: its list squeezes to no height (keeps its width, so its
// layout stays valid) and the cards take its place. Its thumbnails that are not there yet wait until it is back
// (vgridPause): on the first look at a library they are still being made, and the covers would stand in line behind them.

// at: the card gone to (key and scroll place), until the person scrolls; back: where going out began (Esc);
// P / F: the period and folders the cards were opened with. Others chosen meanwhile are not undone by Esc.
const ZO = { level: null, lock: 0, wheel: 0, at: null, back: null, P: null, F: null };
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
    ? t('Kliknij rok albo przybliż (Ctrl + kółko), żeby przejść do jego miesięcy. Esc: powrót do poprzedniego miejsca.')
    : t('Kliknij miesiąc albo przybliż (Ctrl + kółko), żeby przejść do jego zdjęć. Oddalaj dalej, żeby zobaczyć lata. Esc: powrót do poprzedniego miejsca.');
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
  dropPending(zoEl);
  zoEl.innerHTML = html;
  // covers the browser already has show at once, without the fade-in
  for (const img of zoEl.querySelectorAll('img')) if (img.complete && img.naturalWidth) img.classList.add('ok', 'instant');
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

/** The first card in view (or the one gone to). */
function zoTopCard() {
  if (ZO.at) { const c = zoEl.querySelector(`.zo-card[data-k^="${ZO.at.k}"]`); if (c) return c; }
  const top = zoEl.getBoundingClientRect().top;
  return [...zoEl.querySelectorAll('.zo-card')].find((el) => el.getBoundingClientRect().bottom > top + 30) || null;
}

/** Scrolls the cards to a month ('2023-05') or a year ('2023'), also to the year of a month that is not there. */
function zoGoTo(k) {
  const y = k.slice(0, 4), cards = `.zo-card[data-k^="${y}`;
  const el = (k.length > 4 && zoEl.querySelector(`.zo-card[data-k="${k}"]`)) || zoEl.querySelector(`.zo-year[data-y="${y}"]`) || zoEl.querySelector(cards + '"]');
  const first = !el || el === zoEl.querySelector('.zo-card, .zo-year');
  zoEl.scrollTop = first ? 0 : Math.max(0, zoTop(el) - (el.classList.contains('zo-year') ? 0 : 60));
  ZO.at = el ? { k: el.dataset.k || y, top: zoEl.scrollTop } : null;
}

/** What is at the top now ('2023-05', '2023'): the next level opens there. */
function zoPlace() {
  if (ZO.level) return ZO.at?.k || zoTopCard()?.dataset.k || null;
  const p = vgridTopPhoto();
  return p && p.t.slice(0, 7);
}

/** Shows months or years. period: the calendar's choice that goes with it (a year = its months, nothing = all years);
 * undefined = the period stays. k: the year or month to scroll to (else the place the photos or cards were at). */
function zoShow(level, origin, period, k = zoPlace()) {
  const was = ZO.level;
  if (!was) {
    const p = vgridTopPhoto(), sc = $('#photoScroll');
    ZO.back = S.list.length && { P: S.period, F: S.fold, cal: { ...S.cal }, id: p && p.id, top: sc.scrollTop, height: VG.height }; // an empty month: nowhere to go back to
    vgridUnpin();
  }
  ZO.level = level;
  ZO.at = null;
  ZO.lock = performance.now() + 350; // one wheel spin does not run through months and years at once
  $('#photoScroll').classList.add('zo-hide');
  vgridPause();
  zoEl.hidden = false;
  ZO.P = period === undefined ? S.period : period;
  ZO.F = S.fold;
  if (period !== undefined) setPeriod(period, period ? 'months' : 'years'); // draws the grid again, and the cards with it (zoRefresh)
  else zoRender();
  if (!ZO.level) return; // nothing to show: zoRefresh closed the cards
  if (k) zoGoTo(k); else zoEl.scrollTop = 0;
  whereSync();
  // zooming out: the new cards come from bigger to their size; zooming in (years → months): from smaller
  zoAnimate(zoEl, was === 'years' && level === 'months' ? 'zo-anim-in' : 'zo-anim-out', origin);
}

/** Hides the cards and shows the photo grid again (nothing drawn yet). */
function zoClose() {
  ZO.level = ZO.at = ZO.back = null;
  ZO.lock = performance.now() + 350;
  zoEl.hidden = true;
  dropPending(zoEl);
  zoEl.innerHTML = '';
  $('#photoScroll').classList.remove('zo-hide');
  vgridResume();
}

/** Back to the photo grid, with the same photos as in the cards. i: the photo to go to. */
function zoExit(origin, i) {
  if (!ZO.level) return;
  zoClose();
  if (i != null) vgridGoTo(i); else vgridLayout(true);
  whereSync();
  zoAnimate($('#photoScroll'), 'zo-anim-in', origin);
}

/** Esc: back to where going out began, the same period and the same place. When a period or folders were chosen since,
 * they stay, and the grid opens where the cards were. */
function zoBack() {
  const b = ZO.back;
  if (!b) { const c = zoTopCard(); zoExit(null, c && zoEl.scrollTop > 0 ? +c.dataset.i : null); return; }
  zoClose();
  S.period = b.P;
  Object.assign(S.cal, b.cal);
  renderPhotos();
  gridScroll(b);
  whereSync();
  zoAnimate($('#photoScroll'), 'zo-anim-in', null);
}
function gridScroll(b) {
  const i = b.id == null ? -1 : S.list.findIndex((p) => p.id === b.id);
  if (VG.height === b.height) { $('#photoScroll').scrollTop = b.top; vgridDraw(); } // nothing changed meanwhile: to the pixel
  else if (b.top > 0 && i >= 0) vgridJump(i);
}

/** Where the grid (or the cards in its place) is now, to come back to after an album was shown in it. */
function gridPlace() {
  const p = S.list.length ? vgridTopPhoto() : null;
  return { P: S.period, F: S.fold, id: p && p.id, top: $('#photoScroll').scrollTop, height: VG.height, level: ZO.level, zoTop: zoEl.scrollTop, back: ZO.back };
}
function gridReturn(at) {
  if (at.P !== S.period || at.F !== S.fold) return; // something else is shown by now
  if (ZO.level) return; // the cards were not touched
  if (!at.level) { vgridLayout(false); gridScroll(at); } else if (zoCanEnter()) {
    zoShow(at.level, null, undefined, null);
    ZO.back = at.back;
    zoEl.scrollTop = at.zoTop;
  }
  whereSync();
}

/** A period chosen while the cards are shown (setPeriod: the calendar on the left, its arrows, "a level up"):
 * a year shows its months as cards, a month, a day or a Ctrl choice shows its photos; all years keep the cards. */
function zoForPeriod(P) {
  if (!ZO.level || !P) return;
  if (!P.list && !P.m) { ZO.level = 'months'; ZO.at = null; zoEl.scrollTop = 0; return; } // setPeriod draws them (zoRefresh)
  zoClose(); // setPeriod draws the grid of that month / day
  zoAnimate($('#photoScroll'), 'zo-anim-in', null);
}

/** The card a zoom-in goes into: the one under the cursor, else the first one in view. */
function zoTarget(e) {
  const c = e && e.target.closest && e.target.closest('.zo-card');
  if (c) return c;
  return zoTopCard();
}

/** Into a card, by the wheel or a click: a year → the months, at that year; a month → the photos, at that month. The
 * chosen period and folders stay as they are. */
function zoIn(card, origin) {
  if (!card) zoExit(origin);
  else if (ZO.level === 'years') zoShow('months', origin, undefined, card.dataset.k);
  else zoExit(origin, +card.dataset.i);
}

/** Nothing left in the chosen period (its last photo was just deleted): out at once, whatever the size of the tiles,
 * to the months of that year, or to all years when the year is empty too. true = handled here. */
function zoFromEmpty(origin) {
  const P = S.period;
  if (S.view !== 'photos' || S.list.length || !P || aiActive()) return false;
  const left = gridItems().filter(inFold);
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
  if (steps > 0) { if (ZO.level === 'months') zoShow('years', origin, null); return; } // all years: no period any more
  zoIn(zoTarget(e), origin);
}, { passive: false });

zoEl.addEventListener('scroll', () => {
  if (ZO.at && Math.abs(zoEl.scrollTop - ZO.at.top) > 2) ZO.at = null;
  whereSoon();
}, { passive: true });

zoEl.addEventListener('load', (e) => { if (e.target.tagName === 'IMG') e.target.classList.add('ok'); }, true);
// a cover picture that can't be shown: the next photo of that month / year takes its place
zoEl.addEventListener('error', (e) => {
  e.target.classList.add('none'); // a video without a picture: its quarter is empty, not still loading
  const p = S.byId.get(+e.target.dataset.id);
  if (p && !p.v) markNoPreview([p]);
}, true);

zoEl.addEventListener('click', (e) => {
  const c = e.target.closest('.zo-card');
  if (c) zoIn(c, { x: e.clientX, y: e.clientY });
});

document.addEventListener('keydown', (e) => {
  if (e.key !== 'Escape' || !ZO.level || modalOpen() || !$('#addPop').hidden || !$('#ctx').hidden || // they close first
     (typeof settingsOpen === 'function' && settingsOpen())) return;
  e.stopPropagation();
  zoBack();
}, true);

/** The grid was drawn again (filters, period, new files): the cards follow it, or go away when nothing fits. */
function zoRefresh() {
  if (!ZO.level) return;
  if (!zoCanEnter()) { zoExit(null); return; }
  const st = zoEl.scrollTop, other = S.period !== ZO.P || S.fold !== ZO.F, k = other && !S.period && zoPlace();
  if (other) { ZO.P = S.period; ZO.F = S.fold; ZO.back = null; } // chosen by the person: Esc does not take it back
  zoRender();
  if (k) zoGoTo(k); else zoEl.scrollTop = st;
}
