'use strict';

// ---------------------------------------------------------------- slideshow
// "▶ Pokaz slajdów" on the photos toolbar: the grid's current list (or the selected photos) on the full screen.
// A title card first (album name + dates), then the photos cross-fading every 5 / 10 / 15 s; videos are skipped or
// played through the built-in VLC, fading in and out like the photos. While it runs it takes every key, so the grid's and the preview's keys
// (Delete, F, R…) do nothing. Esc, ✕ (and in a browser leaving the full screen) end it.

const SS = {
  on: false, list: [], order: [], i: 0, paused: false, timer: 0, left: 0, start: 0, raf: 0,
  front: null, token: 0, pre: null, idle: 0, video: false, z: 0, leaving: false, afterOut: null, atEnd: false,
  ord: pref('ssOrder', 'seq'), sec: pref('ssSec', 5), vid: pref('ssVideo', 'skip'),
};
if (![5, 10, 15].includes(SS.sec)) SS.sec = 5; // 3 s (earlier test builds) is too short
const ssEl = $('#ss'), ssA = $('#ssA'), ssB = $('#ssB');

// the grid's list in its order; only the selected photos when there are some
function ssSource() {
  const all = VG.list.length ? VG.list : S.list;
  const sel = S.sel.size ? sortList(selectedItems()) : all; // also those selected in another month
  return { list: ssPlayable(sel), selected: S.sel.size > 0 };
}
/** Without the videos when they are skipped. */
const ssPlayable = (list) => (SS.vid === 'play' && S.vlcEmbed ? list : list.filter((p) => !p.v));

function ssTitle(selected) {
  if (selected) return t('Zaznaczone zdjęcia');
  if (S.album) return S.album.name;
  if (S.favOnly) return t('Ulubione');
  return t('Pokaz slajdów');
}
// "lipiec 2020" or "lipiec 2019 – sierpień 2020"
function ssRange(list) {
  let a = null, b = null;
  for (const p of list) {
    const k = p.t.slice(0, 7);
    if (!a || k < a) a = k;
    if (!b || k > b) b = k;
  }
  if (!a) return '';
  const f = (k) => `${MONTHS[+k.slice(5, 7) - 1]} ${k.slice(0, 4)}`;
  return a === b ? f(a) : `${f(a)} – ${f(b)}`;
}

// ---- the popover
function ssSegs() {
  for (const [id, v] of [['#ssOrderSeg', SS.ord], ['#ssSecSeg', String(SS.sec)], ['#ssVideoSeg', SS.vid]])
    for (const b of $(id).children) b.classList.toggle('active', b.dataset.v === v);
  const { list, selected } = ssSource();
  const n = nf.format(list.length);
  $('#ssHead').textContent = t('Pokaz slajdów') + ' · ' + (selected
    ? `${n} ${plural(list.length, 'zaznaczone', 'zaznaczone', 'zaznaczonych')}`
    : countText(list));
  $('#ssStart').disabled = !list.length;
}
$('#ssBtn').addEventListener('click', (e) => {
  e.stopPropagation();
  const pop = $('#ssPop');
  if (!pop.hidden) { pop.hidden = true; return; }
  closePops();
  ssSegs();
  pop.hidden = false;
});
document.addEventListener('click', (e) => { if (!e.target.closest('#ssAnchor')) $('#ssPop').hidden = true; });
for (const [id, key, num] of [['#ssOrderSeg', 'ssOrder', false], ['#ssSecSeg', 'ssSec', true], ['#ssVideoSeg', 'ssVideo', false]])
  $(id).addEventListener('click', (e) => {
    const b = e.target.closest('[data-v]');
    if (!b) return;
    const v = num ? +b.dataset.v : b.dataset.v;
    if (key === 'ssOrder') SS.ord = v; else if (key === 'ssSec') SS.sec = v; else SS.vid = v;
    setPref(key, v);
    ssSegs();
  });
$('#ssStart').addEventListener('click', () => { $('#ssPop').hidden = true; ssStart(); });

// ---- running
function ssShuffle(n) {
  const a = Array.from({ length: n }, (_, i) => i);
  for (let i = n - 1; i > 0; i--) { const j = Math.floor(Math.random() * (i + 1)); [a[i], a[j]] = [a[j], a[i]]; }
  return a;
}
const ssItem = (k = SS.i) => SS.list[SS.order[k]];

/** album: { list, name } – from the menu of a cover (picked.js); it is not opened, so the end shows the covers again. */
function ssStart(album = null) {
  const { list, selected } = album || ssSource();
  if (!list.length) return;
  SS.list = list;
  SS.order = SS.ord === 'rnd' ? ssShuffle(list.length) : list.map((_, i) => i);
  SS.i = 0;
  SS.on = true;
  SS.paused = SS.atEnd = SS.video = false; // a show before this one may have been left paused or at its end
  $('#ssPlay').textContent = '⏸';
  SS.front = null;
  ssA.className = ssB.className = 'ss-img';
  ssA.style.zIndex = ssB.style.zIndex = '';
  ssA.removeAttribute('src'); ssB.removeAttribute('src');
  $('#ssDate').textContent = '';
  $('#ssSec').textContent = t('{0} s', SS.sec);
  $('#ssT1').textContent = album ? album.name : ssTitle(selected);
  $('#ssT2').textContent = [ssRange(list), countText(list)].filter(Boolean).join(' · ');
  $('#ssTitle').classList.add('on');
  ssEl.hidden = false;
  ssWake();
  // full screen: in the app the host puts the window over the whole monitor (WebView2 refuses the page's own
  // Fullscreen API); in a browser the Fullscreen API. Without it the show still fills the window.
  if (vlcHost) vlcHost.postMessage('full:1');
  else ssEl.requestFullscreen().catch(() => {});
  const token = ++SS.token;
  ssPreload(0);
  setTimeout(() => {
    if (SS.token !== token) return;
    $('#ssTitle').classList.remove('on');
    ssShow();
  }, 2000);
}

function ssStop() {
  if (!SS.on) return;
  SS.on = false;
  SS.token++;
  clearTimeout(SS.timer);
  cancelAnimationFrame(SS.raf);
  clearTimeout(SS.idle);
  clearTimeout(SS.outTimer); // a video fading out: it would stop one opened in the preview meanwhile
  SS.leaving = false;
  SS.afterOut = null;
  vlcStop();
  volHide();
  $('#ssVid').hidden = true;
  if (SS.pre) { SS.pre.onload = SS.pre.onerror = null; SS.pre.removeAttribute('src'); SS.pre = null; }
  ssEl.hidden = true;
  $('#ssTitle').classList.remove('on');
  ssA.removeAttribute('src'); ssB.removeAttribute('src');
  if (vlcHost) vlcHost.postMessage('full:0');
  else if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
}
// in a browser: Esc / F11 leaving the full screen ends the show
document.addEventListener('fullscreenchange', () => { if (!vlcHost && !document.fullscreenElement) ssStop(); });

// the next slide's picture loads (and decodes) in the background, so the change never waits or jerks
const ssUrl = (p) => (p.v ? thumbUrl(p) : viewUrl(p));
function ssPreload(k) {
  const p = ssItem(k);
  if (!p) return;
  const img = new Image();
  img.src = ssUrl(p);
  img.decode().catch(() => {});
  SS.pre = img;
}

// Shows SS.i. Its picture (a video: its thumbnail) is laid over the current one only once it is loaded and decoded,
// then fades in on top (1.2 s); a video then plays in the built-in VLC, whose native picture fades in over the
// thumbnail once the first frame is there. A video before it fades out first (its native picture is above the page).
function ssShow() {
  if (!SS.on) return;
  const token = ++SS.token;
  SS.atEnd = false;
  $('#ssTitle').classList.remove('on'); // → pressed while the title card stands
  clearTimeout(SS.timer);
  cancelAnimationFrame(SS.raf);
  $('#ssProg').style.width = '0';
  const p = ssItem();
  $('#ssPos').textContent = `${nf.format(SS.i + 1)} / ${nf.format(SS.list.length)}`;
  $('#ssDate').textContent = fmtDate(p.t, false);
  SS.video = !!p.v;
  if (VLC.on && window.fotoVlcLayered) ssVideoOut(p.v ? () => ssVideoIn(p, token) : null);
  else {
    if (VLC.on) {
      // the picture can't fade: a short dip to black (the page under it goes black at once, then the next fades in)
      vlcStop();
      $('#ssVid').hidden = true;
      for (const im of [ssA, ssB]) { im.style.transition = 'none'; im.classList.remove('on'); void im.offsetWidth; im.style.transition = ''; }
      SS.front = null;
    }
    if (p.v) ssVideoIn(p, token);
  }
  const back = SS.front === ssA ? ssB : ssA;
  back.onload = back.onerror = null;
  back.classList.remove('on');
  back.classList.toggle('inset', !!p.v); // the thumbnail in exactly the video's place
  const shown = () => {
    if (SS.token !== token) return;
    back.style.zIndex = 2; // the new one on top of the old one, both under the controls
    if (SS.front && SS.front !== back) SS.front.style.zIndex = 1;
    back.classList.add('on');
    const old = SS.front;
    SS.front = back;
    // the old picture goes only once the new one covers it (no dip to black in the middle of the change)
    if (old) setTimeout(() => { if (SS.front !== old) old.classList.remove('on'); }, 1250);
    ssPreload(SS.i + 1);
    if (!p.v) { SS.left = SS.sec * 1000; ssRun(); }
  };
  back.onload = () => back.decode().catch(() => {}).then(shown);
  back.onerror = () => {
    if (SS.token !== token) return;
    if (p.v) ssPreload(SS.i + 1); // no thumbnail: the video still plays
    else ssNext(true);            // a file that cannot be shown: the next one
  };
  back.src = ssUrl(p);
}

// The video starts hidden (its thumbnail stands there) and appears at its first frame: fading in when the host's
// picture can fade (window.fotoVlcLayered, EmbeddedPlayer), else at once. Fading: ~1.2 s before its end the next
// slide comes and the video fades out over it; else the next slide comes at the end.
function ssVideoIn(p, token) {
  if (SS.token !== token) return;
  if (!S.vlcEmbed) { ssDropVideos(); return; } // no built-in player (any more): a video can't be shown
  let seen = false;
  const show = () => {
    if (seen || SS.token !== token || !VLC.on) return;
    seen = true;
    VLC.hold = false;
    vlcRect();
    if (window.fotoVlcLayered) vlcSend('fade:255:1000');
  };
  $('#ssVid').hidden = false;
  vlcPlay(p, $('#ssVid'), (s) => {
    if (SS.token !== token) return;
    if (s.error) {
      if (s.init) { S.vlcEmbed = false; ssDropVideos(); return; } // VLC cannot be loaded: no more videos in this show
      ssNext(true);
      return;
    }
    if (s.playing && s.t > 0) show();
    if (s.ended || (window.fotoVlcLayered && seen && !SS.paused && s.len > 2600 && s.len - s.t < 1300)) ssNext(true);
  }, true);
  vlcSend('clicks:page'); // a click on the picture pauses the show (fotoVlcClick), not just the video
  vlcSend('alpha:0');
  setTimeout(show, 2500); // no report of the first frame: show it anyway
  if (SS.paused) setTimeout(() => SS.token === token && SS.paused && vlcSend('toggle'), 300);
}
// VLC could not be loaded: the show goes on with its photos only (in the same order), or ends if it has none
function ssDropVideos() {
  const items = (ks) => ks.map((k) => SS.list[k]).filter((p) => !p.v);
  const before = items(SS.order.slice(0, SS.i)), rest = items(SS.order.slice(SS.i + 1));
  SS.list = [...before, ...rest];
  if (!SS.list.length) { ssStop(); return; }
  SS.order = SS.list.map((_, i) => i);
  SS.i = before.length - 1;
  ssNext(true);
}
// fades the playing video out, then stops it and runs then() (the next video)
function ssVideoOut(then) {
  SS.afterOut = then;
  if (SS.leaving) return;
  SS.leaving = true;
  VLC.onState = null; // its reports no longer move the show
  vlcSend('fade:0:1000');
  SS.outTimer = setTimeout(() => {
    SS.leaving = false;
    vlcStop();
    $('#ssVid').hidden = true;
    const next = SS.afterOut;
    SS.afterOut = null;
    if (SS.on && next) next();
  }, 1050);
}

// the slide's time: runs while not paused, drawn as the bar at the bottom
function ssRun() {
  if (!SS.on || SS.paused || SS.video) return;
  SS.start = performance.now();
  const total = SS.sec * 1000, token = SS.token;
  const draw = () => {
    if (SS.token !== token || SS.paused) return;
    const done = total - SS.left + (performance.now() - SS.start);
    $('#ssProg').style.width = Math.min(100, 100 * done / total) + '%';
    SS.raf = requestAnimationFrame(draw);
  };
  draw();
  SS.timer = setTimeout(() => { if (SS.token === token) ssNext(true); }, SS.left);
}

// auto: the timer or the end of a video (at the end of the list: in order → stop on the last, random → shuffle again)
function ssNext(auto) {
  if (SS.atEnd) return;
  if (SS.i < SS.list.length - 1) { SS.i++; ssShow(); return; }
  if (SS.ord === 'rnd') {
    const last = SS.order[SS.i];
    SS.order = ssShuffle(SS.list.length);
    // the new round must not start with the item just shown
    if (SS.list.length > 1 && SS.order[0] === last) [SS.order[0], SS.order[SS.order.length - 1]] = [SS.order[SS.order.length - 1], SS.order[0]];
    SS.i = 0;
    ssShow();
    return;
  }
  if (!auto) return;
  // in order, after the last one: the show stops there. A last video plays to its end (it is not paused ~1 s before
  // it, and a short one does not start again); ▶ then does nothing, as after a last photo.
  if (SS.video) { SS.paused = true; $('#ssPlay').textContent = '▶'; }
  else ssPause(true);
  SS.atEnd = true;
}
function ssPrev() {
  if (SS.i > 0) { SS.i--; ssShow(); }
}
function ssPause(on = !SS.paused) {
  if (on === SS.paused) return;
  if (SS.atEnd) return; // stopped after the last one: ▶ does nothing (← goes back)
  SS.paused = on;
  $('#ssPlay').textContent = on ? '▶' : '⏸';
  if (SS.video) { vlcSend('toggle'); return; }
  if (on) {
    clearTimeout(SS.timer);
    cancelAnimationFrame(SS.raf);
    SS.left = Math.max(0, SS.left - (performance.now() - SS.start));
  } else if (SS.front) {
    if (SS.left <= 0) { ssNext(true); return; }
    ssRun();
  }
}

$('#ssPrev').addEventListener('click', ssPrev);
$('#ssNext').addEventListener('click', () => ssNext(false));
$('#ssPlay').addEventListener('click', () => ssPause());
$('#ssClose').addEventListener('click', ssStop);
for (const b of ssEl.querySelectorAll('button')) b.addEventListener('pointerup', () => setTimeout(() => b.blur(), 0));
ssEl.addEventListener('contextmenu', (e) => e.preventDefault());
ssEl.addEventListener('wheel', (e) => e.preventDefault(), { passive: false });

// the controls, the hint and the cursor go away after 2 s without the mouse moving
function ssWake() {
  ssEl.classList.remove('idle');
  clearTimeout(SS.idle);
  SS.idle = setTimeout(() => ssEl.classList.add('idle'), 2000);
}
ssEl.addEventListener('mousemove', ssWake);
// the video's picture is a native window over the page: it reports its clicks and mouse moves (EmbeddedPlayer)
window.fotoVlcClick = () => { if (SS.on && SS.video) { ssWake(); ssPause(); } };
window.fotoVlcMove = () => { if (SS.on) ssWake(); };

// all keys while it runs, before anyone else (capture on window): Space, ← →, ↑ ↓ (a video's volume), Esc; the rest does nothing
window.addEventListener('keydown', (e) => {
  if (!SS.on) return;
  e.stopImmediatePropagation();
  if (e.key === 'Escape') ssStop();
  else if (e.key === ' ') ssPause();
  else if (e.key === 'ArrowRight') ssNext(false);
  else if (e.key === 'ArrowLeft') ssPrev();
  else if (e.key === 'ArrowUp' || e.key === 'ArrowDown') { if (SS.video) volStep(e.key === 'ArrowUp', $('#ssVol')); }
  else if (e.key === 'F4' && e.altKey) return; // closing the window stays possible
  e.preventDefault();
}, true);
window.addEventListener('keyup', (e) => { if (SS.on) e.stopImmediatePropagation(); }, true);
