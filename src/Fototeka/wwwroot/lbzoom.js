'use strict';

// ---------------------------------------------------------------- zoom in the preview (lightbox.js)
// Ctrl + wheel (or a touchpad pinch) zooms at the cursor, dragging moves the zoomed photo, a double click switches
// between the whole photo and its full size (1 photo pixel = 1 screen pixel). Another photo starts whole again.
// The picture keeps its size (sizeLbImg) and only gets a transform: x / y move its centre from the middle of the stage.
const LZ = { k: 1, x: 0, y: 0, key: '', drag: null, timer: 0 };
const lbStage = $('.lb-stage');

const lbZoomKey = () => { const p = LB.list[LB.i]; return p ? p.id + '-' + p.mt : ''; };

/** Zoom at which one photo pixel takes one screen pixel (1 = the whole photo as shown at first). */
function lbZoomFull() {
  const p = LB.list[LB.i], shown = Math.max(lbImg.offsetWidth, lbImg.offsetHeight);
  const px = Math.max(p?.w || 0, p?.h || 0, lbImg.naturalWidth, lbImg.naturalHeight);
  return shown ? Math.max(1, px / (devicePixelRatio || 1) / shown) : 1;
}

function lbZoomApply() {
  // the photo's edge never comes inside the stage; a side that fits stays centred
  const mx = Math.max(0, (lbImg.offsetWidth * LZ.k - lbStage.clientWidth) / 2);
  const my = Math.max(0, (lbImg.offsetHeight * LZ.k - lbStage.clientHeight) / 2);
  LZ.x = Math.min(mx, Math.max(-mx, LZ.x));
  LZ.y = Math.min(my, Math.max(-my, LZ.y));
  const on = LZ.k > 1.001;
  lbImg.style.transform = on ? `translate(${LZ.x}px, ${LZ.y}px) scale(${LZ.k})` : '';
  lbImg.classList.toggle('zoomed', on);
  if (on) { clearTimeout(LZ.timer); LZ.timer = setTimeout(lbZoomDetail, 150); }
}

function lbZoomReset() {
  clearTimeout(LZ.timer);
  Object.assign(LZ, { k: 1, x: 0, y: 0, key: lbZoomKey(), drag: null });
  lbImg.style.transform = '';
  lbImg.classList.remove('zoomed', 'dragging');
}

/** Called by sizeLbImg right after it sized the picture: another photo starts whole; when a sharper version of
 * the same one came with another natural size, it keeps the size it has on the screen. */
function lbZoomSized(oldWidth) {
  if (LZ.key !== lbZoomKey()) { lbZoomReset(); return; }
  if (LZ.k <= 1 || !lbImg.offsetWidth) return;
  LZ.k = Math.max(1, LZ.k * (oldWidth || lbImg.offsetWidth) / lbImg.offsetWidth);
  lbZoomApply();
}

/** Zooms to k; the point of the photo under (clientX, clientY) stays where it is. */
function lbZoomTo(k, clientX, clientY) {
  // another photo is on its way (the previous one is still shown), or there is no photo: a video, a motion clip, an error
  if (lbImg.hidden || !lbImg.naturalWidth || LZ.key !== lbZoomKey()) return;
  k = Math.min(Math.max(4, 4 * lbZoomFull()), Math.max(1, k));
  const st = lbStage.getBoundingClientRect();
  const cx = clientX - st.left - st.width / 2, cy = clientY - st.top - st.height / 2;
  LZ.x = cx - (cx - LZ.x) * k / LZ.k;
  LZ.y = cy - (cy - LZ.y) * k / LZ.k;
  LZ.k = k;
  lbZoomApply();
}

// HEIC and TIFF are shown as a 2560 px preview. Zoomed in beyond its pixels, the full picture is loaded and takes its
// place; until then (and when it can't be made) the preview stays.
function lbZoomDetail() {
  const p = LB.list[LB.i], key = LZ.key;
  if (!p || p.v || lb.hidden || LZ.k <= 1 || !lbImg.src.includes('/api/view/')) return;
  const have = Math.max(lbImg.naturalWidth, lbImg.naturalHeight);
  if (Math.max(p.w || 0, p.h || 0) <= have * 1.05) return; // the preview has all the pixels
  if (Math.max(lbImg.offsetWidth, lbImg.offsetHeight) * LZ.k * (devicePixelRatio || 1) <= have * 1.05) return;
  const url = fullUrl(p);
  if (LB.loads.some((x) => x.src.endsWith(url) && !x.dataset.dropped)) return; // on its way
  const full = lbLoad(url); // dropped like the other loads when another photo is opened
  full.onload = async () => {
    try { await full.decode(); } catch { return; }
    if (lb.hidden || LZ.key !== key || lbZoomKey() !== key) return;
    sizeLbImg(full);
    lbImg.src = full.src;
  };
}

lbImg.addEventListener('dblclick', (e) => {
  if (performance.now() - LB.openedAt < 500) return; // the second click of a double click on the tile
  if (LZ.k > 1.001) lbZoomReset();
  else { const f = lbZoomFull(); lbZoomTo(f > 1.05 ? f : 2, e.clientX, e.clientY); } // a small photo is at full size already
});
// dragging a whole photo still takes its file to another program (frame.js); a zoomed one is moved
lbImg.addEventListener('dragstart', (e) => { if (LZ.k > 1) { e.preventDefault(); e.stopPropagation(); } });
lbImg.addEventListener('pointerdown', (e) => {
  if (e.button !== 0 || LZ.k <= 1) return;
  LZ.drag = { x: e.clientX - LZ.x, y: e.clientY - LZ.y };
  lbImg.setPointerCapture(e.pointerId);
  lbImg.classList.add('dragging');
});
lbImg.addEventListener('pointermove', (e) => {
  if (!LZ.drag) return;
  LZ.x = e.clientX - LZ.drag.x;
  LZ.y = e.clientY - LZ.drag.y;
  lbZoomApply();
});
for (const ev of ['pointerup', 'pointercancel', 'lostpointercapture']) lbImg.addEventListener(ev, () => { LZ.drag = null; lbImg.classList.remove('dragging'); });
