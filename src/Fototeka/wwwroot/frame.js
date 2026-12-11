'use strict';

// ---------------------------------------------------------------- window frame (app window has no Windows title bar)
// The header is the title bar: drag it to move the window, double-click to maximize. Only inside the app (WebView2).
const winHost = window.chrome && window.chrome.webview;
if (winHost) {
  document.body.classList.add('framed');
  $('#winBtns').hidden = false;
  $('#winEdges').hidden = false;
  const send = (m) => winHost.postMessage(m);
  // Dragging a tile (or the photo in the preview) out of the window gives Windows the original files, not the
  // thumbnail picture: the host starts a real file drag (copy only). A selected tile drags the whole selection.
  document.addEventListener('dragstart', (e) => {
    const el = e.target instanceof Element ? e.target : null;
    const tile = el && el.closest('.tile[data-id]');
    let ids = null;
    if (tile) { const id = +tile.dataset.id; ids = S.sel.has(id) ? [...S.sel] : [id]; }
    else if (el && el.id === 'lbImg' && LB.list[LB.i]) ids = [LB.list[LB.i].id];
    if (!ids) return;
    e.preventDefault();
    send('files:' + ids.join(','));
  });
  const isDragArea = (el) => !el.closest('button, input, select, textarea, a, label, form, .pop');
  const top = $('header.top');
  // start the native move only once the mouse really moves, so a plain click / double-click stays a click
  let press = null;
  top.addEventListener('mousedown', (e) => {
    press = e.button === 0 && isDragArea(e.target) ? { x: e.screenX, y: e.screenY } : null;
    if (press) e.preventDefault();
  });
  document.addEventListener('mousemove', (e) => {
    if (!press) return;
    if (!(e.buttons & 1)) { press = null; return; }
    if (Math.abs(e.screenX - press.x) + Math.abs(e.screenY - press.y) > 3) { press = null; send('drag'); }
  });
  top.addEventListener('mouseup', () => { press = null; });
  top.addEventListener('dblclick', (e) => { if (isDragArea(e.target)) send('max'); });
  $('#winBtns').addEventListener('click', (e) => {
    const b = e.target.closest('[data-win]');
    if (b) send(b.dataset.win);
  });
  $('#winEdges').addEventListener('mousedown', (e) => {
    const d = e.target.closest('[data-ht]');
    if (d && e.button === 0) { e.preventDefault(); send('resize:' + d.dataset.ht); }
  });
  // called by the host whenever the window is maximized / restored
  window.fotoWinState = (max) => {
    $('#winEdges').hidden = max;
    const b = $('#winMax');
    b.innerHTML = max ? '&#xE923;' : '&#xE922;';
    b.title = max ? t('Przywróć') : t('Maksymalizuj');
  };
}
