'use strict';
// Context menu of a tile (right click), in the grid and in Duplikaty; on a selected tile it acts on the whole selection.
// The same frame serves the "⋯" of an album (picked.js).

// ---------------------------------------------------------------- context menu (right click on a tile)
const ctxMenu = $('#ctx');
let CTX = null;
let ctxOver = null; // the button the menu belongs to: a second click on it only closes the menu

// entries that the menu of a photo and "Więcej" of the preview (lightbox.js) share; what Personalizacja hides is not there either
const partHidden = (id) => document.body.classList.contains('hide-' + id);
const ctxReveal = () => ({ act: 'reveal', ic: '📂', label: t('Pokaż w folderze') });
const ctxDefault = (p) => ({ act: 'default', ic: '↗', label: p.v ? t('Otwórz w domyślnym odtwarzaczu') : t('Otwórz w domyślnym programie') });
const ctxMap = (p) => (p.la != null && !partHidden('tabmap') ? [{ act: 'map', ic: '📍', label: t('Pokaż na mapie') }] : []);
const ctxAlbum = () => (partHidden('albums') ? [] : [{ act: 'album', ic: '＋', label: t('Dodaj do albumu…') }]);

function openCtx(e, list, i) {
  e.preventDefault();
  const p = list[i];
  if (!p) return;
  // right click on a selected tile acts on the whole selection (like Explorer)
  const multi = list === S.list && S.sel.has(p.id) && S.sel.size > 1;
  const items = multi ? selectedItems() : [p];
  const allFav = items.every((x) => x.f);
  const allShot = items.every((x) => kindOf(x) === 'shot');
  const allOther = items.every((x) => x.o);
  CTX = { list, i, p, items, allFav, allShot, allOther };
  const one = [ // what works on one file only
    { act: 'open', ic: p.v ? '▶' : '🔍', label: p.v ? t('Odtwórz') : t('Otwórz podgląd') },
    ctxReveal(), ctxDefault(p), ...ctxMap(p),
    null,
  ];
  const entries = [
    ...(multi ? [] : one),
    { act: 'fav', ic: allFav ? '♡' : '♥', label: allFav ? t('Usuń z ulubionych') : t('Dodaj do ulubionych') },
    ...ctxAlbum(),
    { act: 'to', ic: '📁', label: t('Kopiuj / przenieś…') },
    { act: 'shot', ic: '▭', label: !allShot ? t('Oznacz jako zrzut ekranu') : allVideo(items) ? t('Oznacz jako film') : t('Oznacz jako zdjęcie') },
    { act: 'other', ic: '🗂', label: allOther ? t('Usuń oznaczenie Inne') : t('Oznacz jako Inne') },
    { act: 'copy', ic: '📋', label: items.length > 1 ? t('Kopiuj ścieżki') : t('Kopiuj ścieżkę') },
    null,
    // the head says how many files; here once more, against a mistake
    { act: 'trash', ic: '🗑', label: t('Usuń do Kosza') + (multi ? ` (${nf.format(items.length)})` : ''), danger: true, k: 'Del' },
  ];
  ctxShow(multi ? t('Zaznaczone: {0}', plikow(items.length)) + (items.away ? ', ' + t('w tym {0} poza widokiem', nf.format(items.away)) : '') : p.n, entries, e.clientX, e.clientY);
}
/** The menu itself; entries: null = a line. CTX says what a click does. over: the button it belongs to: it opens under it, or
 * above when there is no room below (always so at the bottom bar). */
function ctxShow(head, entries, x, y, over = null) {
  ctxMenu.innerHTML = (head && `<div class="ctx-h">${esc(head)}</div>`)
    + entries.map((it) => (it
      ? `<button role="menuitem${it.on == null ? '' : `radio" aria-checked="${it.on}`}" data-ctx="${it.act}"${it.danger ? ' class="danger"' : ''}${it.tip ? ` title="${esc(it.tip)}"` : ''}>${it.sub ? `<span><b>${esc(it.label)}</b><small>${esc(it.sub)}</small></span>` : `<span class="ic">${it.ic}</span>${esc(it.label)}`}${it.k ? `<span class="k">${it.k}</span>` : ''}</button>`
      : '<hr>')).join('');
  ctxMenu.hidden = false;
  ctxOver = over;
  // keep the menu inside the window
  const w = ctxMenu.offsetWidth, h = ctxMenu.offsetHeight;
  const r = over && over.getBoundingClientRect();
  if (r) { x = r.left; y = r.bottom + 6 + h <= innerHeight - 4 ? r.bottom + 6 : r.top - 6 - h; }
  ctxMenu.style.left = Math.max(4, Math.min(x, innerWidth - w - 4)) + 'px';
  ctxMenu.style.top = Math.max(4, Math.min(y, innerHeight - h - 4)) + 'px';
  (ctxMenu.querySelector('[aria-checked=true]') || ctxMenu.querySelector('button')).focus({ preventScroll: true });
}
/** A small menu of a button; a second click on the button closes it. run(act, x, y) = what a click does (x, y: where the menu was). */
function barMenu(btn, entries, run) {
  if (ctxOver === btn) { closeCtx(); return; }
  ctxShow('', entries, 0, 0, btn);
  CTX = { run };
}
function closeCtx() {
  if (ctxOver && ctxMenu.contains(document.activeElement)) ctxOver.focus({ preventScroll: true });
  ctxMenu.hidden = true;
  CTX = ctxOver = null;
}

// The app puts the paths on the Windows clipboard; the browser clipboard is only a fallback (plain browser, no app window).
async function copyPaths(items) {
  let ok = false;
  try {
    const r = await post('/api/copypaths', { ids: items.map((p) => p.id) });
    ok = r.ok || await copyText(r.text);
  } catch (err) { showError(err); return; }
  toast(!ok ? t('Nie udało się skopiować do schowka') : items.length > 1 ? t('Skopiowano ścieżki: {0}', items.length) : t('Skopiowano ścieżkę'));
}
async function copyText(text) {
  try { await navigator.clipboard.writeText(text); return true; } catch { /* fallback below */ }
  const ta = document.createElement('textarea');
  ta.value = text;
  document.body.appendChild(ta);
  ta.select();
  const ok = document.execCommand('copy');
  ta.remove();
  return ok;
}

ctxMenu.addEventListener('click', async (e) => {
  const b = e.target.closest('[data-ctx]');
  if (!b || !CTX) return;
  const { list, i, p, items, allFav, allShot, allOther, run } = CTX;
  const at = ctxMenu.getBoundingClientRect(); // the next menu opens where this one was
  closeCtx();
  if (run) { run(b.dataset.ctx, at.left, at.top); return; } // the menu of a button
  switch (b.dataset.ctx) {
    case 'open': openItem(list, i); break;
    case 'reveal': reveal(p); break;
    case 'default': openDefault(p); break;
    case 'map': showOnMap(p); break;
    case 'fav': setFav(items, !allFav); break;
    case 'album': addPopAt(items, at.left, at.top); break;
    case 'to':
      ctxShow('', COPY_MOVE, at.left, at.top);
      CTX = { run: (act) => copyMove(act, items) };
      break;
    case 'shot': markAs(items, allShot ? 'plain' : 'shot'); break;
    case 'other': markAs(items, allOther ? 'notother' : 'other'); break;
    case 'copy': copyPaths(items); break;
    case 'trash': trashItems(items); break;
  }
});
ctxMenu.addEventListener('contextmenu', (e) => e.preventDefault());
ctxMenu.addEventListener('keydown', (e) => {
  const btns = [...ctxMenu.querySelectorAll('button')];
  const k = btns.indexOf(document.activeElement);
  if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
    e.preventDefault();
    btns[(k + (e.key === 'ArrowDown' ? 1 : btns.length - 1)) % btns.length].focus();
  }
});
document.addEventListener('mousedown', (e) => { if (!ctxMenu.hidden && !ctxMenu.contains(e.target) && !ctxOver?.contains(e.target)) closeCtx(); }, true);
window.addEventListener('resize', closeCtx);
window.addEventListener('blur', closeCtx);
$('#photoScroll').addEventListener('scroll', closeCtx, { passive: true });
$('#dupScroll').addEventListener('scroll', closeCtx, { passive: true });
$('#mapSideGrid').addEventListener('scroll', closeCtx, { passive: true });

$('#photoGrid').addEventListener('contextmenu', (e) => {
  const el = e.target.closest('.tile');
  if (el) openCtx(e, S.list, +el.dataset.i);
});
$('#dupList').addEventListener('contextmenu', (e) => {
  const el = e.target.closest('.tile');
  if (el) openCtx(e, S.dupGroups[+el.dataset.g], +el.dataset.i);
});
$('#mapSideGrid').addEventListener('contextmenu', (e) => {
  const el = e.target.closest('.mt');
  if (el) openCtx(e, e.currentTarget._list, +el.dataset.i);
});

