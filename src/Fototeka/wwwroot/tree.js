'use strict';
// Folder tree in the sidebar of the Zdjęcia tab ("Foldery", next to the calendar); the grid shows the chosen folders.
//
// A ticked check box means "these photos are shown": with nothing chosen every folder is ticked. A folder always means the
// folder with everything below it. Click on the name: only that folder (again: all photos). Check box or Ctrl+click: show or
// hide a folder. A folder with photos of its own and subfolders has one more row, "zdjęcia luzem": only the photos lying
// directly in it.
//
// S.fold: null (everything) | [] (nothing) | [{d: folder, own?: true, not?: true}…]
//   d: '' = all folders, also ones added later; own = only the photos directly in d (that extra row); not = hidden.
//   The entry closest to a folder decides: [{d: ''}, {d: 'D:\\A', not: true}] = everything except D:\A.
// The choice narrows the grid after the search and the filters, like the calendar's period; both work together.

const dirKey = (d) => d.replace(/[\\/]+$/, '').toLowerCase();
const foldKey = (e) => dirKey(e.d);
const under = (k, top) => k.startsWith(top + '\\');
const foldCovers = (e, k) => { const f = foldKey(e); return f === '' || f === k || under(k, f); };
/** Is the folder k shown (own: the photos directly in it)? */
function foldShows(F, k, own) {
  let best = null;
  for (const e of F) {
    if (e.own) { if (own && foldKey(e) === k) return !e.not; } else if (foldCovers(e, k) && (!best || foldKey(e).length > foldKey(best).length)) best = e;
  }
  return !!best && !best.not;
}

let foldMemo = { of: null, dirs: new Map() }; // folder → shown or not, for the choice it was made for
function inFold(p) {
  const F = S.fold;
  if (!F) return true;
  if (foldMemo.of !== F) foldMemo = { of: F, dirs: new Map() };
  let r = foldMemo.dirs.get(p.d);
  if (r === undefined) { const k = dirKey(p.d); foldMemo.dirs.set(p.d, r = foldShows(F, k, true)); }
  return r;
}

const dirName = (d) => { const s = d.replace(/[\\/]+$/, ''); return s.slice(s.lastIndexOf('\\') + 1) || d; };
/** "Wakacje 2026, Skany +2", "wszystkie foldery oprócz: Skany": the chip above the grid, the filter lists and saved albums. */
function foldText(F) {
  const names = (list) => {
    const a = list.map((e) => (!e.d ? t('wszystkie foldery') : e.own ? t('{0} (tylko luzem)', dirName(e.d)) : dirName(e.d)));
    return a.length <= 2 ? a.join(', ') : `${a.slice(0, 2).join(', ')} +${a.length - 2}`;
  };
  const on = F.filter((e) => !e.not), off = F.filter((e) => e.not);
  if (!on.length) return t('żaden folder');
  return off.length ? t('{0} oprócz: {1}', names(on), names(off)) : names(on);
}

// ---------------------------------------------------------------- the tree itself: every folder that has photos in it
let treeMemo = { photos: null, roots: null, tops: [], byKey: new Map() };
function tree() {
  if (treeMemo.photos === S.photos && treeMemo.roots === S.roots) return treeMemo;
  const byKey = new Map(), tops = [];
  const node = (path) => ({ key: dirKey(path), path, name: dirName(path), kids: [], own: false });
  // a chosen folder inside another chosen one is a branch of it, not a second tree
  const keys = S.roots.map(dirKey);
  const roots = S.roots.filter((r, i) => !keys.some((k, j) => j !== i && (under(keys[i], k) || (k === keys[i] && j < i))));
  for (const d of new Set(S.photos.map((p) => p.d))) {
    const k = dirKey(d);
    const root = roots.find((r) => k === dirKey(r) || under(k, dirKey(r))) || d;
    let n = byKey.get(dirKey(root));
    if (!n) { n = node(root); byKey.set(n.key, n); tops.push(n); }
    let path = root.replace(/\\+$/, '');
    for (const part of d.slice(path.length).split('\\').filter(Boolean)) {
      path += '\\' + part;
      let kid = byKey.get(dirKey(path));
      if (!kid) { kid = node(path); byKey.set(kid.key, kid); n.kids.push(kid); }
      n = kid;
    }
    n.own = true;
  }
  // folders named after a year ("2026", "2026 wakacje"): the newest first, like the photos; the rest by name after them
  const year = (n) => { const m = /^(?:19|20)\d\d(?!\d)/.exec(n.name); return m ? +m[0] : 0; };
  const byName = (a, b) => year(b) - year(a) || a.name.localeCompare(b.name, LOCALE, { numeric: true });
  for (const n of byKey.values()) n.kids.sort(byName);
  tops.sort(byName);
  // two chosen folders of the same name ("DCIM" of two phones): with the folder they are in
  for (const n of tops) if (tops.some((o) => o !== n && o.name === n.name)) n.label = `${n.name} (${dirName(n.path.slice(0, -n.name.length)) || n.path})`;
  return (treeMemo = { photos: S.photos, roots: S.roots, tops, byKey });
}

// check box: 1 = all of it is shown, 0.5 = a part, 0 = nothing
function foldState(n) {
  const F = S.fold;
  if (!F) return 1;
  if (!F.some((e) => under(foldKey(e), n.key) || (e.own && foldKey(e) === n.key))) return foldShows(F, n.key, false) ? 1 : 0;
  const parts = n.kids.map(foldState);
  if (n.own) parts.push(ownState(n));
  return parts.every((s) => s === 1) ? 1 : parts.every((s) => s === 0) ? 0 : 0.5;
}
const ownState = (n) => (!S.fold || foldShows(S.fold, n.key, true) ? 1 : 0);

function setFold(F) {
  const at = !F && S.fold && S.view === 'photos' && !ZO.level ? vgridTopPhoto() : null;
  vgridUnpin();
  S.fold = F;
  S.dirty.photos = true;
  renderPhotos();
  $('#photoScroll').scrollTop = 0;
  if (at) vgridJump(S.list.indexOf(at)); // all folders again: at the photos you were looking at
  whereSync();
}
const foldClear = () => setFold(null);

/** Click on a name: only this folder; on the only chosen one: all photos again. */
function foldOnly(n, own) {
  const F = S.fold;
  if (F && F.length === 1 && foldKey(F[0]) === n.key && !!F[0].own === own) { foldClear(); return; }
  setFold([own ? { d: n.path, own: true } : { d: n.path }]);
}

/** Check box: show this folder too, or hide it. All ticked = everything (null), all unticked = nothing ([]). */
function foldToggle(n, own) {
  const on = (own ? ownState(n) : foldState(n)) !== 1;
  const within = (e) => foldKey(e) === n.key ? !own || !!e.own : !own && under(foldKey(e), n.key);
  const F = (S.fold || [{ d: '' }]).filter((e) => !within(e));
  if (foldShows(F, n.key, own) !== on) F.push({ d: n.path, ...(own && { own }), ...(!on && { not: true }) });
  S.fold = F;
  const all = tree().tops.map(foldState);
  setFold(all.every((s) => s === 1) ? null : all.every((s) => s === 0) ? [] : F);
}

// ---------------------------------------------------------------- sidebar
let treeOpen = null; // Set of open folders (keys); the first time the chosen folders themselves
function isOpen(n) {
  if (!treeOpen) { const v = pref('treeOpen', null); treeOpen = new Set(Array.isArray(v) ? v : tree().tops.map((x) => x.key)); }
  return treeOpen.has(n.key);
}
function setOpen(n, open) {
  if (!n.kids.length || isOpen(n) === open) return;
  if (open) treeOpen.add(n.key); else treeOpen.delete(n.key);
  setPref('treeOpen', [...treeOpen]);
  renderTree();
}

let treeBase = []; // what passes the search, the filters and the period: the numbers next to the folders
function renderTree(base = treeBase) {
  treeBase = base;
  const body = $('#treeBody');
  if (S.side !== 'tree' || !S.photos.length) { body.innerHTML = ''; return; }
  const had = document.activeElement && body.contains(document.activeElement) ? document.activeElement.dataset : null;
  const T = tree(), direct = new Map();
  for (const p of base) direct.set(p.d, (direct.get(p.d) || 0) + 1);
  const own = new Map();
  for (const [d, n] of direct) { const k = dirKey(d); own.set(k, (own.get(k) || 0) + n); }
  const total = new Map();
  const sum = (n) => { const c = n.kids.reduce((a, k) => a + sum(k), own.get(n.key) || 0); total.set(n.key, c); return c; };
  T.tops.forEach(sum);
  const rows = [];
  let deep = 0;
  const but = !!S.fold && S.fold.some((e) => !e.d); // "everything except …": no highlight, it would cover nearly every row
  // more: for every level above this row, whether its line goes on below (another folder of that level follows)
  const row = (n, more, loose) => {
    const st = loose ? ownState(n) : foldState(n), c = loose ? own.get(n.key) || 0 : total.get(n.key);
    const name = loose ? t('zdjęcia luzem') : n.label || n.name;
    const data = `data-k="${esc(n.key)}"${loose ? ' data-own="1"' : ''}`;
    const arrow = !loose && n.kids.length;
    const open = arrow && isOpen(n);
    deep = Math.max(deep, more.length);
    const lines = more.map((on, i) => `<i class="tr-line${on ? ' on' : ''}${i === more.length - 1 ? ' tee' : ''}"></i>`).join('');
    rows.push(`<div class="tr-row${st === 1 && S.fold && !but ? ' sel' : ''}${c ? '' : ' zero'}${loose ? ' own' : ''}${open ? ' open' : ''}">${lines}`
      + (arrow ? `<button class="tr-arr" ${data} data-a="open" tabindex="-1" aria-expanded="${open}" title="${open ? et('Zwiń folder') : et('Rozwiń folder')}"><b>${open ? '−' : '+'}</b></button>` : `<span class="tr-arr${more.length ? ' end' : ''}"></span>`)
      + `<input type="checkbox" ${data} data-a="check"${st === 1 ? ' checked' : ''}${st === 0.5 ? ' data-half' : ''} title="${et('Zaznaczony folder jest widoczny')}" aria-label="${esc(name)}">`
      + `<button class="tr-name" ${data} data-a="name" title="${esc(loose ? t('Tylko zdjęcia leżące bezpośrednio w: {0}', n.path) : n.path)}"><span>${loose ? '🖼' : '📁'} ${esc(name)}</span><small>${nf.format(c)}</small></button></div>`);
    if (!open) return;
    if (n.own) row(n, [...more, true], true);
    n.kids.forEach((k, i) => row(k, [...more, i < n.kids.length - 1], false));
  };
  for (const n of T.tops) row(n, [], false);
  const lim = limitParts(true);
  if (S.period) lim.push(periodText(S.period));
  // many levels open: narrower steps, so the names still fit
  body.innerHTML = `<div class="tree" style="--tw:${Math.min(18, Math.max(10, Math.floor(72 / (deep || 1))))}px">${rows.join('')}</div>`
    + `<div class="cn-sum"><b>${esc(S.fold ? capFirst(foldText(S.fold)) : t('Wszystkie foldery'))}</b><br>`
    + `${lim.length ? `<span class="cn-filter">${esc(t('Filtr: {0}', lim.join(', ')))}</span><br>` : ''}${countText(base.filter(inFold))}</div>`
    + (S.fold ? `<button class="cn-all" data-a="all">${et('Zaznacz wszystkie')}</button>` : `<button class="cn-all" data-a="none">${et('Odznacz wszystkie')}</button>`)
    + `<div class="cn-hint">${et('Klik w nazwę — tylko ten folder')}<br>${et('Pole wyboru — pokaż lub ukryj folder')}</div>`;
  for (const i of body.querySelectorAll('[data-half]')) i.indeterminate = true;
  // the rows were drawn again: the keyboard stays where it was
  if (had && had.k != null) {
    const same = [...body.querySelectorAll(`[data-a="${had.a}"]`)].find((x) => x.dataset.k === had.k && x.dataset.own === had.own);
    if (same) same.focus({ preventScroll: true });
  }
}

const treeNode = (el) => tree().byKey.get(el.dataset.k);
$('#treeBody').addEventListener('click', (e) => {
  const b = e.target.closest('[data-a]');
  if (!b) return;
  if (b.dataset.a === 'all') { foldClear(); return; }
  if (b.dataset.a === 'none') { setFold([]); return; }
  const n = treeNode(b), own = !!b.dataset.own;
  if (!n) return;
  if (b.dataset.a === 'open') setOpen(n, !isOpen(n));
  else if (b.dataset.a === 'check' || e.ctrlKey || e.metaKey) foldToggle(n, own);
  else foldOnly(n, own);
});
// right click on a folder; not on "zdjęcia luzem" (a main folder always means its subfolders too)
$('#treeBody').addEventListener('contextmenu', (e) => {
  const b = e.target.closest('.tr-row')?.querySelector('.tr-name');
  if (!b) return;
  e.preventDefault();
  const n = treeNode(b);
  if (!n || b.dataset.own || partHidden('tabdups')) return;
  ctxShow(n.label || n.name, [{ act: 'dups', ic: '⧉', label: t('Szukaj duplikatów do tego folderu') }], e.clientX, e.clientY);
  CTX = { run: () => dupsForFolder(n.path) };
});
// ↑ ↓ between the rows, → opens a folder, ← closes it
$('#treeBody').addEventListener('keydown', (e) => {
  const b = e.target.closest('[data-k]');
  if (!b || !/^Arrow/.test(e.key)) return;
  e.preventDefault();
  e.stopPropagation();
  const n = treeNode(b);
  if (e.key === 'ArrowRight' || e.key === 'ArrowLeft') { if (n && !b.dataset.own) setOpen(n, e.key === 'ArrowRight'); return; }
  const all = [...$('#treeBody').querySelectorAll(`[data-a="${b.dataset.a}"]`)];
  const next = all[all.indexOf(b) + (e.key === 'ArrowDown' ? 1 : -1)];
  if (next) { next.focus(); next.scrollIntoView({ block: 'nearest' }); }
});

/** "Kalendarz" / "Foldery" above the panel. The choice of both stays: a month and a folder can be shown together. */
function setSide(side) {
  S.side = side;
  setPref('side', side);
  $('#sideNav').classList.toggle('tree-on', side === 'tree');
  for (const b of $('#sideSeg').children) { b.classList.toggle('active', b.dataset.side === side); b.setAttribute('aria-pressed', String(b.dataset.side === side)); }
  renderTree();
}
$('#sideSeg').addEventListener('click', (e) => { const b = e.target.closest('button'); if (b) setSide(b.dataset.side); });
$('#foldClear').addEventListener('click', foldClear);
setSide(S.side);
