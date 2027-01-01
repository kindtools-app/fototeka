'use strict';

// ---------------------------------------------------------------- lightbox
const LB = { list: [], i: 0, motion: false };
const lb = $('#lb'), lbImg = $('#lbImg'), lbVideo = $('#lbVideo');

function openLightbox(list, i) {
  LB.list = list;
  LB.i = i;
  LB.openedAt = performance.now();
  lb.hidden = false;
  lbNavTitles();
  showLb();
}
/** The arrows follow the order of the list (the grid). When that is an order of dates, their tips say where each one
 * leads: with the newest first, "previous" is a newer photo. Other lists (AI results) keep "previous" / "next". */
function lbNavTitles() {
  const l = LB.list;
  let up = false, down = false; // dates growing / falling along the list
  for (let k = 1; k < l.length && !(up && down); k++) { if (l[k].t > l[k - 1].t) up = true; else if (l[k].t < l[k - 1].t) down = true; }
  $('#lbPrev').title = up === down ? t('Poprzednie (←)') : down ? t('Nowsze (←)') : t('Starsze (←)');
  $('#lbNext').title = up === down ? t('Następne (→)') : down ? t('Starsze (→)') : t('Nowsze (→)');
}
function stopVideo() {
  vlcStop();
  lbVideo.pause();
  lbVideo.removeAttribute('src');
  lbVideo.load();
  if (LB.muteBefore != null) { lbVideo.muted = LB.muteBefore; LB.muteBefore = null; }
}
/** The browser's player: a slow-motion video starts muted (its sound is stretched), the next one sounds as before. */
async function playInPage(p) {
  const slow = await api(`/api/slowmo/${p.id}`).catch(() => false);
  if (lb.hidden || LB.list[LB.i]?.id !== p.id) return; // moved on meanwhile
  if (slow && LB.muteBefore == null) { LB.muteBefore = lbVideo.muted; lbVideo.muted = true; }
  lbVideo.src = viewUrl(p);
  lbVideo.play().catch(() => {});
}

// ---- built-in VLC player (videos in the app window, including HEVC). The host (EmbeddedPlayer.cs) draws
// the picture in a native window over #lbVlcPic; this page sends it commands and shows the controls.
const vlcHost = window.chrome && window.chrome.webview;
// pic: the element the native picture is laid over (null = the preview's #lbVlcPic); onState: the slideshow's
// listener for the host's reports while it plays a video (null in the preview); hold: the native picture stays hidden
// (the slideshow shows it only from the first frame, until then its thumbnail stands there); veil: the preview waits
// for the first frame the same way (an empty native window showed as a grey board)
const VLC = { on: false, token: 0, len: 0, seeking: false, hiddenByModal: false, volDrag: false, volHold: 0, pic: null, onState: null, hold: false, veil: false };
const vlcSend = (m) => vlcHost && vlcHost.postMessage('vlc:' + m);

function vlcRect() {
  if (!VLC.on) return;
  const r = (VLC.pic || $('#lbVlcPic')).getBoundingClientRect();
  if (VLC.hiddenByModal || VLC.hold) { vlcSend('hide'); return; }
  vlcSend(`rect:${r.left.toFixed(1)},${r.top.toFixed(1)},${r.width.toFixed(1)},${r.height.toFixed(1)}`);
  // the native picture lies over the page: a menu or the list of albums would be under it, so it gets a hole of their shape
  const over = ['#ctx', '#addPop'].map($).find((el) => {
    const m = !el.hidden && el.getBoundingClientRect();
    return m && m.width && m.left < r.right && m.right > r.left && m.top < r.bottom && m.bottom > r.top;
  });
  const m = over && over.getBoundingClientRect();
  vlcSend('hole:' + (m ? [m.left - r.left, m.top - r.top, m.width, m.height, parseFloat(getComputedStyle(over).borderTopLeftRadius) || 0].map((n) => n.toFixed(1)).join() : ''));
}
// pic / onState: the slideshow plays a video over its own element and gets the reports (the preview's controls stay hidden)
function vlcPlay(p, pic = null, onState = null, hold = false) {
  VLC.on = true;
  VLC.hold = hold;
  VLC.token++;
  VLC.len = (p.du || 0) * 1000;
  VLC.pic = pic;
  VLC.onState = onState;
  $('#lbVlc').hidden = !!pic;
  vlcUi({ t: 0, len: VLC.len, playing: true });
  vlcSend(`play:${p.id}:${VLC.token}`);
  requestAnimationFrame(vlcRect);
  VLC.veil = !pic;
  if (pic) return; // the slideshow has its own thumbnail and decides itself when to show the video
  // The native window is in its place from the start, only transparent: hidden, it had another size and VLC fitted
  // the picture to it only once shown (a flash). When it can't be transparent, it stays hidden after all.
  if (window.fotoVlcLayered === false) VLC.hold = true;
  else vlcSend('alpha:0');
  $('#lbVlcPic').style.backgroundImage = `url("${thumbUrl(p)}")`;
  const token = VLC.token;
  setTimeout(() => { if (VLC.token === token) vlcFirstFrame(); }, 2500); // no report of the first frame: show it anyway
}
/** The preview: the video's first frame is there, its picture takes the place of the thumbnail. */
function vlcFirstFrame() {
  if (!VLC.on || !VLC.veil) return;
  VLC.veil = false;
  if (VLC.hold) { VLC.hold = false; vlcRect(); }
  else vlcSend('fade:255:120');
}
function vlcStop() {
  if (!VLC.on) return;
  VLC.on = false;
  VLC.pic = null;
  VLC.onState = null;
  VLC.hold = VLC.veil = false;
  $('#lbVlc').hidden = true;
  $('#lbVlcPic').style.backgroundImage = '';
  vlcSend('stop');
}
function vlcUi(s) {
  if (s.len) VLC.len = s.len;
  $('#vcPlay').textContent = s.playing ? '⏸' : '▶';
  $('#vcLen').textContent = fmtDur(VLC.len / 1000) || '0:00';
  if (!VLC.seeking) {
    $('#vcTime').textContent = fmtDur((s.t || 0) / 1000) || '0:00';
    $('#vcSeek').value = VLC.len ? Math.round(1000 * (s.t || 0) / VLC.len) : 0;
  }
}
function vlcVolReport(s) {
  // The volume the user set wins: libvlc reports a new volume only some time after it was set (and while paused it
  // keeps reporting the old one), so taking every report made the slider jump back after a click or during a drag.
  // Reports are taken only while the user is not touching the slider and some time after the last change.
  // -1 = no audio output yet (between videos): nothing to show.
  if (s.vol != null && s.vol >= 0 && !VLC.volDrag && performance.now() > VLC.volHold) vlcVolUi(s.vol, s.mute);
}
// Muted: the slider shows 0 and the level is remembered; un-muting puts the dot back where it was.
function vlcVolUi(vol, mute) {
  VLC.vol = +vol;
  VLC.mute = !!mute;
  $('#vcVol').value = mute ? 0 : vol;
  $('#vcMute').textContent = mute || !+vol ? '🔇' : '🔊';
}
// state from the host: {token, t, len, playing, ended, vol, mute} or {error, init}
window.fotoVlc = (s) => {
  if (VLC.on && !s.error && s.token === VLC.token) vlcVolReport(s); // also in the slideshow: ↑ ↓ start from it
  if (VLC.onState && VLC.on && (s.error || s.token === VLC.token)) { VLC.onState(s); return; }
  if (s.error) {
    if (s.init) S.vlcEmbed = false;           // VLC cannot be loaded: from now on use the browser player
    if (!VLC.on) return;
    vlcStop();
    if (!lbVideo.hidden || LB.list[LB.i]?.v) showLbError(true);
    return;
  }
  if (VLC.on && s.token === VLC.token) { vlcUi(s); if (s.t > 0) vlcFirstFrame(); }
};
new ResizeObserver(vlcRect).observe($('#lbVlcPic'));
window.addEventListener('resize', vlcRect);
// the native picture would cover dialogs (e.g. "move to trash?"): hide it while one is open
new MutationObserver(() => {
  VLC.hiddenByModal = !$('#modal').hidden;
  vlcRect();
}).observe($('#modal'), { attributes: true, attributeFilter: ['hidden'] });
for (const s of ['#ctx', '#addPop']) {
  new MutationObserver(vlcRect).observe($(s), { attributes: true, attributeFilter: ['hidden', 'style'] });
  new ResizeObserver(vlcRect).observe($(s)); // the list of albums grows and shrinks
}

$('#vcPlay').addEventListener('click', () => vlcSend('toggle'));
$('#vcMute').addEventListener('click', () => {
  // show the change at once (the host's report of the new mute state comes later)
  VLC.volHold = performance.now() + 1500;
  vlcVolUi(VLC.vol ?? +$('#vcVol').value, !VLC.mute);
  vlcSend('mute');
});
// the host un-mutes on a volume change: show that at once instead of waiting for its report
function vlcSetVol(vol) {
  VLC.volHold = performance.now() + 1500;
  vlcVolUi(vol, false);
  vlcSend('vol:' + vol);
}
$('#vcVol').addEventListener('input', (e) => vlcSetVol(e.target.value));

// ---- ↑ ↓: the volume of the video being played, in the preview (VLC or the browser's player) and in the slideshow
const VOL_STEP = 5;
/** The next level (0–100): on multiples of the step. Muted: ↑ gives the sound back at the level it had, ↓ changes nothing. */
function volNext(vol, mute, up) {
  if (mute) return up ? { vol: vol || VOL_STEP, mute: false } : { vol, mute };
  const k = vol / VOL_STEP;
  return { vol: Math.min(100, Math.max(0, VOL_STEP * (up ? Math.floor(k) + 1 : Math.ceil(k) - 1))), mute: false };
}
/** box: where the level shows for a moment. false = no video is being played. */
function volStep(up, box) {
  let v;
  if (VLC.on) {
    v = volNext(VLC.vol ?? +$('#vcVol').value, VLC.mute, up);
    if (!v.mute) vlcSetVol(v.vol);
  } else if (!lb.hidden && !lbVideo.hidden && lbVideo.getAttribute('src')) {
    v = volNext(Math.round(lbVideo.volume * 100), lbVideo.muted, up);
    lbVideo.volume = v.vol / 100;
    lbVideo.muted = v.mute;
  } else return false;
  volShow(box, v);
  return true;
}
let volTimer = 0;
function volShow(box, { vol, mute }) {
  const level = mute ? 0 : vol;
  box.innerHTML = `<span>${level ? '🔊' : '🔇'}</span><div><i style="width:${level}%"></i></div><b>${mute ? et('Wyciszony') : level + '%'}</b>`;
  box.hidden = false;
  clearTimeout(volTimer);
  volTimer = setTimeout(volHide, 1200);
}
function volHide() { $('#lbVol').hidden = $('#ssVol').hidden = true; }
// The preview: before anything else gets the key, because the browser's player changes the volume itself when it has the
// focus, and a focused slider of the video bar would move: ↑ ↓ always mean the volume.
window.addEventListener('keydown', (e) => {
  if (lb.hidden || (e.key !== 'ArrowUp' && e.key !== 'ArrowDown') || modalOpen() || !ctxMenu.hidden) return;
  if (!volStep(e.key === 'ArrowUp', $('#lbVol'))) return;
  e.preventDefault();
  e.stopImmediatePropagation();
}, true);
$('#vcVol').addEventListener('pointerdown', () => { VLC.volDrag = true; });
// pointerup may land outside the slider after a drag
window.addEventListener('pointerup', () => {
  if (VLC.volDrag) { VLC.volDrag = false; VLC.volHold = performance.now() + 1500; }
});
$('#vcSeek').addEventListener('input', (e) => {
  VLC.seeking = true;
  $('#vcTime').textContent = fmtDur(VLC.len * e.target.value / 1000 / 1000) || '0:00';
});
$('#vcSeek').addEventListener('change', (e) => {
  VLC.seeking = false;
  vlcSend('seek:' + Math.round(VLC.len * e.target.value / 1000));
});
// the controls must not keep the keyboard focus (arrows would move the slider instead of switching photos)
for (const el of $('#lbVlc').querySelectorAll('button, input')) el.addEventListener('pointerup', () => setTimeout(() => el.blur(), 0));
function closeLightbox() {
  lb.hidden = true;
  lbAbortLoads();
  lbImg.removeAttribute('src');
  lbZoomReset();
  LZ.key = ''; // the same photo opened again starts whole
  stopVideo();
  if (S.dirty[S.view]) renderCurrent(); // e.g. favourites changed while viewing
}

// Display size of the photo: as large as the window allows, but never above the photo's own
// resolution (upscaling small images makes them blurry). While the thumbnail is shown it already
// gets the size of the full image (its aspect ratio is right, the original's size comes from metadata).
function sizeLbImg(next) {
  // next: an already decoded Image about to be shown, so the size is right in the same frame as the picture
  const src = next || lbImg;
  const p = LB.list[LB.i];
  if (lb.hidden || !p || p.v || !src.naturalWidth) return;
  let w = src.naturalWidth, h = src.naturalHeight;
  if (!/\/api\/(view|full)\//.test(src.src) && p.w) {
    const k = Math.max(p.w, p.h) / Math.max(w, h);
    w *= k; h *= k;
  }
  const st = lbImg.parentElement.getBoundingClientRect();
  const s = Math.min(st.width / w, st.height / h, 1 / (devicePixelRatio || 1));
  const oldWidth = lbImg.offsetWidth;
  lbImg.style.width = Math.round(w * s) + 'px';
  lbImg.style.height = Math.round(h * s) + 'px';
  lbImg.style.visibility = '';
  lbZoomSized(oldWidth);
}
lbImg.addEventListener('load', () => sizeLbImg());
window.addEventListener('resize', () => sizeLbImg());

// A photo turned while it is shown. Its picture from before the turn may still be loading (→ and R right after it):
// that one must not come later and replace the turned one.
function lbShowTurned(p) {
  LB.token = (LB.token || 0) + 1;
  lbAbortLoads();
  if (!LB.motion) lbImg.hidden = false;
  $('#lbErr').hidden = true;
  lbImg.src = viewUrl(p);
}

function showLb() {
  const p = LB.list[LB.i];
  if (!p) return;
  closeCtx(); // a menu or the list of albums of the photo before
  $('#addPop').hidden = true;
  LB.motion = false;
  $('#lbErr').hidden = true;
  volHide();
  stopVideo();
  // a photo stays on screen until the next one can be shown (clearing it first showed black for a moment)
  const prevShown = !lbImg.hidden && !!lbImg.getAttribute('src') && lbImg.style.visibility !== 'hidden';
  if (p.v || !prevShown) lbImg.removeAttribute('src');
  lbImg.hidden = p.v;
  lbVideo.hidden = !p.v || S.vlcEmbed;
  lbVideo.loop = false;
  if (p.v) lbAbortLoads();
  if (p.v && S.vlcEmbed) vlcPlay(p);
  else if (p.v) playInPage(p);
  else {
    // show the (cached) thumbnail at once, swap in the full image when it has loaded —
    // HEIC is converted on first view (~2 s), so the photo is visible right away instead of a blank screen
    const token = (LB.token = (LB.token || 0) + 1);
    let fullShown = false;
    // swaps the picture only once it is decoded, and sizes it at once: no black frame, no frame in the old size
    const swapIn = (img) => {
      sizeLbImg(img);
      lbImg.src = img.src;
    };
    if (!prevShown) lbImg.style.visibility = 'hidden'; // first photo: until sizeLbImg gives it the right size
    const thumb = new Image();
    thumb.src = thumbUrl(p);
    thumb.decode().then(
      () => { if (LB.token === token && !fullShown) swapIn(thumb); },
      () => { if (LB.token === token && !fullShown) lbImg.src = thumb.src; }); // a failed thumbnail: the error handler decides
    lbAbortLoads(viewUrl(p));
    const full = lbLoad(viewUrl(p));
    full.onload = async () => {
      if (LB.token !== token) return;
      try { await full.decode(); } catch { /* shown anyway */ }
      if (LB.token !== token) return;
      fullShown = true;
      swapIn(full);
      lbImg.hidden = false;          // the thumbnail may have failed while the full image works
      $('#lbErr').hidden = true;
      // neighbours only now: they must not compete with the photo being looked at (HEIC is converted ~2 s each)
      for (const j of [LB.i + 1, LB.i - 1]) if (LB.list[j] && !LB.list[j].v) lbLoad(viewUrl(LB.list[j]));
    };
    full.onerror = () => { if (LB.token === token) lbImg.dispatchEvent(new Event('error')); };
  }
  // the thumbnails of videos next to this one, decoded: they stand there at once when we get to them
  LB.posters = [LB.i, LB.i + 1, LB.i - 1].map((j) => LB.list[j]).filter((x) => x && x.v && S.vlcEmbed).map((x) => {
    const img = new Image();
    img.src = thumbUrl(x);
    img.decode().catch(() => {});
    return img;
  });
  $('#lbPos').textContent = `${LB.i + 1} / ${LB.list.length}`;
  $('#lbPrev').style.visibility = LB.i > 0 ? '' : 'hidden';
  $('#lbNext').style.visibility = LB.i < LB.list.length - 1 ? '' : 'hidden';
  renderLbInfo();
}

// Full-size loads of the preview. Moving to another photo drops the ones still loading (the request is cancelled,
// so the server skips a conversion that has not started) — stepping quickly through HEIC photos used to queue up
// a conversion for every photo passed and the current one waited behind all of them.
LB.loads = [];
function lbLoad(url) {
  // a neighbour preloaded a moment ago may be exactly the photo we move to: keep that request going
  const img = LB.loads.find((x) => x.src.endsWith(url) && !x.dataset.dropped) || new Image();
  img.onload = img.onerror = null;
  if (!img.src) img.src = url;
  if (!LB.loads.includes(img)) LB.loads.push(img);
  return img;
}
function lbAbortLoads(keepUrl) {
  LB.loads = LB.loads.filter((img) => {
    if (img.complete) return false;
    if (keepUrl && img.src.endsWith(keepUrl)) return true;
    img.onload = img.onerror = null;
    img.dataset.dropped = '1';
    img.removeAttribute('src');
    return false;
  });
}

// the "Rodzaj" row is there for every item and always one line long, so I and S change only its text and nothing below moves;
// who decided (the user or the automatic rule) is in its tooltip
function lbKindRow(p) {
  const kind = kindOf(p);
  const what = kind === 'other' ? t('Inne') : kind === 'shot' ? t('Zrzut ekranu') : kind === 'vid' ? t('Film') : p.mp ? t('Zdjęcie ruchome') : t('Zdjęcie');
  const name = p.v && p.du != null ? `${what} · ${fmtDur(p.du)}` : what;
  const by = kind === 'other' || p.sm ? t('(oznaczone ręcznie)') : kind === 'shot' ? t('(wykryte automatycznie)') : '';
  return [t('Rodzaj'), name, by && `${name} ${by}`];
}
// a button with two names keeps the width of the longer one (app.css: data-alt), or the buttons after it would jump
const lbTwoNames = (on, a, b) => ` data-alt="${esc(on ? b : a)}">${esc(on ? a : b)}`;

// a long folder path in two lines: its beginning and its end; the whole one is in the tooltip
const lbShortPath = (d) => (d.length > 44 ? d.slice(0, 11) + '…' + d.slice(-32) : d);
// one line: German and Spanish dates are too long for it with the month in full
const lbDateFmt = new Intl.DateTimeFormat(LOCALE, { day: 'numeric', month: 'short', year: 'numeric' });
const lbDate = (s) => (LANG === 'de' || LANG === 'es' ? `${lbDateFmt.format(new Date(+s.slice(0, 4), +s.slice(5, 7) - 1, +s.slice(8, 10)))}, ${s.slice(11, 16)}` : fmtDate(s));

function renderLbInfo() {
  const p = LB.list[LB.i];
  if (!p) return;
  // Every file has the same rows and the same first buttons, each in its place ("—" = nothing there), so stepping through
  // photos moves nothing. What only some files have (motion, VLC) comes after them, and "Usuń" never changes its place.
  const none = '—', size = `${fmtSize(p.s)} (${nf.format(p.s)} B)`, gps = p.la != null && `${p.la.toFixed(5)}, ${p.lo.toFixed(5)}`;
  const rows = [
    [t('Data'), lbDate(p.t), fmtDate(p.t)],
    lbKindRow(p),
    [t('Aparat'), p.c || none],
    [t('Wymiary'), p.w ? `${p.w} × ${p.h}` : none],
    [t('Rozmiar'), size],
    ['GPS', gps || none],
    [t('Folder'), lbShortPath(p.d), p.d],
  ];
  const note = p.e ? '' : t('(data pliku — brak w metadanych)');
  $('#lbInfo').innerHTML = `<h3 title="${esc(p.n)}">${esc(p.n)}</h3><dl>${rows.map(([k, v, tip]) => `<dt>${esc(k)}</dt><dd title="${esc(tip || v)}">${esc(v)}</dd>`).join('')}</dl>
    <div class="note" title="${esc(note)}">${esc(note)}</div>
    <div class="acts">
      <button data-act="fav" class="${p.f ? 'on' : ''}" title="${esc(t('Ulubione (F)'))}"${lbTwoNames(p.f, t('♥ Ulubione'), t('♡ Do ulubionych'))}</button>
      ${rotButtons(p)}
      <button data-act="mark" aria-haspopup="menu">${esc(t('Oznacz jako… ▾'))}</button>
      <button data-act="more" aria-haspopup="menu">${esc(t('Więcej'))} ▾</button>
      <button data-act="trash" class="danger" title="${esc(t('Usuń do Kosza (Delete)'))}">${esc(t('Usuń'))}</button>
      ${p.mp ? `<button data-act="motion" title="${esc(t('Odtwórz ruch (M)'))}"${lbTwoNames(LB.motion, t('◼ Pokaż zdjęcie'), t('▶ Odtwórz ruch'))}</button>` : ''}
      ${p.v && S.vlc ? `<button data-act="vlc">▶ ${esc(t('Otwórz w VLC'))}</button>` : ''}
    </div>
    <div class="keys">${esc(t('← → przełączanie · F ulubione · S zrzut ekranu · I Inne · R / L obrót · Delete usuń'))}${p.mp ? ' · ' + esc(t('M ruch')) : ''}${' · ' + esc(p.v ? t('↑ ↓ głośność') : t('Ctrl + kółko zoom'))} · ${esc(t('P panel'))} · ${esc(t('Esc zamknij'))}</div>`;
}

function toggleMotion() {
  const p = LB.list[LB.i];
  if (!p || !p.mp) return;
  LB.motion = !LB.motion;
  $('#lbErr').hidden = true;
  if (LB.motion) {
    lbImg.hidden = true;
    lbVideo.hidden = false;
    lbVideo.loop = true;
    lbVideo.src = `${IMG}/api/motion/${p.id}?v=${S.loadGen}-${p.mt}&${KEYQ}`;
    lbVideo.play().catch(() => {});
  } else {
    stopVideo();
    lbVideo.hidden = true;
    lbImg.hidden = false;
  }
  renderLbInfo();
}

function showLbError(video) {
  const err = $('#lbErr');
  err.hidden = false;
  const p = LB.list[LB.i];
  if (video && p && p.mp && !p.v) {
    err.textContent = t('Nie udało się wydobyć filmu z tego zdjęcia ruchomego.');
    return;
  }
  const players = `${S.vlc ? `<button data-act="vlc">▶ ${esc(t('Otwórz w VLC'))}</button>` : ''}<button data-act="open">${esc(t('Otwórz w domyślnym odtwarzaczu'))}</button>`;
  err.innerHTML = video === 'hevc'
    ? esc(t('Ten film jest w formacie HEVC (H.265), a Windows nie ma do niego dekodera.')) + '<br>'
      + `${S.vlc ? esc(t('Darmowy VLC odtworzy go bez dodatków.')) + ' ' : ''}${esc(t('Odtwarzanie w Fototece włącza rozszerzenie Microsoftu „HEVC Video Extensions” (Sklep Microsoft, płatne). Po instalacji uruchom Fototekę ponownie.'))}<br>`
      + `${players}<button data-act="hevc">${esc(t('Rozszerzenie HEVC w Sklepie…'))}</button>`
    : video
      ? `${esc(t('Tego formatu filmu nie da się odtworzyć w Fototece.'))}<br>${players}`
      : esc(t('Nie można wyświetlić tego pliku. Może być uszkodzony albo w formacie, którego Windows nie obsługuje.'));
}
lbImg.addEventListener('error', () => { if (lbImg.getAttribute('src')) { lbImg.hidden = true; showLbError(false); } });
lbVideo.addEventListener('error', () => { if (lbVideo.getAttribute('src')) { lbVideo.hidden = true; showLbError(true); } });
// HEVC without a decoder does not raise an error: the sound plays over a black picture (videoWidth 0)
lbVideo.addEventListener('loadedmetadata', () => {
  if (lbVideo.getAttribute('src') && !lbVideo.videoWidth) { stopVideo(); lbVideo.hidden = true; showLbError('hevc'); }
});
$('#lbErr').addEventListener('click', (e) => {
  const b = e.target.closest('[data-act]');
  if (!b) return;
  if (b.dataset.act === 'hevc') { fire('/api/hevcstore'); return; }
  stopVideo();
  play(LB.list[LB.i], b.dataset.act === 'vlc' ? 'vlc' : 'default');
});
$('#lbPrev').addEventListener('click', () => step(-1));
$('#lbNext').addEventListener('click', () => step(1));
$('#lbClose').addEventListener('click', closeLightbox);
// the info panel can be hidden for a bigger photo (button or P); remembered, also after a restart
function setLbInfo(show) {
  lb.classList.toggle('noinfo', !show);
  $('#lbInfoBtn').title = show ? t('Ukryj panel z danymi (P)') : t('Pokaż panel z danymi (P)');
  setPref('lbInfoHidden', !show);
  sizeLbImg(); // the photo takes the new space; a zoomed one keeps its size on the screen (lbZoomSized)
}
// the button must not keep the keyboard focus (space would press it again)
$('#lbInfoBtn').addEventListener('click', (e) => { setLbInfo(lb.classList.contains('noinfo')); e.currentTarget.blur(); });
if (pref('lbInfoHidden', false)) setLbInfo(false);
$('.lb-stage').addEventListener('click', (e) => { if (e.target.classList.contains('lb-stage')) closeLightbox(); });
$('#lbInfo').addEventListener('click', (e) => {
  const b = e.target.closest('[data-act]');
  if (!b) return;
  if (b.dataset.act === 'mark') barMenu(b, lbMarkEntries(), lbAction);
  else if (b.dataset.act === 'more') barMenu(b, lbMoreEntries(), lbAction);
  else lbAction(b.dataset.act);
});
// the menus of the panel; a right click on the picture opens all that the panel has (lbMenuEntries)
function lbMarkEntries() {
  const p = LB.list[LB.i];
  return [
    { act: 'shot', ic: '▭', label: kindOf(p) !== 'shot' ? t('Oznacz jako zrzut ekranu') : p.v ? t('Oznacz jako film') : t('Oznacz jako zdjęcie'), k: 'S' },
    { act: 'other', ic: '🗂', label: p.o ? t('Usuń oznaczenie Inne') : t('Oznacz jako Inne'), k: 'I' },
  ];
}
function lbMoreEntries() {
  const p = LB.list[LB.i];
  return [...ctxAlbum(), ...ctxMap(p), ctxReveal(), ctxDefault(p), { act: 'copy', ic: '📋', label: t('Kopiuj ścieżkę') }];
}
/** Right click on the picture: every action of the panel, in its order ("Usuń" last), also when the panel is hidden. */
function lbMenuEntries() {
  const p = LB.list[LB.i];
  const bare = (s) => s.replace(/\s*\([A-Z]\)$/, ''); // the key stands on the right of the entry
  return [
    { act: 'fav', ic: p.f ? '♡' : '♥', label: p.f ? t('Usuń z ulubionych') : t('Dodaj do ulubionych'), k: 'F' },
    ...(ROTATABLE.test(p.n) ? [
      { act: 'rotl', ic: '⟲', label: bare(t('Obróć w lewo (L)')), k: 'L' },
      { act: 'rotr', ic: '⟳', label: bare(t('Obróć w prawo (R)')), k: 'R' }] : []),
    ...lbMarkEntries(),
    null,
    ...lbMoreEntries(),
    ...(p.mp ? [{ act: 'motion', ic: LB.motion ? '◼' : '▶', label: (LB.motion ? t('◼ Pokaż zdjęcie') : t('▶ Odtwórz ruch')).replace(/^\S\s/, ''), k: 'M' }] : []),
    ...(p.v && S.vlc ? [{ act: 'vlc', ic: '▶', label: t('Otwórz w VLC') }] : []),
    null,
    { act: 'trash', ic: '🗑', label: t('Usuń do Kosza'), danger: true, k: 'Del' },
  ];
}
$('.lb-stage').addEventListener('contextmenu', (e) => {
  e.preventDefault();
  if (!e.target.closest('button, input, .volbox')) lbMenu(e.clientX, e.clientY);
});
function lbMenu(x, y) {
  if (!LB.list[LB.i]) return;
  ctxShow('', lbMenuEntries(), x, y);
  CTX = { run: lbAction };
}
// over a video VLC's native window gets the click and passes it on (EmbeddedPlayer; x, y = 0–1 of the picture).
// The picture stays while the menu is open, with a hole for it (vlcRect).
window.fotoVlcMenu = (x, y) => {
  if (lb.hidden || !VLC.on || VLC.pic || modalOpen()) return;
  const r = $('#lbVlcPic').getBoundingClientRect();
  $('#addPop').hidden = true;
  lbMenu(r.left + x * r.width, r.top + y * r.height);
};
// a click on the picture beside an open menu only closes it, like anywhere else on the page
window.fotoVlcMenuClose = () => { closeCtx(); $('#addPop').hidden = true; };

// formats Rotate.cs can turn (Rotate.IsJpeg + Rotate.IsLosslessFormat + Rotate.IsWebP); the others get greyed buttons that say why
const ROTATABLE = /\.(jpe?g|jpe|png|bmp|tiff?|gif|webp)$/i;
function rotButtons(p) {
  if (ROTATABLE.test(p.n))
    return `<button data-act="rotl" title="${esc(t('Obróć w lewo (L)'))}">⟲</button><button data-act="rotr" title="${esc(t('Obróć w prawo (R)'))}">⟳</button>`;
  const ext = (p.n.match(/\.([^.]+)$/) || ['', ''])[1].toUpperCase();
  // aria-disabled, not disabled: a disabled button shows no tooltip in some cases
  const why = esc(t('Fototeka nie obraca plików {0}.', ext));
  return `<button class="off" aria-disabled="true" title="${why}">⟲</button><button class="off" aria-disabled="true" title="${why}">⟳</button>`;
}

function lbAction(act, x, y) {
  const p = LB.list[LB.i];
  if (!p) return;
  if (act === 'reveal') reveal(p);
  else if (act === 'vlc') { stopVideo(); play(p, 'vlc'); }
  else if (act === 'default') { stopVideo(); openDefault(p); }
  else if (act === 'album') addPopAt([p], x, y);
  else if (act === 'copy') copyPaths([p]);
  else if (act === 'map') showOnMap(p);
  else if (act === 'fav') setFav([p], !p.f);
  else if (act === 'shot') markAs([p], kindOf(p) === 'shot' ? 'plain' : 'shot');
  else if (act === 'other') markAs([p], p.o ? 'notother' : 'other');
  else if (act === 'motion') toggleMotion();
  else if (act === 'rotl') rotateItem(p, 'left');
  else if (act === 'rotr') rotateItem(p, 'right');
  else if (act === 'trash') trashItems([p]);
}

function step(d) {
  closeCtx(); // its entries are about the photo that was here
  const j = LB.i + d;
  if (j >= 0 && j < LB.list.length) { LB.i = j; showLb(); }
}

document.addEventListener('keydown', (e) => {
  if (!ctxMenu.hidden) {
    if (e.key === 'Escape') { e.preventDefault(); closeCtx(); }
    return;
  }
  if (modalOpen()) return;
  const typing = e.target.closest && e.target.closest('input, select, textarea');
  if (!lb.hidden) {
    // letter keys change files / marks: not with Ctrl/Alt (Ctrl+R = reload habit, Ctrl+F = find) and not auto-repeated
    if ((e.ctrlKey || e.altKey || e.metaKey) && e.key.length === 1) return;
    if (e.repeat && /^[a-zA-Z]$/.test(e.key)) { e.preventDefault(); return; }
    if (e.key === 'Escape') closeLightbox();
    else if (e.key === 'ArrowLeft') step(-1);
    else if (e.key === 'ArrowRight') step(1);
    else if (e.key === 'Home') { LB.i = 0; showLb(); }
    else if (e.key === 'End') { LB.i = LB.list.length - 1; showLb(); }
    else if (e.key === 'Delete') lbAction('trash');
    else if (e.key === 'f' || e.key === 'F') lbAction('fav');
    else if (e.key === 'r' || e.key === 'R') lbAction('rotr');
    else if (e.key === 'l' || e.key === 'L') lbAction('rotl');
    else if (e.key === 'm' || e.key === 'M') lbAction('motion');
    else if (e.key === 's' || e.key === 'S') lbAction('shot');
    else if (e.key === 'i' || e.key === 'I') lbAction('other');
    else if (e.key === 'p' || e.key === 'P') setLbInfo(lb.classList.contains('noinfo'));
    else if (e.key === ' ' && VLC.on) vlcSend('toggle');
    else return;
    e.preventDefault();
    return;
  }
  if (typing || S.view !== 'photos') return;
  if ((e.ctrlKey || e.metaKey) && (e.key === 'a' || e.key === 'A')) { e.preventDefault(); selectItems(S.list, true); updateSelBar(); }
  else if (e.key === 'Escape' && S.sel.size) clearSel();
  else if (e.key === 'Escape' && S.period) calClear(); // the period chosen in the calendar: all photos again (calnav.js)
  else if (e.key === 'Escape' && S.fold) foldClear(); // then the folders chosen in the tree (tree.js)
  else if (e.key === 'Escape' && S.album) setView(albumTab()); // then from an album to all of them, from an area to the map (picked.js)
  else if (e.key === 'Delete' && S.sel.size) trashItems(selectedItems());
});
let lastWheel = 0;
lb.addEventListener('wheel', (e) => {
  // over the info panel the wheel scrolls it when it is taller than its space (narrow windows: max 40% height)
  const info = $('#lbInfo');
  if (info.contains(e.target) && info.scrollHeight > info.clientHeight) return;
  e.preventDefault();
  if (e.ctrlKey) { lbZoomTo(LZ.k * Math.exp(-e.deltaY * (e.deltaMode === 1 ? 0.06 : 0.002)), e.clientX, e.clientY); return; } // lbzoom.js
  lbWheelStep(e.deltaY);
}, { passive: false });
function lbWheelStep(deltaY) {
  const now = Date.now();
  if (now - lastWheel < 250 || Math.abs(deltaY) < 4) return;
  lastWheel = now;
  step(deltaY > 0 ? 1 : -1);
}
// over a video the wheel goes to VLC's native window, which passes it on (EmbeddedPlayer)
window.fotoVlcWheel = (deltaY) => { if (!lb.hidden && VLC.on && !modalOpen()) lbWheelStep(deltaY); };
