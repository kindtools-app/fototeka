'use strict';
// Context menu of a tile (right click), in the grid and in Duplikaty; on a selected tile it acts on the whole selection.

// ---------------------------------------------------------------- context menu (right click on a tile)
const ctxMenu = $('#ctx');
let CTX = null;

function openCtx(e, list, i) {
  e.preventDefault();
  const p = list[i];
  if (!p) return;
  // right click on a selected tile acts on the whole selection (like Explorer)
  const multi = list === S.list && S.sel.has(p.id) && S.sel.size > 1;
  const items = multi ? selectedItems() : [p];
  const allFav = items.every((x) => x.f);
  const allShot = items.every((x) => x.ss);
  const allOther = items.every((x) => x.o);
  const n = multi ? ` (${items.length})` : '';
  CTX = { list, i, p, items, allFav, allShot, allOther };
  const entries = [
    { act: 'open', ic: p.v ? '▶' : '🔍', label: p.v ? t('Odtwórz') : t('Otwórz podgląd') },
    { act: 'reveal', ic: '📂', label: t('Pokaż w folderze') },
    { act: 'default', ic: '↗', label: p.v ? t('Otwórz w domyślnym odtwarzaczu') : t('Otwórz w domyślnym programie') },
    { act: 'fav', ic: allFav ? '♡' : '♥', label: (allFav ? t('Usuń z ulubionych') : t('Dodaj do ulubionych')) + n },
    { act: 'shot', ic: '▭', label: (allShot ? t('To jest zdjęcie, nie zrzut ekranu') : t('Oznacz jako zrzut ekranu / obrazek')) + n },
    { act: 'other', ic: '🗂', label: (allOther ? t('Usuń z kategorii „Inne”') : t('Przenieś do kategorii „Inne”')) + n },
    { act: 'copy', ic: '📋', label: (items.length > 1 ? t('Kopiuj ścieżki') : t('Kopiuj ścieżkę')) + n },
    null,
    { act: 'trash', ic: '🗑', label: t('Usuń do Kosza') + n, danger: true, k: 'Del' },
  ];
  ctxMenu.innerHTML = `<div class="ctx-h">${esc(multi ? t('Zaznaczone: {0}', plikow(items.length)) : p.n)}</div>`
    + entries.map((x) => (x
      ? `<button role="menuitem" data-ctx="${x.act}"${x.danger ? ' class="danger"' : ''}><span class="ic">${x.ic}</span>${esc(x.label)}${x.k ? `<span class="k">${x.k}</span>` : ''}</button>`
      : '<hr>')).join('');
  ctxMenu.hidden = false;
  // keep the menu inside the window
  const w = ctxMenu.offsetWidth, h = ctxMenu.offsetHeight;
  ctxMenu.style.left = Math.max(4, Math.min(e.clientX, innerWidth - w - 4)) + 'px';
  ctxMenu.style.top = Math.max(4, Math.min(e.clientY, innerHeight - h - 4)) + 'px';
  ctxMenu.querySelector('button').focus({ preventScroll: true });
}
function closeCtx() { ctxMenu.hidden = true; CTX = null; }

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
  const { list, i, p, items, allFav, allShot, allOther } = CTX;
  closeCtx();
  switch (b.dataset.ctx) {
    case 'open': openItem(list, i); break;
    case 'reveal': reveal(p); break;
    case 'default': openDefault(p); break;
    case 'fav': setFav(items, !allFav); break;
    case 'shot': setShot(items, !allShot); break;
    case 'other': setOther(items, !allOther); break;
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
document.addEventListener('mousedown', (e) => { if (!ctxMenu.hidden && !ctxMenu.contains(e.target)) closeCtx(); }, true);
window.addEventListener('resize', closeCtx);
window.addEventListener('blur', closeCtx);
$('#photoScroll').addEventListener('scroll', closeCtx, { passive: true });
$('#dupScroll').addEventListener('scroll', closeCtx, { passive: true });

$('#photoGrid').addEventListener('contextmenu', (e) => {
  const el = e.target.closest('.tile');
  if (el) openCtx(e, S.list, +el.dataset.i);
});
$('#dupList').addEventListener('contextmenu', (e) => {
  const el = e.target.closest('.tile');
  if (el) openCtx(e, S.dupGroups[+el.dataset.g], +el.dataset.i);
});

