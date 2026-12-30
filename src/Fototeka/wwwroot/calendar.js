'use strict';

// ---------------------------------------------------------------- calendar heatmap
function renderCal() {
  const wrap = $('#calYears');
  const hours = $('#hourGrid');
  $('.cal-wrap').classList.toggle('none', !S.photos.length); // no photos at all: only the way to add them
  const all = gridItems(), items = calItems(all); // the same photos as in the grid a click opens
  calBarSync(foldEmpty(all)); // the filters they went through, each with ✕ (where.js)
  if (!S.photos.length) {
    wrap.innerHTML = `<div class="empty">${noPhotosHtml()}</div>`;
    hours.innerHTML = '';
    $('#calLegend').innerHTML = '';
    return;
  }
  if (!items.length) {
    wrap.innerHTML = `<div class="empty">${esc(t('Brak zdjęć dla tego wyboru.'))}</div>`;
    hours.innerHTML = '';
    $('#calLegend').innerHTML = '';
    return;
  }
  const days = new Map();
  const yearCount = new Map();
  for (const p of items) {
    days.set(p.day, (days.get(p.day) || 0) + 1);
    yearCount.set(p.y, (yearCount.get(p.y) || 0) + 1);
  }
  const max = Math.max(...days.values());

  $('#calLegend').innerHTML = `<span>${et('mniej')}</span>` + [0, 1, 2, 3, 4].map((l) => `<div class="cell l${l}"></div>`).join('') + `<span>${et('więcej')}</span>`;

  // weekday x hour matrix (EXIF only — file dates are not meaningful for this)
  const mat = Array.from({ length: 7 }, () => new Array(24).fill(0));
  for (const p of items) {
    if (!p.e) continue;
    const wd = (new Date(p.y, p.m - 1, +p.t.slice(8, 10)).getDay() + 6) % 7;
    mat[wd][+p.t.slice(11, 13)]++;
  }
  const hmax = Math.max(1, ...mat.flat());
  const hh = ['<div></div>'];
  for (let h = 0; h < 24; h++) hh.push(`<div class="hl">${h % 3 === 0 ? h : ''}</div>`);
  for (let d = 0; d < 7; d++) {
    hh.push(`<div class="dl">${DAYS[d]}</div>`);
    for (let h = 0; h < 24; h++) {
      const c = mat[d][h];
      hh.push(`<div class="cell l${level(c, hmax)}" data-tip="${DAYS_FULL[d]}, ${h}:00–${h}:59 — ${plikow(c)}"></div>`);
    }
  }
  hours.className = 'hours';
  hours.innerHTML = hh.join('');

  const html = [];
  for (const y of [...yearCount.keys()].sort((a, b) => b - a)) {
    const jan1 = new Date(y, 0, 1);
    const off = (jan1.getDay() + 6) % 7;
    const cells = [];
    for (let m = 0; m < 12; m++) {
      const doy = Math.round((new Date(y, m, 1) - jan1) / 864e5);
      cells.push(`<div class="ml" style="grid-column:${Math.floor((doy + off) / 7) + 2}/span 4">${MONTHS_SHORT[m]}</div>`);
    }
    for (let d = 0; d < 7; d += 2) cells.push(`<div class="dl" style="grid-row:${d + 2}">${DAYS[d]}</div>`);
    for (let dt = new Date(y, 0, 1), doy = 0; dt.getFullYear() === y; dt.setDate(dt.getDate() + 1), doy++) {
      const key = `${y}-${pad2(dt.getMonth() + 1)}-${pad2(dt.getDate())}`;
      const c = days.get(key) || 0;
      const col = Math.floor((doy + off) / 7) + 2;
      const row = ((dt.getDay() + 6) % 7) + 2;
      const label = `${fmtDate(key + 'T00:00', false)} — ${plikow(c)}`; // photos and videos
      cells.push(`<div class="cell l${level(c, max)}" style="grid-column:${col};grid-row:${row}" data-tip="${label}"${c ? ` data-c="${key}"` : ''}></div>`);
    }
    html.push(`<div class="cal-year"><h3>${y}<small>${plikow(yearCount.get(y))}</small></h3><div class="cal">${cells.join('')}</div></div>`);
  }
  wrap.innerHTML = html.join('');
}

$('#calScroll').addEventListener('mousemove', (e) => {
  const c = e.target.closest('[data-tip]');
  if (c) showTip(e, c.dataset.tip); else hideTip();
});
$('#calScroll').addEventListener('mouseleave', hideTip);
$('#calYears').addEventListener('click', (e) => {
  const c = e.target.closest('[data-c]');
  if (c) {
    hideTip();
    const [y, m, d] = c.dataset.c.split('-').map(Number);
    setPeriod({ y, m, d }, 'days');
  }
});

// The keyboard scrolls the calendar at once, without a click in it first
document.addEventListener('keydown', (e) => {
  if (!viewKeys(e, 'cal')) return;
  const box = $('#calScroll'), page = box.clientHeight * 0.9;
  const by = { ArrowDown: 60, ArrowUp: -60, PageDown: page, PageUp: -page, Home: -box.scrollHeight, End: box.scrollHeight }[e.key];
  if (by == null) return;
  e.preventDefault();
  hideTip();
  box.scrollBy({ top: by });
});
