'use strict';

// ---------------------------------------------------------------- albums: a folder with copies of favourite / selected photos
// "📁 Utwórz album" next to ♥ Ulubione (all favourites) and "📁 Album…" in the selection bar (selected photos).
// The folder goes to "Albumy" on the exe's drive by default; an existing album with the same name gets the new photos added.

function today() {
  const d = new Date();
  return `${d.getFullYear()}-${pad2(d.getMonth() + 1)}-${pad2(d.getDate())}`;
}
// "Pozostały 1 plik nie został skopiowany" / "Pozostałe 2 pliki nie zostały…" / "Pozostałych 5 plików nie zostało…"
const albumNotCopied = (n) => t('{0} {1} {2}', plural(n, 'Pozostały', 'Pozostałe', 'Pozostałych'), plikow(n),
  plural(n, 'nie został skopiowany', 'nie zostały skopiowane', 'nie zostało skopiowanych'));

function updateAlbumBtn() {
  const n = S.photos.filter((p) => p.f && kindOk(p)).length;
  const b = $('#albumBtn');
  b.hidden = !S.favOnly || !n;
  b.title = t('Skopiuj ulubione widoczne w siatce do nowego folderu (albumu)');
}

async function createAlbum(items, what) {
  if (!items.length) return;
  let info;
  try { info = await api('/api/album/info'); } catch (err) { showError(err); return; }
  let parent = info.parent;
  let albums = info.albums || [];
  let free = info.free;

  const fav = t('Ulubione');
  const nextNumbered = () => { let i = 1; while (albums.includes(`${fav} ${i}`)) i++; return `${fav} ${i}`; };
  const presets = () => [`${fav} ${today()}`, nextNumbered(), fav];
  const bytes = items.reduce((a, p) => a + p.s, 0);
  const size = fmtSize(bytes);

  const render = () => {
    $('#alParent').textContent = parent;
    // a copy that does not fit would fill the disk (the Desktop is usually on C:)
    const warn = free != null && bytes > free - 500e6;
    $('#alFree').textContent = free == null ? '' : t('wolne miejsce: {0}', fmtSize(free)) + (warn ? ' — ' + t('album się nie zmieści, wybierz inne miejsce (Zmień…)') : '');
    $('#alFree').classList.toggle('warn', warn);
    $('#alPresets').innerHTML = presets().map((n) => `<button type="button" class="chip-btn" data-name="${esc(n)}">${esc(n)}</button>`).join('');
    $('#alExisting').innerHTML = albums.length
      ? esc(t('Istniejące albumy (kliknij, aby dopisać):')) + ' ' + albums.slice(0, 12).map((n) => `<button type="button" class="chip-btn" data-name="${esc(n)}">${esc(n)}</button>`).join('')
      : '';
    hint();
  };
  const hint = () => {
    const name = $('#alName').value.trim();
    $('#alHint').textContent = albums.includes(name)
      ? t('Ten album już istnieje — nowe zdjęcia zostaną do niego dopisane (te same pliki nie będą kopiowane drugi raz).')
      : name ? t('Powstanie folder: {0}', `${parent}\\${name}`) : '';
  };

  const n = items.length;
  let input = null;
  // #modalBody is shared by all dialogs: the handler is removed again when this one closes
  const onClick = async (e) => {
    const chip = e.target.closest('[data-name]');
    if (chip) { input.value = chip.dataset.name; hint(); input.focus(); return; }
    if (e.target.id === 'alPick') {
      let r;
      try { r = await post('/api/pickdest'); } catch (err) { showError(err); return; }
      if (!r.path) return;
      parent = r.path;
      try { const i2 = await api('/api/album/info?parent=' + encodeURIComponent(parent)); albums = i2.albums || []; free = i2.free; } catch { albums = []; free = null; }
      render();
    }
  };
  const shown = dialog({
    title: '📁 ' + t('Utwórz album'),
    init: (body) => {
      input = body.querySelector('#alName');
      input.value = presets()[0];
      render();
      input.addEventListener('input', hint);
      body.addEventListener('click', onClick);
      input.focus();
      input.select();
    },
    body: `<p>${t('{0}: {1} ({2}) {3} {4} do nowego folderu. Oryginały zostają na miejscu.', esc(what), `<b>${plikow(n)}</b>`, size, plural(n, 'zostanie', 'zostaną', 'zostanie'), `<b>${plural(n, 'skopiowany', 'skopiowane', 'skopiowanych')}</b>`)}</p>
      <label class="field">${esc(t('Nazwa albumu'))}<input type="text" id="alName" maxlength="100" spellcheck="false"></label>
      <div class="al-row" id="alPresets"></div>
      <div class="al-row muted" id="alExisting"></div>
      <p class="al-loc">${esc(t('Miejsce:'))} <b id="alParent"></b> <button type="button" id="alPick">${esc(t('Zmień…'))}</button><br><small id="alFree" class="muted"></small></p>
      <p class="muted" id="alHint"></p>`,
    buttons: [{ label: t('Anuluj'), value: false }, { label: t('Utwórz album'), value: true, primary: true }],
  });
  const ok = await shown;
  $('#modalBody').removeEventListener('click', onClick);
  if (!ok || !input) return;

  const name = input.value.trim();
  if (!name) { toast(t('Podaj nazwę albumu.')); return; }
  let job;
  try { job = (await post('/api/album', { ids: items.map((p) => p.id), name, parent })).job; } catch (err) { showError(err); return; }
  const res = await jobProgress('📁 ' + t('Album „{0}”', name), job);
  if (!res) return;
  const parts = [t('Skopiowano: {0}', `<b>${plikow(res.copied)}</b>`)];
  if (res.skipped) parts.push(esc(t('już były w albumie: {0}', plikow(res.skipped))));
  const title = res.error ? t('Nie udało się utworzyć albumu')
    : res.cancelled ? t('Kopiowanie przerwane') : res.existed ? t('Album uzupełniony') : t('Album gotowy');
  const note = res.error ? `<p>${esc(res.error)}</p>`
    : res.cancelled ? `<p class="muted">${esc(t('{0}; skopiowane zostają w albumie.', albumNotCopied(res.total - res.processed)))}</p>` : '';
  const open = await dialog({
    title,
    body: `<p>${parts.join(' · ')}</p>${note}${res.path ? `<p class="muted">${esc(res.path)}</p>` : ''}${failedList(res.failed)}`,
    buttons: res.path && (res.copied || res.skipped)
      ? [{ label: t('Zamknij'), value: false }, { label: t('Otwórz folder'), value: true, primary: true }]
      : [{ label: t('Zamknij'), value: false, primary: true }],
  });
  if (open) fire('/api/album/open', { path: res.path });
}

// exactly what the grid shows (favourites filter on, plus kind / search / period): what you see is what gets copied
$('#albumBtn').addEventListener('click', () => createAlbum(S.list.slice(), S.kind === 'all' ? t('Ulubione') : t('Widoczne ulubione')));
$('#selAlbum').addEventListener('click', () => createAlbum(selectedItems(), t('Zaznaczone')));
