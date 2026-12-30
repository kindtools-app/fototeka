'use strict';

// ---------------------------------------------------------------- map heatmap
let mapHeatOn = pref('mapHeat', true) !== false;
let map = null, heatLayer = null, clusterLayer = null, mapFitted = false;

// The world repeats sideways on the map, and a photo is drawn once: in the copy of the world nearest to the middle of the
// view. So with the 180° line in view (Fiji, Samoa) the photos of both its sides are there.
const lngNear = (lo, mid) => lo + 360 * Math.round((mid - lo) / 360);
const mapLL = (p) => [p.la, lngNear(p.lo, map.getCenter().lng)];
/** The smallest area with all these photos: across the 180° line when that is the shorter way round.
 * mid: in the copy of the world nearest to this longitude. */
function mapBox(photos, mid = 0) {
  const lo = photos.map((p) => p.lo).sort((a, b) => a - b);
  let from = lo[0], gap = from + 360 - lo[lo.length - 1]; // the widest empty strip; the area begins behind it
  for (let i = 1; i < lo.length; i++) if (lo[i] - lo[i - 1] > gap) { gap = lo[i] - lo[i - 1]; from = lo[i]; }
  const width = 360 - gap, west = lngNear(from + width / 2, mid) - width / 2;
  let s = 90, n = -90;
  for (const p of photos) { s = Math.min(s, p.la); n = Math.max(n, p.la); }
  return L.latLngBounds([s, west], [n, west + width]);
}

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
    map.on('zoomstart', () => clearTimeout(refreshTimer)); // the next wheel step has begun: its own moveend follows
    // While the map zooms, Leaflet glides everything on it to its new place. A preview opened just then has no place yet
    // and used to fly in from the corner of the map: it is put in its place at once.
    map.on('tooltipopen', (e) => {
      const el = e.tooltip.getElement();
      if (!el) return;
      el.style.transition = 'none';
      void el.offsetWidth;
      el.style.transition = '';
    });
    // the open preview glides straight to where it will stay (this runs before the preview's own handler)
    map.on('zoomanim', (e) => {
      for (const m of clusterMarkers.values()) {
        if (!m.isTooltipOpen()) continue;
        const y = map.layerPointToContainerPoint(map._latLngToNewLayerPoint(m.getLatLng(), e.zoom, e.center)).y;
        Object.assign(m.getTooltip().options, tipPlace(y, m.getTooltip()));
      }
    });
  }
  map.invalidateSize();
  mapLostDraw();

  if (!gps.length) {
    empty.hidden = false;
    if (S.photos.length) empty.innerHTML = `<div class="empty-f"><b>${et('Tych plików nie da się pokazać na mapie')}</b><span>${esc(noPlaceWhy())}</span></div>`;
    else empty.innerHTML = noPhotosHtml();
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
  $('#mapCount').innerHTML = wholeLibrary() + ' · ' + esc(t('{0} na mapie', countText(pts)) + ' · ' + t('GPS ma {0} z {1}', nf.format(withGps), nf.format(S.photos.length)));

  if (heatLayer) { map.removeLayer(heatLayer); heatLayer = null; }

  mapPts = sortList(pts);
  // leaflet.heat throws when the map has no size yet (window being resized); thumbnails must still render
  if (mapHeatOn && L.heatLayer && map.getSize().x > 0) {
    try {
      heatLayer = L.heatLayer(heatPts(), {
        radius: 20, blur: 16, maxZoom: 8, max: 3, minOpacity: 0.4,
        gradient: { 0.2: '#2c7bb6', 0.4: '#00a6ca', 0.6: '#90eb9d', 0.8: '#f9d057', 1: '#d7191c' },
      }).addTo(map);
    } catch (err) { console.warn('heatmap', err); }
  }
  mapSideKey = '';
  if (!mapFitted && pts.length) {
    // all the photos of the chosen year (or all years) fit on the map. Leaflet ignores a move while the wheel's zoom runs:
    // then right after it, to the photos chosen by that time
    const fit = () => { if (mapPts.length) map.fitBounds(mapBox(mapPts).pad(0.1), { maxZoom: 13 }); };
    if (map._animatingZoom) map.once('moveend', fit); else fit();
    mapFitted = true;
  }
  refreshMapView();
}

// ---- photo clusters: thumbnails on the map, grouped on a screen-pixel grid; zooming in splits the groups.
const MC_CELL = 76;   // grid cell (px) at the current zoom
const MC_SIZE = 58;   // marker thumbnail size (px)
const MC_MAXZOOM = 18;
let mapPts = [], mapClusters = [];
let heatAt = []; // where the colours are now
const heatPts = () => (heatAt = mapPts.map((p) => [...mapLL(p), 1]));

function refreshMapView() {
  if (!map) return;
  // some photos are now nearer in another copy of the world
  if (heatLayer) { const was = heatAt; if (heatPts().some((x, i) => x[1] !== was[i][1])) heatLayer.setLatLngs(heatAt); }
  drawClusters();
  renderMapSide();
}

function clusterPhotos() {
  const z = map.getZoom();
  const b = map.getBounds().pad(0.3);
  const cells = new Map();
  for (const p of mapPts) {
    const ll = mapLL(p);
    if (!b.contains(ll)) continue;
    const pt = map.project(ll, z);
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
  const b = mapBox(c.items, c.ll.lng);
  const same = b.getNorthEast().distanceTo(b.getSouthWest()) < 5; // metres: same spot, zooming would not split it
  if (same || map.getZoom() >= MC_MAXZOOM) openItem(c.items, 0);
  else map.fitBounds(b, { padding: [70, 70], maxZoom: MC_MAXZOOM });
}

// A group with the same photos as before keeps its marker, and with it the preview open over it: a new marker after
// every zoom step made the preview under the cursor close and open again.
let clusterMarkers = new Map(); // photos of the group → marker
const TIP_H = 290;    // approx. height of a 3×3 preview; near the top edge it opens downwards instead
// where the preview of a group goes; y = the group's place on the map, tip = its preview if it is open
function tipPlace(y, tip) {
  if (!tip) {
    const down = y - MC_SIZE < TIP_H;
    return { direction: down ? 'bottom' : 'top', offset: L.point(down ? [0, 4] : [0, -MC_SIZE - 8]) };
  }
  // An open preview keeps its side: a group near the limit made it jump from below to above and back while zooming.
  // When the edge of the map would cut it, it slides over the thumbnail a little (up to its size), as far as needed.
  const down = tip.options.direction === 'bottom';
  const h = tip.getElement().offsetHeight + 12;
  const cut = down ? y + 4 + h - map.getSize().y : h - (y - MC_SIZE - 8);
  if (!down && cut > MC_SIZE) return tipPlace(y);
  const slide = Math.min(Math.max(cut, 0), MC_SIZE);
  return { direction: tip.options.direction, offset: L.point(0, down ? 4 - slide : -MC_SIZE - 8 + slide) };
}
function drawClusters() {
  const old = clusterMarkers;
  clusterMarkers = new Map();
  mapClusters = mapPts.length ? clusterPhotos() : [];
  if (!clusterLayer) clusterLayer = L.layerGroup().addTo(map);
  const fresh = [];
  for (const c of mapClusters) {
    const key = thumbUrl(c.items[0]) + c.items.map((p) => p.id).join(',');
    const y = map.latLngToContainerPoint(c.ll).y;
    let m = old.get(key);
    if (m) {
      old.delete(key);
      Object.assign(m.getTooltip().options, tipPlace(y, m.isTooltipOpen() ? m.getTooltip() : null));
      m.setLatLng(c.ll); // moves its preview too
    } else {
      m = L.marker(c.ll, { icon: clusterIcon(c), riseOnHover: true, zIndexOffset: c.items.length })
        .on('click', () => openCluster(m.group))
        .bindTooltip(() => clusterTip(m.group), { ...tipPlace(y), className: 'mc-tip', opacity: 1 });
      fresh.push(m);
    }
    m.group = c; // the photos may be fresh objects after a reload of the library
    clusterMarkers.set(key, m);
  }
  for (const m of old.values()) clusterLayer.removeLayer(m);
  for (const m of fresh) clusterLayer.addLayer(m);
}

// ---- side panel: live thumbnails of the photos in the visible part of the map
const MAP_SIDE_MAX = 400;
let mapSideKey = '';

function renderMapSide() {
  const b = map.getBounds();
  const list = mapPts.filter((p) => b.contains(mapLL(p)));
  const key = list.length + ':' + list.map((p) => p.id).join(',');
  if (key === mapSideKey) return;
  mapSideKey = key;
  $('#mapSideHead').innerHTML = list.length
    ? t('W widocznym obszarze: {0}', `<b>${countText(list)}</b>`)
    : esc(t('Brak zdjęć w widocznym obszarze.'));
  const grid = $('#mapSideGrid');
  grid.innerHTML = list.slice(0, MAP_SIDE_MAX).map((p, i) => `<div class="mt${p.v ? ' video' : ''}" data-i="${i}" title="${esc(p.n)} · ${esc(fmtDate(p.t))}">`
    + `<img loading="lazy" decoding="async" src="${thumbUrl(p)}" alt=""></div>`).join('')
    + (list.length > MAP_SIDE_MAX ? `<div class="more">… ${esc(t('i {0} więcej. Przybliż mapę albo użyj „Pokaż zdjęcia z widocznego obszaru”.', nf.format(list.length - MAP_SIDE_MAX)))}</div>` : '');
  grid.scrollTop = 0;
  grid._list = list;
}

let hiMarker = null;
function mapHighlight(p) {
  if (hiMarker) { map.removeLayer(hiMarker); hiMarker = null; }
  if (p) hiMarker = L.circleMarker(mapLL(p), { radius: 14, weight: 3, color: '#fff', fillColor: getComputedStyle(document.documentElement).getPropertyValue('--accent').trim() || '#60cdff', fillOpacity: 0.6, interactive: false }).addTo(map);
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

$('#mapYear').addEventListener('change', () => { mapFitted = false; mapChoice(); });
// the colours: a button on the map itself, pressed while they are on; remembered, also after a restart
function mapHeatSync() {
  $('#mapHeat').classList.toggle('on', mapHeatOn);
  $('#mapHeat').setAttribute('aria-pressed', mapHeatOn);
}
$('#mapHeat').addEventListener('click', () => {
  setPref('mapHeat', mapHeatOn = !mapHeatOn);
  mapHeatSync();
  drawMapLayers();
});
mapHeatSync();
$('#mapArea').addEventListener('click', () => {
  if (!map) return;
  const b = map.getBounds();
  openArea({ b: [b.getSouth(), b.getWest(), b.getNorth(), b.getEast()], year: +$('#mapYear').value || 0, kind: S.mapKind }); // picked.js
});

const syncMapKind = initKindSeg('#mapKindSeg', 'mapKind', mapChoice);

// ---- "Pokaż na mapie" of a photo that the year or the kinds chosen on the map hide: the map would show nothing there.
// A message in its place says why and offers to show everything; the map's own choice changes only on a click.
// The same place says it when nothing of the chosen kinds and year has a location: an empty map looks like a mistake.
let mapLost = null; // the id of that photo (0 is a photo too: the first one of the library)
const mapGoTo = (p) => { mapFitted = true; map.setView([p.la, p.lo], 15); };

function mapLostDraw() {
  const p = S.byId.get(mapLost), box = $('#mapLost');
  if (!p || p.la == null || mapPhotos().includes(p)) mapLost = null;
  const lost = mapLost != null;
  const [why, more] = lost ? [t('Tego zdjęcia nie ma teraz na mapie')] : mapNoneText();
  box.hidden = !why;
  $('#mapArea').disabled = !!why;
  $('#mapSide').classList.toggle('lost', !!why); // it lists what the covered map shows
  if (!why) return;
  const chosen = [$('#mapYear').value && t('rok {0}', $('#mapYear').value), kindText(S.mapKind) && t('tylko {0}', kindText(S.mapKind))].filter(Boolean).join(' · ');
  box.innerHTML = `<div class="empty-f"><b>${esc(why)}</b>${more ? `<span>${esc(more)}</span>` : ''}<span>${esc(t('Na mapie wybrano: {0}.', chosen))}</span>`
    + `<div><button type="button" class="primary">${et('Pokaż wszystkie lata i rodzaje')}</button></div></div>`;
}
const noPlaceWhy = () => t('Nie mają zapisanej lokalizacji (GPS). Telefon zapisuje ją tylko wtedy, gdy w ustawieniach aparatu jest włączona lokalizacja.');
/** Why the map is empty with the chosen year and kinds: [what, why]; [] when it is not, or no file at all has a location (#mapEmpty says that). */
function mapNoneText() {
  if (mapPhotos().length || !S.photos.some((p) => p.la != null)) return [];
  const y = +$('#mapYear').value;
  if (!S.photos.some((p) => (!y || p.y === y) && kindHas(S.mapKind, p))) return [t('W bibliotece nie ma takich plików')];
  return [S.mapKind === 'vid' ? t('Tych filmów nie da się pokazać na mapie')
    : S.mapKind === 'img' ? t('Tych zdjęć nie da się pokazać na mapie') : t('Tych plików nie da się pokazać na mapie'), noPlaceWhy()];
}
function mapLostOff() { if (mapLost != null) { mapLost = null; mapLostDraw(); } }
/** Another year or kind chosen on the map: the message goes, and the map shows the photo if it is there now. */
function mapChoice() {
  const p = S.byId.get(mapLost);
  mapLost = null;
  mapLostDraw();
  if (p && map) { if (mapPhotos().includes(p)) mapGoTo(p); else mapFitted = false; }
  drawMapLayers();
}
$('#mapLost').addEventListener('click', (e) => {
  if (!e.target.closest('button')) return;
  $('#mapYear').value = '';
  S.mapKind = 'all';
  syncMapKind();
  mapChoice();
});

function showOnMap(p) {
  closeLightbox();
  S.mapKeepView = true;
  mapLost = p.id;
  mapFitted = true; // no fitting to all photos first: while that zoom runs, Leaflet ignores the move to this one
  setView('map');
  if (!map) return;
  mapGoTo(p);
  mapLostDraw(); // the tab may have been drawn before
}

// Arrows move the map and + / - zoom it at once, without a click on it first (then Leaflet's own keys do the same)
document.addEventListener('keydown', (e) => {
  if (!map || !viewKeys(e, 'map') || $('#map').contains(document.activeElement)) return;
  const pan = { ArrowDown: [0, 80], ArrowUp: [0, -80], ArrowRight: [80, 0], ArrowLeft: [-80, 0] }[e.key];
  if (pan) map.panBy(pan);
  else if (e.key === '+' || e.key === '=') map.zoomIn();
  else if (e.key === '-') map.zoomOut();
  else return;
  e.preventDefault();
});
