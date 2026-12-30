'use strict';

// ---------------------------------------------------------------- start (after every other script is loaded)
// version next to the name in the header ("1.0.1")
api('/api/version').then((v) => { $('#brandVer').textContent = v.version; }).catch(() => {});
poll();
// A narrow window, header: when it does not fit in one row, first Odśwież and then also Urządzenia show only their
// icons, then the version goes too (body.tight1 / tight2 / tight3, app.css), last the name "Fototeka" and some room in the tabs (tight4). Every change of size picks the fewest steps that make it fit.
(() => {
  const top = $('header.top'), steps = ['tight1', 'tight2', 'tight3', 'tight4'];
  const level = () => steps.filter((c) => document.body.classList.contains(c)).length;
  const set = (n) => { if (n !== level()) { steps.forEach((c, i) => document.body.classList.toggle(c, i < n)); scanMinWidth(); devMinWidth(); } };
  const over = () => top.scrollWidth > top.clientWidth + 1;
  const fit = () => { let n = 0; for (set(0); n < steps.length && over(); ) set(++n); };
  const ro = new ResizeObserver(fit);
  for (const el of [top, $('#tabs'), $('.folder')]) ro.observe(el); // badges and the scan text change widths too
  headerFit = fit; // the backup's badge (devices.js)
  fit();
})();
// A narrow window, the two photo toolbars: one stage for both (body.st1 / st2 / st3, app.css), chosen only from the
// width: the first stage at which both rows fit in one line each, else st3 (row 1 wraps, the icons stay). At stages
// 0–2 the rows cannot wrap, so "fits" is measured on the real layout: nothing sticks out past the row's edge.
(() => {
  const bars = [$('#photoBar'), $('#photoBar2')], stages = ['st1', 'st2', 'st3'];
  const set = (n) => stages.forEach((c, i) => document.body.classList.toggle(c, i < n));
  // the right edge of the last item stays inside the row's padding
  const fits = (bar) => {
    const edge = bar.getBoundingClientRect().right - parseFloat(getComputedStyle(bar).paddingRight);
    return [...bar.children].every((e) => !e.offsetParent || e.classList.contains('spacer') || e.getBoundingClientRect().right <= edge + 0.5);
  };
  const fit = () => {
    if (!bars[0].offsetParent) return; // the Zdjęcia tab is hidden: nothing to measure
    // measured both with nothing selected and with "Dodaj do albumu (8)…" (app.css): selecting a photo must not change the stage
    const sel = document.body.classList.contains('selecting');
    const fitsAs = (on) => { document.body.classList.toggle('selecting', on); return bars.every(fits); };
    let n = 0;
    for (; n < stages.length; n++) { set(n); if (fitsAs(false) && fitsAs(true)) break; }
    set(n);
    document.body.classList.toggle('selecting', sel);
  };
  const ro = new ResizeObserver(fit);
  for (const bar of bars) { ro.observe(bar); for (const el of bar.children) ro.observe(el); } // chips, badges, AI text
  photoBarsFit = fit; // the longest number on the album button (picked.js)
  fit();
})();
devFetch(false).then(devStartPolling);
