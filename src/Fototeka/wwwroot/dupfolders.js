'use strict';
// Duplikaty → „Według folderów”: the folders the copies go from, as tiles, and an optional main folder whose photos stay.
// With a main folder only files with an identical copy in it go; without one a copy outside the ticked folders must stay.
// Only files with identical content. The choice lives as long as the program runs; it is not remembered for the next start.

const folderKey = (d) => d.replace(/\\+$/, '').toLowerCase(); // Windows: the case of a path does not matter
const isUnder = (key, main) => key === main || key.startsWith(main + '\\');
const byCount = (a, b) => b.n - a.n || (a.key < b.key ? -1 : 1);
function countFolders(files) {
  const m = new Map();
  for (const p of files) {
    const key = folderKey(p.d), f = m.get(key);
    if (f) f.n++; else m.set(key, { key, d: p.d, n: 1 });
  }
  return [...m.values()].sort(byCount);
}
/** Folders that hold duplicates themselves (a subfolder is a folder of its own), the one with the most files first. */
const foldersOfDups = (groups) => countFolders(groups.flat());
/**
 * The files of these folders that may go. A group that lies in them as a whole is left alone: the folders do not say which
 * of its copies should stay. whole / none = groups left as they are, because all / not one of their files are there.
 */
function pickByFolders(groups, keys) {
  const items = [];
  let whole = 0, none = 0;
  for (const g of groups) {
    const there = g.filter((p) => keys.has(folderKey(p.d)));
    if (!there.length) none++;
    else if (there.length === g.length) whole++;
    else items.push(...there);
  }
  return { items, whole, none };
}
/**
 * The copies of what the main folder (with its subfolders) holds. A group without a file there is never touched (none), and
 * nothing inside the main folder is (whole = groups that lie in it as a whole). skip = folders the user unticked.
 */
function pickByMain(groups, main, skip = new Set()) {
  const items = [];
  let whole = 0, none = 0;
  for (const g of groups) {
    const out = g.filter((p) => !isUnder(folderKey(p.d), main));
    if (out.length === g.length) none++;
    else if (!out.length) whole++;
    else items.push(...out.filter((p) => !skip.has(folderKey(p.d))));
  }
  return { items, whole, none };
}
/** What can be the main folder: every folder with duplicates and those above it, up to the library folder. In path order. */
function mainFolders(groups, roots) {
  const tops = roots.map(folderKey).sort((a, b) => a.length - b.length), m = new Map(); // a root inside another one: up to the outer one
  for (const f of foldersOfDups(groups)) {
    const top = tops.find((r) => isUnder(f.key, r)) ?? f.key;
    for (let d = f.d.replace(/\\+$/, ''); d && isUnder(folderKey(d), top); d = d.slice(0, Math.max(0, d.lastIndexOf('\\')))) {
      const key = folderKey(d), had = m.get(key);
      if (had) had.n += f.n; else m.set(key, { key, d, n: f.n });
    }
  }
  return [...m.values()].sort((a, b) => a.key.localeCompare(b.key, undefined, { numeric: true }));
}
/**
 * The tiles of the view: up to 6 folders one tile each; more are joined by the folder they are in ({dir, kids}), and a folder
 * that is alone there stays a tile of its own. The order of the folders is kept: the first one of a group gives its place,
 * then the biggest tiles go up.
 */
function folderTiles(folders) {
  const tile = (list) => ({ kids: list, dir: '', key: list[0].key, n: list.reduce((a, f) => a + f.n, 0) });
  if (folders.length <= 6) return folders.map((f) => tile([f]));
  const m = new Map();
  for (const f of folders) {
    const d = f.d.replace(/\\+$/, ''), dir = d.slice(0, Math.max(0, d.lastIndexOf('\\'))) || d, key = folderKey(dir);
    const had = m.get(key);
    if (had) had.list.push(f); else m.set(key, { dir, key, list: [f] });
  }
  return [...m.values()].map((g) => (g.list.length > 1 ? { ...tile(g.list), dir: g.dir, key: 'g:' + g.key } : tile(g.list))).sort(byCount);
}

// ---------------------------------------------------------------- the view
const FV = { main: null, q: '', open: new Map(), skip: new Set(), drop: new Set(), only: null }; // skip: unticked with a main folder, drop: ticked without; only: ids shown by "Pokaż te duplikaty"
let foldList = []; // the folders on the tiles
let going = new Map(); // folder → how many of its files go
const foldPath = (f) => f.d.replace(/\\+$/, ''), foldLeaf = (f) => foldPath(f).split('\\').pop();
const foldOn = (f) => (FV.main ? !FV.skip.has(f.key) : FV.drop.has(f.key));
const foldSeen = (f) => norm(f.d).includes(norm(FV.q.trim()));
/** What goes: only from ticked folders that the search shows, a folder out of sight is left alone. */
const foldFound = () => {
  const off = new Set(foldList.filter((f) => !foldSeen(f)).map((f) => f.key));
  return FV.main ? pickByMain(S.dupGroups, FV.main.key, new Set([...FV.skip, ...off])) : pickByFolders(S.dupGroups, new Set([...FV.drop].filter((k) => !off.has(k))));
};
const foldMainPath = () => (FV.main ? foldPath(FV.main) : null); // ♥ and albums of a copy go to the file there
const foldShown = () => folderTiles(foldList).map((g) => ({ ...g, kids: g.kids.filter(foldSeen) })).filter((g) => g.kids.length);
/** Another main folder: all folders with its copies are ticked again; none: nothing is ticked. */
function foldMain(d) {
  const key = d && folderKey(d);
  if ((FV.main?.key ?? null) === (key || null)) return;
  FV.main = d ? { key, d } : null;
  FV.q = '';
  FV.skip.clear(); FV.drop.clear(); FV.open.clear();
}
/** The files of "Pokaż te duplikaty" while some of them are left, otherwise null: the folders again (renderDups). */
function foldPicked() {
  if (FV.only && !S.dupGroups.some((g) => g.some((p) => FV.only.has(p.id)))) FV.only = null;
  return FV.only;
}
/** In that list: where the photo of this group stays. */
function foldStays(g) {
  const left = g.filter((p) => !FV.only.has(p.id)), p = left.find((x) => FV.main && isUnder(folderKey(x.d), FV.main.key)) || left[0];
  return p ? t('Zostaje: {0}', fullPath(p)) + (left.length > 1 ? ` +${left.length - 1}` : '') : '';
}

function foldDraw() {
  const M = FV.main, off = M ? FV.skip : FV.drop, win = $('#dupFold'), typing = document.activeElement?.id === 'dupFoldQ';
  const scroll = win.querySelector('.dtiles')?.scrollTop || 0;
  $('#dupBar').hidden = $('#dupScroll').hidden = true;
  $('#dupList').innerHTML = '';
  win.hidden = false;
  foldList = M ? countFolders(pickByMain(S.dupGroups, M.key).items) : foldersOfDups(S.dupGroups);
  const hint = M ? t('Szukaj folderu') : t('Szukaj folderu, np. Photos from');
  // the explanation shows on hover and while the button has the focus, so also after a click and from the keyboard (app.css)
  const head = `<div class="dmain-h">${esc(t('Folder główny'))}<button type="button" class="dinfo" aria-label="${esc(t('Folder główny'))}" aria-describedby="dupMainTip">i</button>`
    + `<span id="dupMainTip" role="tooltip">${esc(t('W folderze głównym zdjęcia zawsze zostają. Z zaznaczonych folderów znikną tylko te, które mają w nim identyczną kopię. Folder główny nie jest obowiązkowy.'))}</span></div>`;
  win.innerHTML = `<div class="dways">${foldList.length > 6 || FV.q ? `<input type="search" id="dupFoldQ" value="${esc(FV.q)}" placeholder="${esc(hint)}" aria-label="${esc(hint)}" autocomplete="off" spellcheck="false">` : ''}`
    + `<div class="dmain${M ? '' : ' none'}">${head}${M ? `<b>${esc(foldLeaf(M))}<button type="button" id="dupMainCopy" title="${esc(t('Kopiuj ścieżkę'))}" aria-label="${esc(t('Kopiuj ścieżkę'))}"><svg viewBox="0 0 16 16" width="14" height="14" fill="none" stroke="currentColor" stroke-width="1.4" aria-hidden="true"><rect x="5.5" y="5.5" width="8" height="8" rx="1.5"/><path d="M10.5 3.5v-1h-8v8h1"/></svg></button></b><span class="dpath" title="${esc(foldPath(M))}">${esc(foldPath(M))}</span><em>✓ ${esc(t('Zdjęcia w tym folderze i jego podfolderach zostają'))}</em>` : `<span>${esc(t('nieobowiązkowy'))}</span>`}`
    + `<button type="button" id="dupMainPick">${esc(M ? t('Zmień…') : t('Wybierz…'))}</button></div><div class="dtiles"></div>${M ? '<svg class="drib" aria-hidden="true"></svg>' : ''}</div>`
    + `<div class="dfoot"><div id="dupFoldSum" aria-live="polite"></div><div class="dup-acts"><button type="button" id="dupFoldShow">${esc(t('Pokaż te duplikaty'))}</button><button type="button" id="dupFoldGo" class="primary"></button></div></div>`;
  foldSum();
  foldTiles();
  const list = win.querySelector('.dtiles');
  list.scrollTop = scroll;
  list.addEventListener('change', (e) => {
    const k = e.target.dataset.k, on = e.target.checked, g = foldShown().find((x) => x.key === k); // with a search: only the folders left
    for (const f of g ? g.kids : foldList.filter((x) => x.key === k)) { if (on === !M) off.add(f.key); else off.delete(f.key); }
    foldSum();
    foldTiles();
  });
  list.addEventListener('click', (e) => {
    const b = e.target.closest('[data-open]');
    if (b) { FV.open.set(b.dataset.open, b.getAttribute('aria-expanded') !== 'true'); foldTiles(); }
  });
  list.addEventListener('scroll', foldRibbons, { passive: true });
  new ResizeObserver(() => { if (list.isConnected && !win.hidden) { foldRibbons(); foldTip(); } }).observe(win.querySelector('.dways'));
  foldTip();
  const q = $('#dupFoldQ');
  const find = (w) => { FV.q = q.value = w; foldSum(); foldTiles(); };
  q?.addEventListener('input', () => find(q.value));
  $('#dupFoldSum').addEventListener('click', (e) => { if (e.target.id === 'dupFoldAll') { find(''); q.focus(); } });
  if (q && typing) { q.focus({ preventScroll: true }); q.setSelectionRange(q.value.length, q.value.length); }
  $('#dupMainPick').addEventListener('click', foldPickMain);
  $('#dupMainCopy')?.addEventListener('click', async () => toast(await copyText(foldPath(M)) ? t('Skopiowano ścieżkę') : t('Nie udało się skopiować do schowka')));
  $('#dupFoldShow').addEventListener('click', () => {
    const { items } = foldFound();
    FV.only = new Set(items.map((p) => p.id));
    setDupSel(items);
    renderDups();
    $('#dupScroll').scrollTop = 0;
  });
  $('#dupFoldGo').addEventListener('click', () => cleanDups(t('Uporządkuj duplikaty z wybranych folderów'), foldFound().items, foldMainPath()));
}
$('#dupBack').addEventListener('click', () => { FV.only = null; setDupSel([]); renderDups(); });

/** What goes, where the photos stay and what is left alone. */
function foldSum() {
  const { items, whole, none } = foldFound(), n = items.length, keep = !!FV.main, go = new Set(items.map((p) => p.id));
  going = new Map(countFolders(items).map((f) => [f.key, f.n]));
  foldStay = countFolders(S.dupGroups.flatMap((g) => (g.some((p) => go.has(p.id)) ? g.filter((p) => !go.has(p.id)) : [])));
  const line = (k, text, tip = '') => (k ? `<p class="muted"${tip ? ` title="${esc(tip)}"` : ''}>${esc(text)}</p>` : ''), o = grup(none);
  const where = foldStay.slice(0, 3).map((f) => `${foldLeaf(f)} (${nf.format(f.n)})`).join(', ') + (foldStay.length > 3 ? ` +${foldStay.length - 3}` : '');
  const ticked = foldList.filter(foldOn), seen = ticked.filter(foldSeen).length, hid = ticked.length - seen;
  $('#dupFoldGo').textContent = FV.q.trim() && n ? t('Uporządkuj {0} z {1}…', duplikatow(n), `${nf.format(seen)} ${plural(seen, 'folderu', 'folderów', 'folderów')}`) : t('Uporządkuj {0}…', duplikatow(n));
  $('#dupFoldGo').disabled = $('#dupFoldShow').disabled = !n;
  const hidden = hid ? `<div class="dhid">${esc(t('Szukanie ukrywa {0}. Nic stamtąd nie zniknie.', `${nf.format(hid)} ${plural(hid, 'inny zaznaczony folder', 'inne zaznaczone foldery', 'innych zaznaczonych folderów')}`))} <button type="button" id="dupFoldAll">${esc(t('Pokaż wszystkie'))}</button></div>` : '';
  $('#dupFoldSum').innerHTML = hidden + (!keep && !FV.drop.size ? `<p class="muted">${esc(t('Zaznacz foldery, z których mają zniknąć duplikaty.'))}</p>`
    : (n ? `<div class="dkeep">${dupIco('ok', 16)}${esc(t('Do uporządkowania: {0} ({1}).', kopii(n), fmtSize(sizeOf(items))))} ${esc(keep ? t('Każda ma identyczny plik w folderze głównym.') : t('W każdej grupie zostaje co najmniej jedna kopia.'))}</div>` : '')
      + line(n && !keep, t('Zdjęcia zostaną w: {0}', where), foldStay.map((f) => `${foldPath(f)} (${nf.format(f.n)})`).join('\n'))
      + line(whole, keep ? t('{0} bez zmian: wszystkie kopie leżą w folderze głównym.', grup(whole)) : t('{0} bez zmian, bo wszystkie kopie są w zaznaczonych folderach. Wskaż folder główny, żeby je też uporządkować.', zdjec(whole)))
      + line(none, keep ? t('{0} bez zmian: brak kopii w folderze głównym. Możesz potem wybrać inny folder główny.', o) : t('{0} bez zmian: żadna z kopii nie leży w zaznaczonych folderach.', o)));
}
let foldStay = []; // where the copies of what goes stay: folders with the number of files
const duplikatow = (n) => `${nf.format(n)} ${plural(n, 'duplikat', 'duplikaty', 'duplikatów')}`;

/** The tiles; drawn again after every change, the keyboard stays where it was. */
function foldTiles() {
  const win = $('#dupFold'), list = win.querySelector('.dtiles'), was = list.contains(document.activeElement) ? { ...document.activeElement.dataset } : null;
  const inDir = new Map(); // folder → its own files (without subfolders, they are folders of their own)
  for (const p of S.photos) { const k = folderKey(p.d), c = inDir.get(k) || { n: 0, film: false }; c.n++; c.film ||= !!p.v; inDir.set(k, c); }
  const allOf = (fs) => fs.reduce((a, f) => { const c = inDir.get(f.key); return c ? { n: a.n + c.n, film: a.film || c.film } : a; }, { n: 0, film: false });
  const ofAll = (c) => (c.film ? zPlikow(c.n) : `${nf.format(c.n)} ${plural(c.n, 'zdjęcia', 'zdjęć', 'zdjęć')}`); // after "z": „z 140 zdjęć”
  const gone = (n, what) => t('{0} do uporządkowania', `<b>${what(n)}</b>`), stay = new Map(foldStay.map((f) => [f.key, f.n]));
  const stays = (n) => `<em>${esc(t('zostaje tu: {0}', nf.format(n)))}</em>`;
  const numbers = (fs) => { // the right side of a tile: [first line, second line]
    const on = fs.filter(foldOn), go = on.reduce((a, f) => a + (going.get(f.key) || 0), 0), all = fs.reduce((a, f) => a + f.n, 0), left = fs.reduce((a, f) => a + (stay.get(f.key) || 0), 0);
    if (!FV.main) return [t('{0} w duplikatach', `<b>${plikow(all)}</b>`), [on.length ? t('{0} do uporządkowania', kopii(go)) : '', left ? stays(left) : ''].filter(Boolean).join(' · ')];
    const c = allOf(fs), of = ofAll(c);
    return [on.length ? gone(go, kopii) : `<b>${kopii(all)}</b> ${plural(all, 'zostaje', 'zostają', 'zostaje')}`, fs.length > 1 ? t('z {0} w folderach', of) : t('z {0} w folderze', of)];
  };
  const box = (key, fs, name) => { const on = fs.filter(foldOn).length; return `<input type="checkbox" data-k="${esc(key)}"${on === fs.length ? ' checked' : ''}${on && on < fs.length ? ' data-half' : ''} aria-label="${esc(name)}">`; };
  const kid = (f) => {
    const on = foldOn(f), c = allOf([f]), go = going.get(f.key) || 0, left = stay.get(f.key) || 0;
    return `<label class="dkid${on ? '' : ' off'}" title="${esc(foldPath(f))}">${box(f.key, [f], foldPath(f))}<span>${esc(foldLeaf(f))}${FV.main && f.n === c.n ? `<i>${esc(t('same kopie'))}</i>` : ''}</span>`
      + `<div class="n">${FV.main ? t('{0} z {1}', `<b>${nf.format(f.n)}</b>`, ofAll(c)) : (left ? stays(left) + ' · ' : '') + (on ? gone(go, plikow) : t('{0} w duplikatach', `<b>${plikow(f.n)}</b>`))}</div></label>`;
  };
  const all = foldShown(), asked = !!FV.q.trim();
  list.innerHTML = all.map((g) => {
    const on = g.kids.filter(foldOn).length, [a, b] = numbers(g.kids), one = g.kids[0];
    // one group only, or a search: its folders show at once
    const open = g.dir && (asked || (FV.open.get(g.key) ?? all.length === 1)), many = `${nf.format(g.kids.length)} ${plural(g.kids.length, 'folder', 'foldery', 'folderów')}`;
    const below = !g.dir ? `<span>${esc(foldPath(one))}</span>` : asked ? `<span>${many}</span>`
      : `<button type="button" data-open="${esc(g.key)}" aria-expanded="${open}">${open ? '▾ ' + esc(t('zwiń {0}', many)) : '▸ ' + esc(t('pokaż {0}', many))}</button>`;
    return `<label class="dtile${on === g.kids.length || (on && FV.main) ? ' on' : FV.main ? ' off' : ''}">${box(g.key, g.kids, g.dir || foldPath(one))}<div><b>${esc(g.dir || foldLeaf(one))}</b>${below}</div><div class="n">${a}${b ? `<br><small>${b}</small>` : ''}</div></label>`
      + (open ? `<div class="dkids${on ? ' on' : ''}">${g.kids.map(kid).join('')}</div>` : '');
  }).join('') || `<div class="dnone">${esc(foldList.length ? t('Nie znaleziono folderu.') : t('Żaden plik z folderu „{0}” nie ma identycznej kopii w innych folderach.', foldLeaf(FV.main)))}</div>`;
  for (const i of list.querySelectorAll('[data-half]')) i.indeterminate = true;
  if (was) [...list.querySelectorAll('[data-k],[data-open]')].find((x) => (was.k ? x.dataset.k === was.k : x.dataset.open === was.open))?.focus({ preventScroll: true });
  foldRibbons();
}
// ---- the ribbons from the main folder to the tiles: as thick as the number of copies that go; only an ornament
function foldRibbons() {
  const win = $('#dupFold'), svg = win.querySelector('.drib');
  if (!svg) return;
  const at = svg.getBoundingClientRect(), from = win.querySelector('.dmain').getBoundingClientRect(), list = win.querySelector('.dtiles').getBoundingClientRect();
  const all = foldShown(), rows = [...win.querySelectorAll('.dtile')].map((el, i) => {
    const b = el.getBoundingClientRect(), n = all[i].kids.filter(foldOn).reduce((a, f) => a + (going.get(f.key) || 0), 0);
    return { n, top: Math.max(b.top, list.top), bottom: Math.min(b.bottom, list.bottom), h: b.height, x: b.left };
  }).filter((b) => b.bottom - b.top > 4);
  // as if all tiles were on screen: a ribbon keeps its thickness while the list scrolls
  const total = [...going.values()].reduce((a, n) => a + n, 0) || 1, gap = Math.min(3, 60 / (rows.length || 1)), room = Math.min(60, from.height - 40);
  for (const b of rows) b.w = b.n ? Math.min(Math.max(2, room * b.n / total), b.h - 8) : 1.5;
  let y = from.top + from.height / 2 - (rows.reduce((a, b) => a + b.w + gap, -gap)) / 2 - at.top;
  const x0 = from.right - at.left;
  svg.innerHTML = rows.map((b) => {
    const x1 = b.x - at.left, m = (x0 + x1) / 2, w = Math.min(b.w, b.bottom - b.top), e = (b.top + b.bottom) / 2 - at.top - w / 2, a = y;
    y += b.w + gap;
    return b.n ? `<path d="M${x0} ${a}C${m} ${a} ${m} ${e} ${x1} ${e}V${e + w}C${m} ${e + w} ${m} ${a + b.w} ${x0} ${a + b.w}Z"/>` : `<path class="off" d="M${x0} ${a}C${m} ${a} ${m} ${e} ${x1} ${e}"/>`;
  }).join('');
}
/** The tip is above its button, or below when it would leave the view. */
function foldTip() {
  const i = $('#dupFold .dinfo'), tip = $('#dupMainTip');
  tip.classList.toggle('below', i.getBoundingClientRect().top - tip.offsetHeight - 14 < $('#dupFold').getBoundingClientRect().top);
}


// ---- the main folder: the folders with duplicates and those above them, as the tree in Zdjęcia; the search narrows it
async function foldPickMain() {
  const byKey = new Map(), tops = [];
  for (const f of mainFolders(S.dupGroups, S.roots)) { // in path order: a folder comes after the one it is in
    const n = { ...f, kids: [] }, up = byKey.get(f.key.slice(0, Math.max(0, f.key.lastIndexOf('\\'))));
    byKey.set(f.key, n);
    if (up) up.kids.push(n); else tops.push(n);
  }
  const open = new Set(byKey.size <= 15 ? byKey.keys() : tops.map((n) => n.key));
  for (const k of byKey.keys()) if (FV.main && k !== FV.main.key && isUnder(FV.main.key, k)) open.add(k);
  let word = '';
  const hits = (n) => norm(n.name ??= foldLeaf(n)).includes(word) || n.kids.some(hits);
  const row = (n, more) => {
    const kids = word ? n.kids.filter(hits) : n.kids, shown = kids.length && (word || open.has(n.key));
    const lines = more.map((on, i) => `<i class="tr-line${on ? ' on' : ''}${i === more.length - 1 ? ' tee' : ''}"></i>`).join('');
    return `<div class="tr-row${FV.main?.key === n.key ? ' sel' : ''}${shown ? ' open' : ''}">${lines}`
      + (kids.length && !word ? `<button type="button" class="tr-arr" data-arr="${esc(n.key)}" aria-expanded="${!!shown}" title="${shown ? et('Zwiń folder') : et('Rozwiń folder')}"><b>${shown ? '−' : '+'}</b></button>` : `<span class="tr-arr${more.length ? ' end' : ''}"></span>`)
      + `<button type="button" class="tr-name" data-main="${esc(n.key)}" title="${esc(foldPath(n))}"><span>📁 ${esc(more.length ? foldLeaf(n) : foldPath(n))}</span><small>${esc(t('{0} w duplikatach', plikow(n.n)))}</small></button></div>`
      + (shown ? kids.map((k, i) => row(k, [...more, i < kids.length - 1])).join('') : '');
  };
  const d = dialog({
    title: t('Wybierz folder główny'),
    body: `<p class="muted">${esc(t('Zdjęcia w tym folderze i jego podfolderach zostaną.'))}</p><input type="search" id="dupMainQ" placeholder="${esc(t('Szukaj folderu'))}" aria-label="${esc(t('Szukaj folderu'))}" autocomplete="off" spellcheck="false"><div class="tree dtree" style="--tw:18px"></div>`,
    buttons: [{ label: t('Anuluj'), value: false }, ...(FV.main ? [{ label: t('Bez folderu głównego'), value: 'none' }] : [])],
    init: (body) => {
      const box = body.querySelector('.dtree');
      const draw = () => {
        const at = box.contains(document.activeElement) ? document.activeElement.dataset.arr : null, list = word ? tops.filter(hits) : tops;
        box.innerHTML = list.map((n) => row(n, [])).join('') || `<div class="dnone">${esc(t('Nie znaleziono folderu.'))}</div>`;
        if (at) [...box.querySelectorAll('[data-arr]')].find((b) => b.dataset.arr === at)?.focus({ preventScroll: true });
      };
      draw();
      box.querySelector('.sel')?.scrollIntoView({ block: 'center' });
      $('#dupMainQ').addEventListener('input', (e) => { word = norm(e.target.value.trim()); draw(); });
      box.addEventListener('click', (e) => {
        const a = e.target.closest('[data-arr]'), b = e.target.closest('[data-main]');
        if (a) { const k = a.dataset.arr; if (open.has(k)) open.delete(k); else open.add(k); draw(); }
        if (b) d.close(byKey.get(b.dataset.main).d);
      });
      $('#dupMainQ').focus({ preventScroll: true });
    },
  });
  const v = await d;
  if (!v) return;
  foldMain(v === 'none' ? null : v);
  if (S.view === 'dups' && S.dupMode === 'folders') renderDups();
}

/** "Szukaj duplikatów do tego folderu" in the folder tree: this view with the folder as the main one. */
function dupsForFolder(d) {
  foldMain(d);
  FV.only = null;
  setView('dups');
  $('#dupModeSeg [data-dupmode="folders"]').click(); // draws it, after counting the checksums when they are not known yet
}
