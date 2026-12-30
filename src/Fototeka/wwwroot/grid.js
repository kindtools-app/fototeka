'use strict';

// ---------------------------------------------------------------- virtual photo grid
// Only the rows near the visible area exist in the page; the rest is empty space of the right height. With 10k
// photos the old grid built every tile on each filter / mark change (seconds); now a change draws a few dozen rows.
// Layout: group header rows (year / month) and tile rows, each absolutely positioned at a computed height.
// Tiles keep their data-i / data-id, so clicks, the context menu, selection and eachTile() work as before.

const VG = { list: [], groups: [], rows: [], flat: false, cols: 1, size: 0, w: 0, tile: 0, height: 0, from: -1, to: -1, layer: null, stick: null, nodes: new Map(), pin: null };
const VG_GAP = 4;      // same as the .vrow gap
const VG_HEAD = 46;    // group header height
const VG_BUF = 900;    // px drawn above / below the visible area
// The browser can't place or scroll to anything below ~33.5 million px (2^25). Big tiles over a big library get there
// (100 000 photos one or two per screen ≈ 39 million px): the tiles are then made just small enough to fit.
const VG_MAX_HEIGHT = 30e6;

// Tile size (the slider, Ctrl + wheel): from TILE_MIN up to about the height of the photo area, so a row (or a square)
// can fill the window with one or two photos. Above TILE_THUMB the 320 px thumbnails get blurry: such tiles load
// a 1080 px version once they stay on screen for a moment (vgridSharpen).
const TILE_MIN = 90, TILE_THUMB = 320;
/** The biggest size for the window as it is now. The selection bar at the bottom does not count: selecting a photo
 * must not change the size of the tiles. */
function tileMax() {
  const area = $('#photoScroll').clientHeight, h = area && area + $('#selBar').offsetHeight;
  return h > 0 ? Math.max(TILE_THUMB, Math.floor(h - VG_HEAD - 2 * VG_GAP)) : Math.max(TILE_THUMB, S.tile);
}
/** The size the grid uses: the chosen one, but no bigger than fits the window now (it may have been made smaller). */
const tileNow = () => Math.min(S.tile, tileMax());

// flat: one list without group headers (no grouping, or AI results ordered by match)
function vgridSet(list, keyOf, titleOf, flat) {
  const grid = $('#photoGrid');
  if (!VG.layer || !grid.contains(VG.layer)) {
    grid.innerHTML = '<div id="vgStick"><h2 class="vh"></h2></div><div class="vlayer"></div>';
    VG.layer = grid.querySelector('.vlayer');
    VG.nodes.clear();
    VG.stick = grid.querySelector('#vgStick');
  }
  VG.list = list;
  VG.flat = !!flat;
  if (VG.pin) { // the same grid drawn again (a new mark, new files)
    const i = list.findIndex((p) => p.id === VG.pin.id);
    if (i < 0) VG.pin = null; else VG.pin.i = i;
  }
  delete VG.stick.dataset.g;
  VG.groups = [];
  let cur = null;
  list.forEach((p, i) => {
    const k = keyOf(p);
    if (k !== cur || !VG.groups.length) { cur = k; VG.groups.push({ title: titleOf(k, p), start: i, end: i + 1, idx: VG.groups.length }); }
    else VG.groups[VG.groups.length - 1].end = i + 1;
  });
  for (const g of VG.groups) g.count = countText(list.slice(g.start, g.end));
  vgridLayout(true, false);
}

/** Pictures still on their way in what is about to leave the page: given up. The browser goes on fetching an image
 * taken off the page, so the ones in view would wait in line behind them (a thumbnail given up is not made at all). */
function dropPending(root) {
  for (const img of root.querySelectorAll('img[src]')) if (!img.complete) img.removeAttribute('src');
}

function vgridClear() {
  if (VG.layer) dropPending(VG.layer);
  VG.list = []; VG.groups = []; VG.rows = []; VG.nodes.clear(); VG.pin = null;
  $('#photoGrid').innerHTML = '';
  $('#photoGrid').style.height = '0';
  VG.layer = VG.stick = null;
}

// Tile shape: 'ratio' = justified rows (every photo in its own proportions, rows filled edge to edge, same height
// within a row), 'square' = the classic grid of squares. The slider sets the square size; in 'ratio' it sets the
// row height that square size gives, so both shapes show about as many photos.
const VG_MIN_RATIO = 0.5, VG_MAX_RATIO = 2.5; // 1:2 (tall) … 2.5:1 (wide): beyond, the tile crops like a square does

function tileRatio(p) {
  return p.w > 0 && p.h > 0 ? Math.min(VG_MAX_RATIO, Math.max(VG_MIN_RATIO, p.w / p.h)) : 1;
}

/** Justified rows for items [start, end): each row as {start, end, ht}. A row takes photos while they fit at the
 *  target height, then the one that overflows too when that leaves the row closer to the target height (shrunk)
 *  than stretching the shorter row would. The last row of a group keeps the target height and stays left-aligned. */
function justify(ratios, start, end, width, target, gap) {
  const rows = [];
  let i = start;
  while (i < end) {
    let j = i, sum = 0;
    while (j < end && (sum + ratios[j]) * target + gap * (j - i) <= width) sum += ratios[j++];
    if (j === end) { rows.push({ start: i, end, ht: target, last: true }); break; }
    const htWith = (width - gap * (j - i)) / (sum + ratios[j]);          // the overflowing photo joins, row shrinks
    const htWithout = j > i ? (width - gap * (j - i - 1)) / sum : 0;     // row ends before it, row grows
    if (j === i || Math.abs(htWith - target) <= Math.abs(htWithout - target)) rows.push({ start: i, end: j + 1, ht: htWith });
    else rows.push({ start: i, end: j, ht: htWithout });
    i = rows[rows.length - 1].end;
  }
  return rows;
}

/** Where the grid starts in its scroll. From the layout, not from what is drawn: the zoom animation (zoomout.js) scales
 * the picture, and far down a big library that would move the start by whole screens. */
function vgridOff() {
  const sc = $('#photoScroll'), grid = $('#photoGrid');
  return grid.offsetParent === sc ? grid.offsetTop : grid.offsetTop - sc.offsetTop;
}

/** The item at the top of the window and how far into its row the window starts (to keep it there after a relayout). */
function vgridAnchor() {
  const off = vgridOff(), view = $('#photoScroll').scrollTop - off;
  if (VG.pin) return { i: VG.pin.i, into: 0, frac: 0, off: off - (VG.flat ? 0 : VG_HEAD) }; // under the title of its group
  if (view <= 0 || !VG.rows.length) return null;
  let lo = 0, hi = VG.rows.length - 1;
  while (lo < hi) { const mid = (lo + hi) >> 1; const r = VG.rows[mid]; if (r.top + r.ht <= view) lo = mid + 1; else hi = mid; }
  let k = lo;
  while (k < VG.rows.length && VG.rows[k].h) k++; // a group header: anchor to its first row
  const r = VG.rows[k];
  return r && { i: r.start, into: Math.max(0, view - r.top), frac: Math.max(0, view - r.top) / r.ht, off };
}

function vgridRestore(a) {
  if (!a) return;
  let lo = 0, hi = VG.rows.length - 1;
  while (lo < hi) { const mid = (lo + hi + 1) >> 1; const r = VG.rows[mid]; if (!r.h && r.start > a.i || r.h && r.g.start > a.i) hi = mid - 1; else lo = mid; }
  const r = VG.rows[lo];
  if (r) $('#photoScroll').scrollTop = a.off + r.top + Math.min(r.ht, a.frac * r.ht);
}

/** The photo under the title at the top of the window; null = nothing drawn. */
function vgridTopPhoto() {
  if (VG.pin) return VG.list[VG.pin.i] || null;
  const view = $('#photoScroll').scrollTop - vgridOff() + (VG.flat ? 0 : VG_HEAD);
  let lo = 0, hi = VG.rows.length - 1;
  while (lo < hi) { const mid = (lo + hi) >> 1; const r = VG.rows[mid]; if (r.top + r.ht <= view) lo = mid + 1; else hi = mid; }
  const r = VG.rows[lo];
  return r ? VG.list[r.h ? r.g.start : r.start] : null;
}

// A month the grid was zoomed into (zoomout.js): its first photo stays at the top, whatever the size of the tiles, until
// the first scroll. One row can hold photos of several months, so the place alone would not say which month it is
// (where.js shows the month of that photo).
/** Puts photo i at the top and keeps it there until the first scroll. */
function vgridGoTo(i) {
  const p = VG.list[i];
  if (!p) return;
  VG.pin = { i, id: p.id, top: 0 };
  vgridLayout(true);
}
/** The same, but nothing stays tied to it. */
function vgridJump(i) { vgridGoTo(i); VG.pin = null; }
function vgridUnpin() { VG.pin = null; }

// keep: the photo at the top of the window stays there (slider, shape switch, window resize); a new list starts afresh
/** Squares per row for a slider size (the squares grow from it to fill the width). */
function vgridCols(tile, w = $('#photoGrid').clientWidth) {
  return Math.max(1, Math.floor((w + VG_GAP) / (tile + VG_GAP)));
}

function vgridLayout(force, keep = true) {
  const grid = $('#photoGrid');
  const w = grid.clientWidth;
  if (!w || !VG.layer) {
    // view hidden: done when it becomes visible (ResizeObserver). Forget the width, so that layout is not skipped
    // as "same size" — the rows on the page may belong to an older list.
    VG.w = 0;
    return;
  }
  const ratio = S.shape === 'ratio';
  const tile = tileNow();
  const cols = vgridCols(tile, w);
  if (!force && w === VG.w && (ratio ? tile === VG.tile : cols === VG.cols)) return;
  const anchor = keep ? vgridAnchor() : null;
  VG.w = w;
  VG.tile = tile; // as asked for: a later layout with the same size and width is skipped
  VG.cols = cols;
  const ratios = ratio ? VG.list.map(tileRatio) : null;
  let rows, y, use = tile;
  for (let pass = 0; ; pass++) {
    ({ rows, y } = vgridRows(ratios, w, use));
    if (y <= VG_MAX_HEIGHT || use <= TILE_MIN || pass === 4) break;
    use = Math.max(TILE_MIN, Math.floor(use * VG_MAX_HEIGHT / y * 0.97)); // the height grows about with the size
  }
  VG.rows = rows;
  VG.ratios = ratios;
  VG.height = y;
  grid.style.height = y + 'px';
  grid.style.setProperty('--vcols', vgridCols(use, w));
  grid.classList.toggle('justified', ratio);
  vgridResetRows(); // row numbers / positions changed
  vgridRestore(anchor);
  if (VG.pin) VG.pin.top = $('#photoScroll').scrollTop; // any other place = scrolled by the person
  vgridDraw();
}

/** The rows of the whole list (group headers and tiles) at tile size `tile`, and its height. */
function vgridRows(ratios, w, tile) {
  const flat = VG.flat, cols = vgridCols(tile, w);
  VG.size = (w - VG_GAP * (cols - 1)) / cols;
  const rows = [];
  let y = flat ? 12 : 0;
  for (const g of VG.groups) {
    if (!flat) { rows.push({ h: true, g, top: y, ht: VG_HEAD }); y += VG_HEAD; }
    if (ratios) {
      // the row height follows the slider itself, not the square size of a whole number of columns: that one
      // stays the same over several slider steps (e.g. 280…320 px = 3 columns), so those steps changed nothing
      for (const r of justify(ratios, g.start, g.end, w, tile, VG_GAP)) {
        rows.push({ ...r, g, top: y });
        y += r.ht + VG_GAP;
      }
    } else {
      for (let i = g.start; i < g.end; i += cols) {
        rows.push({ start: i, end: Math.min(i + cols, g.end), g, top: y, ht: VG.size });
        y += VG.size + VG_GAP;
      }
    }
  }
  return { rows, y };
}

function vgridDraw() {
  if (!VG.rows.length || !VG.layer) return;
  const sc = $('#photoScroll');
  const view = sc.scrollTop - vgridOff();
  const top = view - VG_BUF, bottom = view + sc.clientHeight + VG_BUF;
  const rowEnd = (r) => r.top + r.ht;
  // first row reaching into the drawn area (binary search: rows are sorted by top)
  let lo = 0, hi = VG.rows.length - 1;
  while (lo < hi) { const mid = (lo + hi) >> 1; if (rowEnd(VG.rows[mid]) < top) lo = mid + 1; else hi = mid; }
  let to = lo;
  while (to < VG.rows.length - 1 && VG.rows[to + 1].top <= bottom) to++;

  // sticky title: the group of the row at the top of the window, once its own header has scrolled away
  if (!VG.flat) {
    let k = lo;
    while (k < VG.rows.length - 1 && rowEnd(VG.rows[k]) <= Math.max(0, view)) k++;
    const r = VG.rows[k];
    const headerGone = view > 0 && r && !(r.h && r.top >= view);
    VG.stick.hidden = !headerGone;
    if (headerGone && VG.stick.dataset.g !== String(r.g.idx)) {
      VG.stick.dataset.g = r.g.idx;
      VG.stick.firstChild.innerHTML = vgHeadHtml(r.g);
      vgridSyncChecks(VG.stick);
    }
    // the next header coming up pushes the sticky one out, so two titles never lie on each other
    let next = k + 1;
    while (next < VG.rows.length && !VG.rows[next].h && VG.rows[next].top < view + VG_HEAD) next++;
    const push = headerGone && VG.rows[next]?.h ? Math.min(0, VG.rows[next].top - view - VG_HEAD) : 0;
    VG.stick.firstChild.style.transform = push ? `translateY(${push}px)` : '';
  } else VG.stick.hidden = true;

  if (lo === VG.from && to === VG.to) return;
  VG.from = lo;
  VG.to = to;
  // Rows already on the page stay untouched: re-creating them made every loaded thumbnail blank for a moment
  // whenever a new row came into range while scrolling. Only rows leaving the range are removed, new ones added.
  for (const [k, el] of VG.nodes) if (k < lo || k > to) { dropPending(el); el.remove(); VG.nodes.delete(k); }
  const html = [], added = [];
  for (let k = lo; k <= to; k++) {
    if (VG.nodes.has(k)) continue;
    const r = VG.rows[k];
    added.push(k);
    if (r.h) { html.push(`<h2 class="vh" style="top:${r.top}px">${vgHeadHtml(r.g)}</h2>`); continue; }
    let tiles = '';
    if (VG.ratios) {
      // justified: widths from the proportions; a full row fills the width exactly (rounding goes to the last tile)
      const ht = Math.round(r.ht * 100) / 100;
      for (let i = r.start; i < r.end; i++) {
        const st = r.last || i < r.end - 1 ? `width:${(VG.ratios[i] * r.ht).toFixed(2)}px` : 'flex:1 1 0';
        const big = vgBig(VG.list[i], Math.min(r.ht, VG.ratios[i] * r.ht)) ? ' data-big="1"' : '';
        tiles += tileHtml(VG.list[i], `data-i="${i}" style="${st}"${big}`);
      }
      html.push(`<div class="vrow" style="top:${r.top}px;height:${ht}px">${tiles}</div>`);
    } else {
      const big = (p) => (vgBig(p, VG.size) ? ' data-big="1"' : '');
      for (let i = r.start; i < r.end; i++) tiles += tileHtml(VG.list[i], `data-i="${i}"${big(VG.list[i])}`);
      html.push(`<div class="vrow" style="top:${r.top}px">${tiles}</div>`);
    }
  }
  if (!added.length) return;
  const tpl = document.createElement('template');
  tpl.innerHTML = html.join('');
  if (sc.classList.contains('zo-hide')) vgridPause(tpl.content); // before they are on the page: not asked for at all
  const els = [...tpl.content.children];
  added.forEach((k, j) => VG.nodes.set(k, els[j]));
  if (VG.sharp?.size) {
    for (const el of els) for (const tile of el.querySelectorAll('.tile[data-big]')) {
      const b = VG.sharp.get(bigTileUrl(VG.list[+tile.dataset.i]));
      if (b) { tile.querySelector('img').after(b); tile.dataset.sharp = '1'; }
    }
    VG.sharp = null;
  }
  VG.layer.append(tpl.content);
  // thumbnails the browser already has (scrolled back, or the grid was rebuilt) show at once, without the fade-in
  for (const el of els) for (const img of el.querySelectorAll('img')) if (img.complete && img.naturalWidth) img.classList.add('ok', 'instant');
  vgridSyncChecks(VG.layer);
  if (els.some((el) => el.querySelector('[data-big]'))) vgridSharpenSoon();
}

/** The years / months cards are shown instead of the grid (zoomout.js): its thumbnails that are not there yet are not
 * asked for, so the covers don't wait behind pictures nobody sees. A request given up is not made on the server either. */
function vgridPause(root = VG.layer) {
  for (const img of root?.querySelectorAll('img:not(.big)[src]') || []) {
    if (img.complete && img.naturalWidth) continue;
    img.dataset.src = img.getAttribute('src');
    img.removeAttribute('src');
  }
}
/** The grid is back: the thumbnails given up are asked for again. */
function vgridResume() {
  for (const img of VG.layer?.querySelectorAll('img[data-src]') || []) {
    if (!img.hasAttribute('src')) img.src = img.dataset.src; // a photo turned meanwhile already has its new one
    delete img.dataset.src;
  }
}

/** A photo (not a video) whose tile's shorter side, in screen pixels, is more than the thumbnail holds. */
function vgBig(p, shortSide) {
  return !p.v && shortSide * (window.devicePixelRatio || 1) > TILE_THUMB * 1.15;
}

// Big tiles: once scrolling pauses, the tiles on screen swap their thumbnail for a 1080 px thumbnail (/api/bigthumb, made
// once and kept like the thumbnails). It is laid over the thumbnail, which stays under it, so the browser keeps the
// thumbnail in memory: the next zoom step builds the tiles again and draws it at once. With a changed src it could be
// dropped, and the new tiles were empty and faded in (the whole grid flashed dark). Then the drawn rows just
// outside the screen are only fetched (not decoded: memory), so they are sharp as soon as they are scrolled to.
// A few at a time, and the next one is always chosen from what is on the page now: tiles that only flew past are not
// asked for at all, and the usual thumbnails (same connections) are never held up.
const VG_SHARP_MAX = 4;
let vgSharpTimer = 0, vgSharpBusy = 0;
const vgSharpFetched = new Set(); // addresses fetched ahead (or failed): not asked for again
function vgridSharpenSoon() {
  clearTimeout(vgSharpTimer);
  vgSharpTimer = setTimeout(vgridSharpen, 60);
}
function vgridSharpen() {
  if (!VG.layer) return;
  const sc = $('#photoScroll').getBoundingClientRect();
  if (!sc.height) return; // another view is shown
  const mid = (sc.top + sc.bottom) / 2, todo = [];
  for (const tile of VG.layer.querySelectorAll('.tile[data-big]:not([data-sharp])')) {
    const b = tile.getBoundingClientRect();
    const p = VG.list[+tile.dataset.i], img = tile.querySelector('img');
    if (!p || !img || String(p.id) !== tile.dataset.id) continue;
    const near = b.bottom >= sc.top - 200 && b.top <= sc.bottom + 200, url = bigTileUrl(p);
    if (!near && vgSharpFetched.has(url)) continue;
    todo.push({ p, tile, img, url, near, far: Math.abs((b.top + b.bottom) / 2 - mid) });
  }
  todo.sort((a, b) => b.near - a.near || a.far - b.far);
  for (const t of todo) {
    // one place stays free for a tile that comes on screen while the others are fetched ahead
    if (vgSharpBusy >= (t.near ? VG_SHARP_MAX : VG_SHARP_MAX - 1)) break;
    vgSharpBusy++;
    const big = new Image();
    let done;
    if (t.near) {
      t.tile.dataset.sharp = '1';
      big.decoding = 'async';
      big.src = t.url;
      done = big.decode().then(() => {
        if (!t.img.isConnected || bigTileUrl(t.p) !== t.url) return; // gone, or rotated meanwhile
        big.className = 'big ok instant';
        big.alt = '';
        t.img.after(big);
      });
    } else {
      vgSharpFetched.add(t.url);
      done = new Promise((ok) => { big.onload = big.onerror = ok; big.src = t.url; });
    }
    done.catch(() => {}).then(() => { vgSharpBusy--; vgridSharpen(); }); // could not be made: the thumbnail stays
  }
}

// Group header: ○ (select the whole month / year) · TITLE · line · count ("STYCZEŃ 2025 ○ ──── 212 zdjęć")
function vgHeadHtml(g) {
  return `<button class="gck" data-g="${g.idx}" title="${et('Zaznacz wszystkie z tej grupy (drugi klik odznacza)')}"></button>`
    + `<span class="vt">${esc(g.title)}</span><span class="vline"></span><small>${g.count}</small>`;
}

/** How much of group g is selected: 0 none, 1 some, 2 all. */
function vgGroupSel(g) {
  let n = 0;
  for (let i = g.start; i < g.end; i++) if (S.sel.has(VG.list[i].id)) n++;
  return n === 0 ? 0 : n === g.end - g.start ? 2 : 1;
}

/** The ○ / – / ✓ of the group headers on the page (after any selection change; only the drawn headers). */
function vgridSyncChecks(root) {
  if (VG.flat || !VG.layer) return;
  const roots = root ? [root] : [VG.layer, VG.stick];
  for (const r of roots) for (const b of r.querySelectorAll('.gck')) {
    const g = VG.groups[+b.dataset.g];
    if (!g) continue;
    const st = vgGroupSel(g);
    b.classList.toggle('all', st === 2);
    b.classList.toggle('part', st === 1);
    b.setAttribute('aria-pressed', st === 2 ? 'true' : st === 1 ? 'mixed' : 'false');
  }
}

// rows are rebuilt from the items on the next draw (after a layout change)
function vgridResetRows() {
  VG.from = VG.to = -1;
  VG.nodes.clear();
  // the sharp pictures on the page go over to the new tiles (vgridDraw): a step of the size must not sharpen them again
  VG.sharp = new Map();
  if (!VG.layer) return;
  for (const b of VG.layer.querySelectorAll('img.big')) VG.sharp.set(b.getAttribute('src'), b);
  dropPending(VG.layer);
  VG.layer.innerHTML = '';
}

let vgFrame = 0;
$('#photoScroll').addEventListener('scroll', () => {
  if (VG.pin && !ZO.level && Math.abs($('#photoScroll').scrollTop - VG.pin.top) > 2) vgridUnpin();
  if (!vgFrame) vgFrame = requestAnimationFrame(() => { vgFrame = 0; vgridDraw(); });
  if (VG.layer?.querySelector('[data-big]:not([data-sharp])')) vgridSharpenSoon();
}, { passive: true });
// the width sets the columns; the height sets the biggest tile size (tileMax)
const vgResize = new ResizeObserver(() => { vgridLayout(false); if (typeof syncTileSlider === 'function') syncTileSlider(); });
vgResize.observe($('#photoGrid'));
vgResize.observe($('#photoScroll'));
