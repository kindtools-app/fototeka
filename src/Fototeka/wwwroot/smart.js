'use strict';

// ---------------------------------------------------------------- smart albums: saved views that update themselves
// "✦ Albumy" next to ♥ Ulubione. A view = kind, favourites, search text, filters (camera, GPS, dates, motion, no EXIF),
// calendar period and map area. Opening an album sets all of that; the photos are whatever matches now (no copies).

let smartList = [];

function currentView() {
  return {
    kind: S.kind,
    fav: S.favOnly,
    q: $('#q').value.trim(),
    ai: aiOn() && !!$('#q').value.trim(), // the text is an AI search (what is in the picture), not a file name
    f: { ...S.f },
    period: S.period || null,
    area: S.filter && S.filter.type === 'bounds' ? { b: S.filter.b, year: S.filter.year || 0, kind: S.filter.kind || '' } : null,
  };
}

// Number of photos a view shows now: the grid's own filter, run with the view's settings for a moment.
// AI views: the matches come from the server, so the number is known only for the search shown now (else null).
function viewCount(v) {
  if (v.ai && v.q && !(S.aiQ === v.q.trim() && S.aiHits)) return null;
  const saved = { kind: S.kind, favOnly: S.favOnly, q: S.q, qRaw: S.qRaw, ai: S.ai, f: S.f, filter: S.filter };
  try {
    applyViewState(v);
    let base = filtered();
    if (aiActive()) base = aiPick(base).shown;
    return v.period ? base.filter((p) => inPeriod(p, v.period)).length : base.length;
  } finally { Object.assign(S, saved); }
}

function applyViewState(v) {
  S.kind = kindStr(kindSet(v.kind || 'all'));
  S.favOnly = !!v.fav;
  setQuery(v.q || '');
  S.ai = !!v.ai; // older views (no flag) searched file names
  S.f = { cam: '', gps: '', from: '', to: '', motion: false, noexif: false, noprev: false, ...(v.f || {}) };
  S.filter = v.area ? { type: 'bounds', b: v.area.b, year: v.area.year || 0, kind: v.area.kind || '' } : null;
}

// Short description: "Zdjęcia · ulubione · „wakacje” · Galaxy S24 · od 2025-07-01 · obszar z mapy"
function viewText(v) {
  const kinds = { img: t('Zdjęcia'), vid: t('Filmy'), shot: t('Zrzuty ekranu'), other: t('Inne') };
  const f = v.f || {};
  return [
    !v.kind || v.kind === 'all' ? t('Wszystko') : [...kindSet(v.kind)].map((x) => kinds[x]).join(' + '),
    v.fav && t('ulubione'),
    v.q && (v.ai ? `✨ „${v.q}”` : `„${v.q}”`),
    f.cam && (f.cam === '__none' ? t('bez aparatu') : f.cam),
    f.gps === 'yes' && t('z GPS'), f.gps === 'no' && t('bez GPS'),
    f.from && t('od {0}', f.from), f.to && t('do {0}', f.to),
    f.motion && t('ruchome'), f.noexif && t('bez daty EXIF'), f.noprev && t('bez podglądu'),
    v.period && periodText(v.period),
    v.area && t('obszar z mapy') + (v.area.year ? ` (${v.area.year})` : '') + (kindText(v.area.kind) ? ' · ' + t('tylko {0}', kindText(v.area.kind)) : ''),
  ].filter(Boolean).join(' · ');
}

function openSmart(a) {
  const v = a.view;
  applyViewState(v);
  setPref('kind', S.kind);
  syncKindSeg();
  $('#favBtn').classList.toggle('on', S.favOnly);
  $('#q').value = v.q || '';
  setPref('ai', S.ai);
  syncAiBtn();
  $('#fCam').value = S.f.cam; $('#fGps').value = S.f.gps; $('#fFrom').value = S.f.from; $('#fTo').value = S.f.to;
  $('#fMotion').checked = !!S.f.motion; $('#fNoExif').checked = !!S.f.noexif; $('#fNoPrev').checked = !!S.f.noprev;
  syncNoPreview();
  const n = Object.values(S.f).filter(Boolean).length;
  $('#filtersBadge').textContent = n ? n : '';
  S.period = v.period || null;
  if (S.period && S.period.list) S.cal.level = 'years'; // a Ctrl choice from the calendar: listed under it
  else if (S.period) { S.cal.y = S.period.y; if (S.period.m) S.cal.m = S.period.m; S.cal.level = S.period.m ? 'days' : 'months'; }
  S.dirty = allDirty();
  setView('photos'); // draws the grid (everything is marked to be drawn again)
  $('#photoScroll').scrollTop = 0;
  S.smartOpen = { name: a.name, key: JSON.stringify(currentView()) };
  // AI album: the matches are still on their way from the server, so there is no number yet
  toast(aiActive() && S.aiQ !== S.qRaw ? t('Album „{0}”', a.name) : t('Album „{0}”', a.name) + ': ' + plikow(S.list.length));
}

async function loadSmart() {
  try { smartList = await api('/api/smart'); } catch { smartList = []; }
}

function renderSmartPop() {
  const pop = $('#smartPop');
  pop.innerHTML = `<div class="sm-h">${esc(t('Albumy inteligentne'))} <small>— ${esc(t('zapisane widoki, które same się aktualizują'))}</small></div>`
    + (smartList.length
      ? smartList.map((a) => `<div class="sm-r"><button class="sm-open" data-open="${esc(a.id)}"><b>${esc(a.name)}</b><span>${(n => (n == null ? '✨' : nf.format(n)))(viewCount(a.view))}</span><small>${esc(viewText(a.view))}</small></button><button class="sm-del" data-del="${esc(a.id)}" title="${esc(t('Usuń album (zdjęcia zostają)'))}">✕</button></div>`).join('')
      : `<p class="muted">${esc(t('Nie masz jeszcze albumów. Ustaw filtry (rodzaj, ulubione, wyszukiwanie, aparat, daty, okres w kalendarzu albo obszar z mapy) i zapisz widok.'))}</p>`)
    + `<div class="sm-cur muted">${esc(t('Obecny widok: {0}', viewText(currentView())))}</div>`
    + `<button class="primary" id="smartSave">＋ ${esc(t('Zapisz obecny widok jako album…'))}</button>`;
}

async function saveSmart() {
  const v = currentView();
  const key = JSON.stringify(v);
  // the album opened last is offered as the name only while the view is still the one it showed
  if (S.smartOpen && S.smartOpen.key !== key) S.smartOpen = null;
  const n = viewCount(v);
  let input = null;
  const shown = dialog({
    title: '✦ ' + t('Nowy album inteligentny'),
    body: `<p>${n == null ? esc(t('Album pokaże zawsze aktualne zdjęcia pasujące do widoku. Pliki nie są kopiowane.'))
      : t('Album pokaże zawsze aktualne zdjęcia pasujące do widoku (teraz: {0}). Pliki nie są kopiowane.', `<b>${plikow(n)}</b>`)}</p>
      <p class="muted">${esc(viewText(v))}</p>
      <label class="field">${esc(t('Nazwa'))}<input type="text" id="smName" maxlength="80" spellcheck="false"></label>`,
    buttons: [{ label: t('Anuluj'), value: false }, { label: t('Zapisz'), value: true, primary: true }],
    init: (body) => {
      input = body.querySelector('#smName');
      input.value = S.smartOpen ? S.smartOpen.name : viewText(v).slice(0, 60);
      input.focus();
      input.select();
    },
  });
  if (!(await shown) || !input) return;
  const name = input.value.trim();
  if (!name) return;
  // the server replaces an album with the same name (any letter case): ask first
  const lower = name.toLocaleLowerCase();
  const old = smartList.find((a) => a.name.toLocaleLowerCase() === lower);
  if (old && !(await dialog({
    title: t('Zastąpić album?'),
    body: `<p>${esc(t('Album „{0}” już istnieje — zastąpić go obecnym widokiem?', old.name))}</p><p class="muted">${esc(viewText(v))}</p>`,
    buttons: [{ label: t('Anuluj'), value: false }, { label: t('Zastąp'), value: true, danger: true }],
  }))) return;
  try { await post('/api/smart', { name, view: v }); } catch (err) { showError(err); return; }
  await loadSmart();
  S.smartOpen = { name, key };
  toast(t('Zapisano album „{0}”', name));
}

$('#smartBtn').addEventListener('click', async (e) => {
  e.stopPropagation();
  const pop = $('#smartPop');
  if (!pop.hidden) { pop.hidden = true; return; }
  closePops(pop); // one popover at a time
  await loadSmart();
  renderSmartPop();
  pop.hidden = false;
});
$('#smartPop').addEventListener('click', async (e) => {
  e.stopPropagation();
  const open = e.target.closest('[data-open]');
  if (open) { $('#smartPop').hidden = true; const a = smartList.find((x) => x.id === open.dataset.open); if (a) openSmart(a); return; }
  const del = e.target.closest('[data-del]');
  if (del) {
    const a = smartList.find((x) => x.id === del.dataset.del);
    if (!a || !(await dialog({ title: t('Usunąć album?'), body: `<p>${esc(t('Album „{0}” zniknie z listy. Zdjęcia nie są zmieniane.', a.name))}</p>`, buttons: [{ label: t('Anuluj'), value: false }, { label: t('Usuń album'), value: true, danger: true }] }))) return;
    try { await post('/api/smart/delete', { id: a.id }); } catch (err) { showError(err); return; }
    await loadSmart();
    renderSmartPop();
    return;
  }
  if (e.target.id === 'smartSave') { $('#smartPop').hidden = true; saveSmart(); }
});
document.addEventListener('click', (e) => { if (!e.target.closest('#smartAnchor')) $('#smartPop').hidden = true; });
