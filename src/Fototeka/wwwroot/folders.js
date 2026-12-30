'use strict';

// ---------------------------------------------------------------- folder browser
// Shows the photos inside a folder (and how many there are with subfolders) before it is added.
const FB = { path: null, list: null, sel: new Map(), cache: new Map(), counts: new Map(), capped: new Map(), shown: null, hoverTimer: 0, countCtl: null };
const fbKey = (p) => p.toLowerCase().replace(/[\\/]+$/, '');
const fbAdded = (p) => S.roots.some((r) => fbKey(r) === fbKey(p));
const fthumb = (path) => `${IMG}/api/fthumb?path=${encodeURIComponent(path)}&${KEYQ}`;
// the same for every row: worked out once
const FB_TEXT = { check: esc(t('Zaznacz do dodania')), added: esc(t('dodany')), cnt: esc(t('Zdjęcia i filmy bezpośrednio w tym folderze')) };
const FB_ICONS = { pictures: '🖼', videos: '🎬', desktop: '🖥', downloads: '⬇', cloud: '☁', home: '🏠', drive: '💽', usb: '🔌' };

async function fbLoad(path) {
  const k = path ? fbKey(path) : '';
  if (FB.cache.has(k)) return FB.cache.get(k);
  const l = await api('/api/browse' + (path ? '?path=' + encodeURIComponent(path) : ''));
  FB.cache.set(k, l);
  return l;
}

function openFolderBrowser() {
  FB.sel.clear();
  FB.cache.clear();
  let start = null;
  try { start = localStorage.getItem('fbPath'); } catch { /* storage unavailable */ }
  $('#folderInput').value = '';
  if ($('#fb').hidden) focusKeep('#fb');
  $('#fb').hidden = false;
  fbGo(start).catch(() => fbGo(null));
}
function closeFolderBrowser() {
  $('#fb').hidden = true;
  focusBack('#fb');
  if (FB.countCtl) FB.countCtl.abort();
}

let fbNav = 0;
async function fbGo(path) {
  const nav = ++fbNav;
  let list;
  try { list = await fbLoad(path); } catch (err) { if (path) throw err; showError(err); return; }
  if (nav !== fbNav) return; // a later click already navigated elsewhere (slow folder answered late)
  FB.path = list.path;
  FB.list = list;
  try { if (list.path) localStorage.setItem('fbPath', list.path); else localStorage.removeItem('fbPath'); } catch { /* ignore */ }
  fbRenderCrumbs();
  fbRenderDirs();
  fbShow(list);
  fbRenderFoot();
  $('#fbDirs').scrollTop = 0;
}

// [label, path] of every level: C:\Users\x -> C: (C:\), Users (C:\Users), x (C:\Users\x);
// network paths start with the share: \\server\share\x -> \\server\share, x (\\server\share\x)
function fbCrumbParts(path) {
  const p = path.replace(/\//g, '\\').replace(/\\+$/, '');
  const unc = /^\\\\[^\\]+(\\[^\\]+)?/.exec(p);
  const root = unc ? unc[0] : p.split('\\')[0];
  const parts = [[root, unc ? root : root + '\\']];
  let acc = root;
  for (const s of p.slice(root.length).split('\\').filter(Boolean)) { acc += '\\' + s; parts.push([s, acc]); }
  return parts;
}

function fbRenderCrumbs() {
  const parts = FB.path ? fbCrumbParts(FB.path) : [];
  $('#fbCrumbs').innerHTML = `<button data-p="">${esc(t('Ten komputer'))}</button>`
    + parts.map(([n, p]) => `<span class="sep">›</span><button data-p="${esc(p)}">${esc(n)}</button>`).join('');
  $('#fbUp').disabled = !FB.path;
}

function fbCount(n, more) { return n ? (more ? nf.format(n) + '+' : nf.format(n)) : ''; }

function fbRenderDirs() {
  const l = FB.list;
  const rows = l.path
    ? l.dirs.map((d) => ({ name: d.name, path: d.path, ic: '📁', cnt: d.media, more: d.more, sub: d.sub }))
    : l.places.map((p) => ({ name: p.name, path: p.path, ic: FB_ICONS[p.kind] || '📁', cnt: 0, more: false, sub: true }));
  $('#fbDirs').innerHTML = rows.length
    ? rows.map((r) => {
      const added = fbAdded(r.path);
      return `<div class="fb-row" data-p="${esc(r.path)}" title="${esc(r.path)}">`
        + `<input type="checkbox" ${FB.sel.has(fbKey(r.path)) || added ? 'checked' : ''} ${added ? 'disabled' : ''} title="${FB_TEXT.check}">`
        + `<span class="ic">${r.ic}</span><span class="nm">${esc(r.name)}</span>`
        + (added ? `<span class="added">✓ ${FB_TEXT.added}</span>` : '')
        + (r.cnt ? `<span class="cnt has" title="${FB_TEXT.cnt}">${fbCount(r.cnt, r.more)}</span>` : '')
        + (r.sub ? '<span class="go">›</span>' : '')
        + '</div>';
    }).join('')
    : `<div class="fb-row empty-row">${esc(t('Brak podfolderów'))}</div>`;
}

// Preview pane: the current folder, or the folder under the mouse in the list.
function fbShow(l) {
  FB.shown = l;
  const info = $('#fbInfo'), grid = $('#fbGrid');
  if (!l.path) {
    info.innerHTML = esc(t('Wybierz miejsce po lewej. Kliknięcie otwiera folder, a pole wyboru zaznacza go do dodania.'));
    grid.innerHTML = `<div class="note">${esc(t('Po najechaniu na folder zobaczysz tutaj jego zdjęcia.'))}</div>`;
    return;
  }
  const here = l.fileCount
    ? t('bezpośrednio w folderze: {0} {1} ze zdjęciami lub filmami', `<b>${nf.format(l.fileCount)}</b>`, plural(l.fileCount, 'plik', 'pliki', 'plików'))
    : esc(t('bezpośrednio w folderze nie ma zdjęć ani filmów'));
  info.innerHTML = `<b>${esc(l.name || l.path)}</b>${l.path === FB.path ? '' : ` <span>(${esc(t('podgląd'))})</span>`}<br>${here}<br>`
    + (l.album ? `<div class="fb-album">${esc(albumNote())}</div>` : `<span id="fbDeep">${esc(t('Razem z podfolderami: liczę…'))}</span>`);
  grid.innerHTML = l.files.length
    ? l.files.map((f) => `<div class="ft${f.video ? ' video' : ''}" title="${esc(f.name)}"><img loading="lazy" decoding="async" src="${fthumb(f.path)}" alt=""></div>`).join('')
      + (l.filesMore ? `<div class="note">…${esc(t('i {0} więcej', nf.format(l.fileCount - l.files.length)))}</div>` : '')
    : `<div class="note">${esc(l.dirs.length ? t('Zdjęcia są w podfolderach. Otwórz któryś po lewej albo najedź na niego.') : t('Pusty folder.'))}</div>`;
  if (!l.album) fbDeepCount(l.path);
}

async function fbDeepCount(path) {
  const k = fbKey(path);
  const show = (c) => {
    const el = $('#fbDeep');
    if (!el || !FB.shown || fbKey(FB.shown.path || '') !== k) return;
    const parts = [];
    if (c.photos || !c.videos) parts.push(zdjec(c.photos));
    if (c.videos) parts.push(filmow(c.videos));
    el.innerHTML = t('Razem z podfolderami: {0} w {1} {2}', `<b>${parts.join(', ')}</b>${c.capped ? '+' : ''}`, nf.format(c.folders), plural(c.folders, 'folderze', 'folderach', 'folderach'));
  };
  if (FB.counts.has(k)) { show(FB.counts.get(k)); fbRenderFoot(); return; }
  if (FB.countCtl) FB.countCtl.abort();
  const ctl = new AbortController();
  FB.countCtl = ctl;
  try {
    const c = await api('/api/browse/count?path=' + encodeURIComponent(path), { signal: ctl.signal });
    if (c.capped) FB.capped.set(k, c); else FB.counts.set(k, c);
    show(c);
    fbRenderFoot();
  } catch { /* aborted or no access */ }
}

// One button that says what it adds: the ticked folders, or (nothing ticked) the open one, by name and with everything in it.
// There used to be two, and "this folder" added the whole Desktop when a folder on it was meant.
function fbRenderFoot() {
  const n = FB.sel.size, open = FB.path && !n;
  const names = [...FB.sel.values()].map(lastSeg);
  $('#fbSel').innerHTML = n ? t('Zaznaczone: {0}', `<b>${n}</b>`) + ` — ${esc(names.join(', '))}`
    : esc(FB.path ? t('Żeby dodać tylko wybrane foldery, zaznacz je na liście.') : t('Zaznacz foldery na liście albo otwórz któryś.'));
  $('#fbSel').title = n ? [...FB.sel.values()].join('\n') : $('#fbSel').textContent;
  const b = $('#fbAdd'), added = open && fbAdded(FB.path);
  b.disabled = !n && !FB.path || added;
  const k = FB.path && fbKey(FB.path), c = open && (FB.counts.get(k) || FB.capped.get(k)), name = open && (FB.list.name || FB.path);
  b.textContent = !open ? (n ? `${t('Dodaj zaznaczone')} (${n})` : t('Dodaj zaznaczone'))
    : added ? t('Ten folder już jest dodany')
      : c && !FB.list.album ? t('Dodaj cały „{0}” ({1})', name, plikow(c.photos + c.videos) + (c.capped ? '+' : '')) : t('Dodaj cały „{0}”', name);
  b.title = open ? `${FB.path}\n${t('(razem z podfolderami)')}` : '';
}

async function fbAdd(paths) {
  paths = paths.filter((p) => !fbAdded(p));
  if (!paths.length) return;
  if (await setRoots([...S.roots, ...paths])) {
    closeFolderBrowser();
    const mine = new Set(paths.map(fbKey));
    toast(paths.length === 1 ? t('Dodano folder: {0}', paths[0]) : t('Dodano {0} {1}', paths.length, plural(paths.length, 'folder', 'foldery', 'folderów')),
      { label: t('Cofnij'), run: () => setRoots(S.roots.filter((r) => !mine.has(fbKey(r)))) });
  }
}

$('#fbDirs').addEventListener('click', (e) => {
  const row = e.target.closest('.fb-row[data-p]');
  if (!row) return;
  const p = row.dataset.p;
  if (e.target.matches('input[type=checkbox]')) {
    if (e.target.checked) FB.sel.set(fbKey(p), p); else FB.sel.delete(fbKey(p));
    fbRenderFoot();
    return;
  }
  fbGo(p).catch(showError);
});
$('#fbDirs').addEventListener('mouseover', (e) => {
  const row = e.target.closest('.fb-row[data-p]');
  if (!row || !FB.path) return; // start page: places are opened, not previewed
  clearTimeout(FB.hoverTimer);
  FB.hoverTimer = setTimeout(async () => {
    try {
      const l = await fbLoad(row.dataset.p);
      if (row.matches(':hover')) fbShow(l);
    } catch { /* no access */ }
  }, 220);
});
$('#fbDirs').addEventListener('mouseleave', () => {
  clearTimeout(FB.hoverTimer);
  if (FB.list && FB.shown !== FB.list) fbShow(FB.list);
});
$('#fbCrumbs').addEventListener('click', (e) => {
  const b = e.target.closest('button[data-p]');
  if (b) fbGo(b.dataset.p || null).catch(showError);
});
$('#fbUp').addEventListener('click', () => { if (FB.path) fbGo(FB.list.parent || null).catch(showError); });
$('#fbClose').addEventListener('click', closeFolderBrowser);
$('#fb').addEventListener('mousedown', (e) => { if (e.target.id === 'fb') closeFolderBrowser(); });
$('#fbAdd').addEventListener('click', () => fbAdd(FB.sel.size ? [...FB.sel.values()] : FB.path ? [FB.path] : []));
// a path pasted at the top (it used to be in Settings)
$('#folderForm').addEventListener('submit', (e) => {
  e.preventDefault();
  const p = $('#folderInput').value.trim().replace(/^"|"$/g, '');
  if (!p) return;
  if (fbAdded(p)) toast(t('Ten folder już jest dodany')); else fbAdd([p]);
});
$('#fbSys').addEventListener('click', async () => {
  try {
    const r = await post('/api/pick');
    if (r.paths && r.paths.length) fbAdd(r.paths);
  } catch (err) { showError(err); }
});

// keys while the browser is open: Esc closes, Backspace goes up; nothing reaches the photo view behind it
window.addEventListener('keydown', (e) => {
  if ($('#fb').hidden || !$('#modal').hidden) return;
  const typing = e.target instanceof Element && e.target.matches('input[type=text], textarea');
  if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); closeFolderBrowser(); }
  else if (e.key === 'Backspace' && !typing) { e.preventDefault(); e.stopPropagation(); $('#fbUp').click(); }
  else if (!typing) e.stopPropagation();
}, true);
