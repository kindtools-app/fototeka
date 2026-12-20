'use strict';
// Personalizacja (button with sliders next to ⚙): the user hides parts of Fototeka they never use. Nothing is deleted
// and nothing stops working in the background (the device backup goes on with "Urządzenia" hidden); the parts are only
// not shown. Two ways to choose, both changing the same setting (pref 'hidden'): a list of switches and a picture of
// the window where each part is clicked. Each part has its own colour, the same on its switch and on its frame.

const PERS = [
  { id: 'search', c: '#2f6fed', label: t('Wyszukiwarka'), sub: t('pole „Szukaj” na pasku') },
  { id: 'ai', c: '#d1a700', label: t('Przycisk ✨ AI'), sub: t('wyszukiwanie po tym, co jest na zdjęciu') },
  { id: 'filters', c: '#65a30d', label: t('Filtry'), sub: t('aparat, lokalizacja, daty') },
  { id: 'albums', c: '#a0522d', label: t('Albumy'), sub: t('albumy inteligentne (zapisane widoki)') },
  { id: 'favs', c: '#be185d', label: t('Ulubione'), sub: t('przycisk ♥ pokazujący tylko ulubione') },
  { id: 'order', c: '#0d9488', label: t('Kolejność'), sub: t('przyciski Najnowsze, Najstarsze') },
  { id: 'grouping', c: '#475569', label: t('Grupowanie'), sub: t('przyciski Auto, Lata, Miesiące, Bez grup') },
  { id: 'zoom', c: '#6366f1', label: t('Suwak wielkości zdjęć'), sub: t('ukryty: powiększaj Ctrl + kółkiem myszy') },
  { id: 'slideshow', c: '#e0479e', label: t('Pokaz slajdów'), sub: t('przycisk ▶ na pasku') },
  { id: 'sidecal', c: '#1aa37a', label: t('Kalendarz po lewej') },
  { id: 'tabcal', c: '#f39c12', label: t('Zakładka Kalendarz') },
  { id: 'tabdups', c: '#8e44ad', label: t('Zakładka Duplikaty') },
  { id: 'tabmap', c: '#e74c3c', label: t('Zakładka Mapa ciepła') },
  { id: 'devices', c: '#16a2c4', label: t('Urządzenia'), sub: t('przycisk na górze; automatyczny backup działa też, gdy jest ukryty') },
];
// "Prosty" (user 2026-12-20): photos, search and the left calendar; no AI, filters, favourites, albums, order,
// grouping, the tile size slider, slideshow, duplicates, heat map, calendar tab or devices
const PERS_SIMPLE = ['ai', 'filters', 'favs', 'albums', 'order', 'grouping', 'zoom', 'slideshow', 'tabcal', 'tabdups', 'tabmap', 'devices'];
const PERS_TAB = { cal: 'tabcal', dups: 'tabdups', map: 'tabmap' };

function persHidden() {
  const v = pref('hidden', []);
  return new Set(Array.isArray(v) ? v.filter((id) => PERS.some((p) => p.id === id)) : []);
}
/** A view whose tab is hidden is not opened (setView shows Zdjęcia instead). */
function persTabHidden(view) { return !!PERS_TAB[view] && persHidden().has(PERS_TAB[view]); }

function persApply() {
  const h = persHidden();
  for (const p of PERS) document.body.classList.toggle('hide-' + p.id, h.has(p.id));
  // nothing hidden may keep working on the photos: a search typed before, a period picked in the calendar
  if (h.has('search') && $('#q').value) {
    $('#q').value = ''; setQuery('');
    if (S.view === 'photos') renderPhotos(); else S.dirty.photos = true;
  }
  if (h.has('ai') && S.ai) { S.ai = false; setPref('ai', false); aiSwitched(); }
  if (h.has('filters') && Object.values(S.f || {}).some(Boolean)) {
    resetFilters();
    if (S.view === 'photos') renderPhotos(); else S.dirty.photos = true;
  }
  if (h.has('filters')) $('#filtersPop').hidden = true;
  if (h.has('albums')) $('#smartPop').hidden = true;
  if (h.has('favs') && S.favOnly) $('#favBtn').click(); // hidden = all photos, not only favourites
  if (h.has('order') && S.order !== 'desc') $('#orderSeg [data-order="desc"]').click(); // hidden = newest first
  if (h.has('grouping') && S.group !== 'auto') $('#groupSeg [data-group="auto"]').click(); // hidden = the usual Auto
  if (h.has('sidecal') && S.period) calClear();
  if (h.has('slideshow')) $('#ssPop').hidden = true;
  if (persTabHidden(S.view)) setView('photos');
}

function persSet(hidden) {
  setPref('hidden', [...hidden]);
  persApply();
}

// the picture of the window: [left, top, width, height] in % of the picture; no id = always shown (grey)
const PERS_PIC = [
  { box: [1, 3, 11, 9], text: 'Fototeka' },
  { box: [13, 3, 12, 9], text: () => t('⟳ Odśwież') },
  { id: 'devices', box: [26, 3, 15, 9], text: () => t('Urządzenia') },
  { box: [50, 3, 10, 9], text: () => t('Zdjęcia') },
  { id: 'tabdups', box: [61, 3, 12, 9], text: () => t('Duplikaty') },
  { id: 'tabmap', box: [74, 3, 13, 9], text: () => t('Mapa ciepła') },
  { id: 'tabcal', box: [88, 3, 11, 9], text: () => t('Kalendarz') },
  { id: 'sidecal', box: [1, 16, 20, 81], text: () => t('Kalendarz po lewej') },
  { id: 'search', box: [23, 16, 22, 10], text: () => t('Wyszukiwarka') },
  { id: 'ai', box: [46, 16, 8, 10], text: '✨ AI' },
  { id: 'filters', box: [55, 16, 10, 10], text: () => t('Filtry') },
  { id: 'albums', box: [66, 16, 11, 10], text: () => t('Albumy') },
  { id: 'slideshow', box: [78, 16, 21, 10], text: () => '▶ ' + t('Pokaz slajdów') },
  { id: 'grouping', box: [23, 29, 30, 9], text: () => t('Grupowanie') },
  { id: 'order', box: [54, 29, 16, 9], text: () => t('Kolejność') },
  { id: 'favs', box: [71, 29, 15, 9], text: () => '♥ ' + t('Ulubione') },
  { id: 'zoom', box: [87, 29, 12, 9], text: '▫ ━●━ ◻' },
  { box: [23, 41, 76, 56], text: () => t('zdjęcia (zawsze widoczne)') },
];

function persBody() {
  // one line per part (the short description is the tooltip), so the whole list fits without scrolling
  const rows = PERS.map((p) => `<label class="switch pers-row" style="--c:${p.c}"${p.sub ? ` title="${esc(p.sub)}"` : ''}><span class="pers-bar"></span>`
    + `<input type="checkbox" data-id="${p.id}"><span><b>${esc(p.label)}</b></span></label>`).join('');
  const boxes = PERS_PIC.map((b) => {
    const [l, tp, w, h] = b.box, pos = `left:${l}%;top:${tp}%;width:${w}%;height:${h}%`;
    const text = esc(typeof b.text === 'function' ? b.text() : b.text);
    if (!b.id) return `<div class="pers-box fixed" style="${pos}">${text}</div>`;
    const c = PERS.find((p) => p.id === b.id).c;
    return `<button type="button" class="pers-box" data-id="${b.id}" style="${pos};--c:${c}">${text}</button>`;
  }).join('');
  return `<div class="pers"><div class="pers-presets"><span class="muted">${esc(t('Zestaw:'))}</span>`
    + `<button type="button" data-preset="all">${esc(t('Wszystko'))}</button>`
    + `<button type="button" data-preset="simple">${esc(t('Prosty'))}</button>`
    + `<span class="pers-custom">${esc(t('Własny'))}</span>`
    + `<span class="muted pers-note">${esc(t('Ukrycie niczego nie kasuje. Backup z urządzeń działa dalej. Ustawień ⚙ nie da się ukryć.'))}</span></div>`
    + `<div class="pers-cols"><div class="pers-list"><div class="pers-h">${esc(t('Lista'))}</div>${rows}</div>`
    + `<div class="pers-picwrap"><div class="pers-h">${esc(t('Obrazek: kliknij element, żeby go ukryć lub pokazać'))}</div>`
    + `<div class="pers-pic">${boxes}</div>`
    + `<div class="muted pers-legend">${esc(t('Kolor ramki = kolor przełącznika na liście. Pełna ramka: widoczne, przerywana: ukryte, szara: zawsze widoczne.'))}</div></div></div></div>`;
}

function persRefresh(body) {
  const h = persHidden();
  for (const i of body.querySelectorAll('input[data-id]')) i.checked = !h.has(i.dataset.id);
  for (const b of body.querySelectorAll('.pers-box[data-id]')) {
    b.classList.toggle('off', h.has(b.dataset.id));
    b.setAttribute('aria-pressed', String(!h.has(b.dataset.id)));
  }
  const key = [...h].sort().join(), simple = [...PERS_SIMPLE].sort().join();
  const preset = !h.size ? 'all' : key === simple ? 'simple' : '';
  for (const b of body.querySelectorAll('[data-preset]')) b.classList.toggle('primary', b.dataset.preset === preset);
  body.querySelector('.pers-custom').classList.toggle('on', !preset);
}

async function openPersonalize() {
  if (typeof settingsOpen === 'function' && settingsOpen()) closeSettings();
  const box = $('#modal .modal-box');
  await dialog({
    title: t('Personalizacja'),
    body: persBody(),
    buttons: [{ label: t('Gotowe'), value: true, primary: true }],
    init(modalBody) {
      // listeners go on this window's own wrapper (new each time), never on #modalBody, which stays: there they
      // piled up with every opening and a click toggled twice (back) on every second opening
      const body = modalBody.querySelector('.pers');
      box.classList.add('pers-modal');
      persRefresh(body);
      const toggle = (id) => {
        const h = persHidden();
        if (h.has(id)) h.delete(id); else h.add(id);
        persSet(h);
        persRefresh(body);
      };
      body.addEventListener('change', (e) => { const id = e.target.dataset && e.target.dataset.id; if (id) toggle(id); });
      body.addEventListener('click', (e) => {
        const b = e.target.closest('.pers-box[data-id]');
        if (b) { toggle(b.dataset.id); return; }
        const p = e.target.closest('[data-preset]');
        if (p) { persSet(new Set(p.dataset.preset === 'simple' ? PERS_SIMPLE : [])); persRefresh(body); }
      });
    },
  });
  box.classList.remove('pers-modal');
}

$('#persBtn').addEventListener('click', openPersonalize);
persApply();
