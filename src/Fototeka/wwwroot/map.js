'use strict';

// ---------------------------------------------------------------- map heatmap
let map = null, heatLayer = null, clusterLayer = null, mapFitted = false;

// leaflet.heat redraws on every move / resize of the map and throws (getImageData, width 0) when the map has no size:
// tab hidden, window minimized or being resized. Skip that redraw; the next one with a real size draws the heatmap.
if (typeof L !== 'undefined' && L.HeatLayer) {
  const redraw = L.HeatLayer.prototype._redraw;
  L.HeatLayer.prototype._redraw = function () {
    const size = this._map && this._map.getSize();
    if (size && size.x > 0 && size.y > 0) return redraw.call(this);
  };
}

function renderMap() {
  const empty = $('#mapEmpty');
  if (typeof L === 'undefined') {
    empty.hidden = false;
    empty.textContent = t('Nie udało się załadować biblioteki mapy (brak internetu?).');
    return;
  }
  const gps = S.photos.filter((p) => p.la != null);
  const years = [...new Set(gps.map((p) => p.y))].sort((a, b) => b - a);
  const sel = $('#mapYear');
  const prev = sel.value;
  sel.innerHTML = `<option value="">${esc(t('Wszystkie'))}</option>` + years.map((y) => `<option>${y}</option>`).join('');
  if (years.includes(+prev)) sel.value = prev;

  if (!map) {
    map = L.map('map', {
      preferCanvas: true, worldCopyJump: true, zoomControl: true,
      // smoother zooming: quarter steps, a wheel notch zooms by half a level
      zoomSnap: 0.25, zoomDelta: 0.5, wheelPxPerZoomLevel: 110, wheelDebounceTime: 15,
    }).setView([52, 19], 5);
    // tiles come through the local server, which keeps them on disk (Tiles.cs)
    const tiles = IMG + '/api/tile/{z}/{x}/{y}?' + KEYQ;
    // backdrop: the same map 3 levels coarser (scaled up) under the real one, so zooming out or panning
    // shows a slightly blurred map at once instead of empty fields while the detailed tiles load
    // It loads 1.5 screens around the view, enough for zooming out by two levels; under it a world
    // overview (zoom ≤ 3) catches anything faster.
    const Padded = L.TileLayer.extend({
      _getTiledPixelBounds(center) {
        const b = L.TileLayer.prototype._getTiledPixelBounds.call(this, center), pad = b.getSize().multiplyBy(1.5);
        return L.bounds(b.min.subtract(pad), b.max.add(pad));
      },
    });
    // updateWhenZooming: false — while the wheel keeps zooming, no tiles are fetched for the levels passed on the way
    L.tileLayer(tiles, { maxZoom: 19, maxNativeZoom: 3, updateWhenZooming: false }).addTo(map);
    const backdropZoom = () => Math.max(0, Math.floor(map.getZoom()) - 3);
    const backdrop = new Padded(tiles, { maxZoom: 19, maxNativeZoom: backdropZoom(), keepBuffer: 4, updateWhenZooming: false }).addTo(map);
    // the backdrop follows the zoom only once the zooming stops (a reload per wheel notch doubled the tile traffic)
    let backdropTimer = 0;
    map.on('zoomend', () => {
      clearTimeout(backdropTimer);
      backdropTimer = setTimeout(() => {
        const z = backdropZoom();
        if (z !== backdrop.options.maxNativeZoom) { backdrop.options.maxNativeZoom = z; backdrop.redraw(); }
      }, 450);
    });
    L.tileLayer(tiles, {
      maxZoom: 19, keepBuffer: 4, updateWhenZooming: false,
      attribution: '&copy; <a href="https://www.openstreetmap.org/copyright" target="_blank">OpenStreetMap</a>',
    }).addTo(map);
    // markers and the side panel (up to 400 thumbnails) are rebuilt once the map stands still, not after every step
    let refreshTimer = 0;
    map.on('moveend', () => { clearTimeout(refreshTimer); refreshTimer = setTimeout(refreshMapView, 120); });
  }
  map.invalidateSize();

  if (!gps.length) {
    empty.hidden = false;
    empty.textContent = S.photos.length
      ? t('Żadne zdjęcie nie ma współrzędnych GPS w EXIF.')
      : t('Najpierw wybierz folder ze zdjęciami.');
    $('#mapCount').textContent = '';
    mapPts = []; mapSideKey = '';
    if (heatLayer) { map.removeLayer(heatLayer); heatLayer = null; }
    refreshMapView();
    return;
  }
  empty.hidden = true;
  if (!S.mapKeepView) mapFitted = false;
  S.mapKeepView = false;
  drawMapLayers();
}

// The map's own choice of kinds (S.mapKind, switches like the Zdjęcia tab's, photos.js initKindSeg). A map area shown
// in the grid keeps it, so the counts match.
function mapPhotos() {
  const y = +$('#mapYear').value;
  return S.photos.filter((p) => p.la != null && (!y || p.y === y) && kindHas(S.mapKind, p));
}

function drawMapLayers() {
  if (!map) return;
  const pts = mapPhotos();
  const withGps = S.photos.filter((p) => p.la != null).length;
  $('#mapCount').textContent = t('{0} na mapie', countText(pts)) + ' · ' + t('GPS ma {0} z {1}', nf.format(withGps), nf.format(S.photos.length));

  if (heatLayer) { map.removeLayer(heatLayer); heatLayer = null; }

  mapPts = sortList(pts);
  // leaflet.heat throws when the map has no size yet (window being resized); thumbnails must still render
  if ($('#mapHeat').checked && L.heatLayer && map.getSize().x > 0) {
    try {
      heatLayer = L.heatLayer(pts.map((p) => [p.la, p.lo, 1]), {
        radius: 20, blur: 16, maxZoom: 8, max: 3, minOpacity: 0.4,
        gradient: { 0.2: '#2c7bb6', 0.4: '#00a6ca', 0.6: '#90eb9d', 0.8: '#f9d057', 1: '#d7191c' },
      }).addTo(map);
    } catch (err) { console.warn('heatmap', err); }
  }
  mapSideKey = '';
  if (!mapFitted && pts.length) {
    const b = L.latLngBounds(pts.map((p) => [p.la, p.lo]));
    map.fitBounds(b.pad(0.1), { maxZoom: 13 });
    mapFitted = true;
  }
  refreshMapView();
}

// ---- photo clusters: thumbnails on the map, grouped on a screen-pixel grid; zooming in splits the groups.
const MC_CELL = 76;   // grid cell (px) at the current zoom
const MC_SIZE = 58;   // marker thumbnail size (px)
const MC_MAXZOOM = 18;
let mapPts = [], mapClusters = [];

function refreshMapView() {
  if (!map) return;
  drawClusters();
  renderMapSide();
}

function clusterPhotos() {
  const z = map.getZoom();
  const b = map.getBounds().pad(0.3);
  const cells = new Map();
  for (const p of mapPts) {
    if (!b.contains([p.la, p.lo])) continue;
    const pt = map.project([p.la, p.lo], z);
    const key = Math.floor(pt.x / MC_CELL) + ':' + Math.floor(pt.y / MC_CELL);
    let c = cells.get(key);
    if (!c) cells.set(key, (c = { items: [], x: 0, y: 0 }));
    c.items.push(p); c.x += pt.x; c.y += pt.y;
  }
  // grid cells can split a tight group at a cell border: merge clusters whose markers would overlap
  const out = [];
  for (const c of [...cells.values()].sort((a, b) => b.items.length - a.items.length)) {
    const cx = c.x / c.items.length, cy = c.y / c.items.length;
    const near = out.find((o) => Math.abs(o.x / o.items.length - cx) < MC_SIZE && Math.abs(o.y / o.items.length - cy) < MC_SIZE);
    if (near) { near.items.push(...c.items); near.x += c.x; near.y += c.y; }
    else out.push(c);
  }
  for (const c of out) {
    c.ll = map.unproject([c.x / c.items.length, c.y / c.items.length], z);
    c.items = sortList(c.items);
  }
  return out;
}

function clusterIcon(c) {
  const p = c.items[0];
  const n = c.items.length;
  return L.divIcon({
    className: 'mc' + (n === 1 && p.v ? ' video' : ''),
    iconSize: [MC_SIZE, MC_SIZE],
    iconAnchor: [MC_SIZE / 2, MC_SIZE + 7],
    html: `<div class="mc-in"><img src="${thumbUrl(p)}" alt="" decoding="async"></div>`
      + (n > 1 ? `<span class="mc-n">${n > 999 ? Math.round(n / 1000) + 'k' : n}</span>` : '')
      + '<span class="mc-pin"></span>',
  });
}

function clusterTip(c) {
  const n = c.items.length;
  const first = c.items[0], last = c.items[n - 1];
  if (n === 1) return `<div class="mc-tiph"><b>${esc(first.n)}</b><br>${esc(fmtDate(first.t))}</div>`;
  const dates = [first.t, last.t].sort();
  const range = dates[0].slice(0, 10) === dates[1].slice(0, 10)
    ? fmtDate(dates[0], false)
    : `${fmtDate(dates[0], false)} – ${fmtDate(dates[1], false)}`;
  const shown = c.items.slice(0, 9);
  return `<div class="mc-tiph"><b>${countText(c.items)}</b> · ${esc(range)}</div>`
    + `<div class="mc-tipgrid">${shown.map((p) => `<img src="${thumbUrl(p)}" alt="">`).join('')}</div>`
    + (n > 9 ? `<div class="mc-tiph" style="margin:5px 0 0">${esc(t('kliknij, aby przybliżyć'))}</div>` : '');
}

function openCluster(c) {
  const n = c.items.length;
  if (n === 1) { openItem(c.items, 0); return; }
  const b = L.latLngBounds(c.items.map((p) => [p.la, p.lo]));
  const same = b.getNorthEast().distanceTo(b.getSouthWest()) < 5; // metres: same spot, zooming would not split it
  if (same || map.getZoom() >= MC_MAXZOOM) openItem(c.items, 0);
  else map.fitBounds(b, { padding: [70, 70], maxZoom: MC_MAXZOOM });
}

function drawClusters() {
  if (clusterLayer) { map.removeLayer(clusterLayer); clusterLayer = null; }
  mapClusters = [];
  if (!$('#mapPoints').checked || !mapPts.length) return;
  mapClusters = clusterPhotos();
  const tipH = 290; // approx. height of a 3×3 preview; near the top edge open it downwards instead
  clusterLayer = L.layerGroup(mapClusters.map((c) => {
    const down = map.latLngToContainerPoint(c.ll).y - MC_SIZE < tipH;
    return L.marker(c.ll, {
      icon: clusterIcon(c),
      riseOnHover: true,
      zIndexOffset: c.items.length,
    }).on('click', () => openCluster(c))
      .bindTooltip(() => clusterTip(c), {
        direction: down ? 'bottom' : 'top',
        offset: down ? [0, 4] : [0, -MC_SIZE - 8],
        className: 'mc-tip',
        opacity: 1,
      });
  })).addTo(map);
}

// ---- side panel: live thumbnails of the photos in the visible part of the map
const MAP_SIDE_MAX = 400;
let mapSideKey = '';

function renderMapSide() {
  const side = $('#mapSide');
  side.hidden = !$('#mapSideOn').checked;
  if (side.hidden) return;
  const b = map.getBounds();
  const list = mapPts.filter((p) => b.contains([p.la, p.lo]));
  const key = list.length + ':' + list.map((p) => p.id).join(',');
  if (key === mapSideKey) return;
  mapSideKey = key;
  $('#mapSideHead').innerHTML = list.length
    ? t('W widocznym obszarze: {0}', `<b>${countText(list)}</b>`)
    : esc(t('Brak zdjęć w widocznym obszarze.'));
  const grid = $('#mapSideGrid');
  grid.innerHTML = list.slice(0, MAP_SIDE_MAX).map((p, i) => `<div class="mt" data-i="${i}" title="${esc(p.n)} · ${esc(fmtDate(p.t))}">`
    + `<img loading="lazy" decoding="async" src="${thumbUrl(p)}" alt="">${p.v ? `<span class="vb">▶ ${fmtDur(p.du)}</span>` : ''}</div>`).join('')
    + (list.length > MAP_SIDE_MAX ? `<div class="more">… ${esc(t('i {0} więcej. Przybliż mapę albo użyj „Pokaż zdjęcia z widocznego obszaru”.', nf.format(list.length - MAP_SIDE_MAX)))}</div>` : '');
  grid.scrollTop = 0;
  grid._list = list;
}

let hiMarker = null;
function mapHighlight(p) {
  if (hiMarker) { map.removeLayer(hiMarker); hiMarker = null; }
  if (p) hiMarker = L.circleMarker([p.la, p.lo], { radius: 14, weight: 3, color: '#fff', fillColor: getComputedStyle(document.documentElement).getPropertyValue('--accent').trim() || '#60cdff', fillOpacity: 0.6, interactive: false }).addTo(map);
}
$('#mapSideGrid').addEventListener('click', (e) => {
  const el = e.target.closest('.mt');
  if (el) openItem(e.currentTarget._list, +el.dataset.i);
});
$('#mapSideGrid').addEventListener('mouseover', (e) => {
  const el = e.target.closest('.mt');
  mapHighlight(el ? e.currentTarget._list[+el.dataset.i] : null);
});
$('#mapSideGrid').addEventListener('mouseleave', () => mapHighlight(null));

$('#mapYear').addEventListener('change', () => { mapFitted = false; drawMapLayers(); });
$('#mapHeat').addEventListener('change', drawMapLayers);
$('#mapPoints').addEventListener('change', drawClusters);
$('#mapSideOn').addEventListener('change', () => { mapSideKey = ''; renderMapSide(); map && map.invalidateSize(); });
$('#mapArea').addEventListener('click', () => {
  if (!map) return;
  const b = map.getBounds();
  // the grid shows exactly what the map counted (photos.js switches the other filters off)
  applyMapFilter({ type: 'bounds', b: [b.getSouth(), b.getWest(), b.getNorth(), b.getEast()], year: +$('#mapYear').value || 0, kind: S.mapKind });
});

initKindSeg('#mapKindSeg', 'mapKind', drawMapLayers);

function showOnMap(p) {
  closeLightbox();
  S.mapKeepView = true;
  setView('map');
  if (map) { mapFitted = true; map.setView([p.la, p.lo], 15); }
}
