'use strict';
// Settings (⚙ in the title bar): folders (library.js), tile shape, videos (photos.js: playerSel), language, support.

const setPanel = $('#setPanel'), setBack = $('#setBack');

/** Opens the panel; folders = scroll to the folder list (first start, nothing chosen yet). */
function openSettings(folders) {
  // while a new version waits, its section stands at the top (placed only now: it must not move under the user's hand)
  if (UPD && UPD.waiting) $('.set-body').prepend($('#setUpdates')); else $('#setUpdatesPlace').after($('#setUpdates'));
  if (setPanel.hidden) focusKeep('#setPanel');
  setPanel.hidden = setBack.hidden = false;
  if (!$('#setVer').textContent) api('/api/version').then((v) => { $('#setVer').textContent = `${v.product} ${v.version}`; }).catch(() => {});
  if (folders) $('#setFolders').scrollIntoView({ block: 'start' });
  $('#setClose').focus();
  cacheLoad();
}
function closeSettings() { if (setPanel.hidden) return; setPanel.hidden = setBack.hidden = true; focusBack('#setPanel'); }
const settingsOpen = () => !setPanel.hidden;

$('#setBtn').addEventListener('click', () => (settingsOpen() ? closeSettings() : openSettings(false)));
$('#setClose').addEventListener('click', closeSettings);
setBack.addEventListener('click', closeSettings);
document.addEventListener('keydown', (e) => {
  if (e.key === 'Escape' && settingsOpen() && !modalOpen()) { e.stopPropagation(); closeSettings(); }
}, true);

// tiles: proportions on = justified rows, off = squares
const shapeSw = $('#shapeSw');
shapeSw.checked = S.shape === 'ratio';
shapeSw.addEventListener('change', () => {
  S.shape = shapeSw.checked ? 'ratio' : 'square';
  setPref('shape', S.shape);
  vgridLayout(true);
});

// language: the server keeps the choice (its own messages and the reminder use it too); the page loads again
const langSel = $('#langSel');
langSel.innerHTML = `<option value="">${esc(t('Język systemu Windows'))}</option>`
  + LANGS.map((l) => `<option value="${l.code}">${esc(l.name)}</option>`).join('');
langSel.value = LANG_CHOICE;
langSel.addEventListener('change', async () => {
  try { await post('/api/lang', { lang: langSel.value }); } catch (err) { showError(err); return; }
  setPref('reopenSettings', true);
  location.replace(location.pathname);
});
if (pref('reopenSettings', false)) { setPref('reopenSettings', false); openSettings(false); }

$('#supportBtn').addEventListener('click', () => fire('/api/support'));

// AI model (photos.js: aiModelShow calls this on every change)
function aiModelCard() {
  const m = S.aiModel;
  if (!m) return;
  const dl = m.phase === 'downloading';
  $('#aiModelText').textContent = dl ? t('Pobieranie… {0}%', m.progress)
    : m.ready ? t('Pobrany ({0} MB). Wyszukiwanie działa bez internetu.', aiMB())
      : t('Nie pobrano. Model (ok. {0} MB) jest pobierany raz z GitHuba, gdy włączysz wyszukiwanie AI.', aiMB());
  $('#aiModelGet').hidden = dl || m.ready;
  $('#aiModelGet').textContent = t('Pobierz model ({0} MB)', aiMB());
  $('#aiModelStop').hidden = !dl;
  $('#aiModelDel').hidden = dl || !m.ready;
}
aiModelCard();
$('#aiModelGet').addEventListener('click', () => aiModelPost('/api/ai/model/download'));
$('#aiModelStop').addEventListener('click', () => aiModelPost('/api/ai/model/cancel'));
$('#aiModelDel').addEventListener('click', async () => {
  const go = await dialog({
    title: t('Usunąć model AI?'),
    body: `<p>${esc(t('Wyszukiwanie AI przestanie działać, dopóki nie pobierzesz modelu ponownie. Zdjęcia i ich indeks zostają.'))}</p>`,
    buttons: [{ label: t('Anuluj'), value: false, primary: true }, { label: t('Usuń model'), value: true, danger: true }],
  });
  if (go) aiModelPost('/api/ai/model/delete');
});

// Cache (CacheCleaner.cs): files Fototeka made itself and can make again; its size is counted each time Settings open
let CACHE = null;
function cacheShow(c) {
  CACHE = c;
  const all = c.thumbs + c.previews + c.map;
  $('#cacheSize').textContent = t('Zajmuje {0}', fmtSize(all));
  $('#cacheParts').textContent = t('Miniatury {0} · podglądy {1} · mapa {2}. Podglądy to większe obrazy zdjęć, które były już oglądane. Nieużywane od 30 dni znikają same, a Fototeka zrobi je znowu, gdy będą potrzebne.', fmtSize(c.thumbs), fmtSize(c.previews), fmtSize(c.map));
  $('#cacheClear').disabled = !all;
}
function cacheLoad() {
  api('/api/cache').then(cacheShow).catch(() => { $('#cacheSize').textContent = t('Nie udało się policzyć rozmiaru.'); });
}
$('#cacheClear').addEventListener('click', async () => {
  const go = await dialog({
    title: t('Wyczyścić pamięć podręczną?'),
    body: `<p>${esc(t('Zwolni się {0}. Twoje zdjęcia, albumy, ulubione i ustawienia zostają bez zmian.', fmtSize(CACHE.thumbs + CACHE.previews + CACHE.map)))}</p>`
      + `<p class="muted">${esc(t('Fototeka zrobi miniatury od nowa, gdy będziesz przeglądać zdjęcia, więc przez jakiś czas będą się pokazywać wolniej.'))}</p>`,
    buttons: [{ label: t('Anuluj'), value: false }, { label: t('Wyczyść'), value: true, primary: true }],
  });
  if (!go) return;
  $('#cacheClear').disabled = true;
  $('#cacheSize').textContent = t('Czyszczenie…');
  try { cacheShow(await post('/api/cache/clear')); } catch (err) { showError(err); cacheLoad(); }
});

// Updates (AppUpdates.cs): the exe from GitHub, installed here; the Store build only opens its page in the Store.
// The golden bell on ⚙ says that a new version waits; ⚙ then opens with it at the top.
let UPD = null, updTimer = 0;
const BELL = '<svg class="bell" viewBox="0 0 24 24" aria-hidden="true"><defs><linearGradient id="bellGold" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#ffe48a"/><stop offset=".55" stop-color="#f2bd35"/><stop offset="1" stop-color="#c98a12"/></linearGradient></defs>'
  + '<circle cx="12" cy="3" r="2" fill="#e0a522"/><path d="M12 3.2c-4.2 0-6.6 3-6.6 7v4.6L3.2 18v1.2h17.6V18l-2.2-3.2v-4.6c0-4-2.4-7-6.6-7z" fill="url(#bellGold)" stroke="#8a5c08" stroke-width=".8"/>'
  + '<circle cx="12" cy="21" r="2.2" fill="#d89a1c" stroke="#8a5c08" stroke-width=".6"/></svg>';
$('#updNew .set-row').insertAdjacentHTML('afterbegin', BELL);
const setBtnTitle = $('#setBtn').title;
function updBell(on) {
  const has = $('#setBtn .bell');
  if (on && !has) $('#setBtn').insertAdjacentHTML('beforeend', BELL); // swings as it appears
  else if (!on && has) has.remove();
  $('#setBtn').title = on ? t('Jest nowa wersja Fototeki. Kliknij, żeby zobaczyć') : setBtnTitle;
}
function updShow(st) {
  UPD = st;
  $('#setUpdates').hidden = !st.enabled;
  updBell(!!st.bell);
  if (!st.enabled) return;
  $('#updNew').hidden = !(st.store && st.waiting);
  $('#updLater').hidden = !st.bell;
  $('#updStoreHint').hidden = !st.store;
  for (const id of ['#updGitHint', '#updGitRow', '#updGitActs']) $(id).hidden = st.store;
  const busy = st.phase !== 'idle';
  $('#updAuto').checked = st.auto;
  $('#updStatus').textContent = st.phase === 'checking' ? t('Sprawdzanie…')
    : st.phase === 'downloading' ? t('Pobieranie… {0}%', st.progress)
    : st.phase === 'installing' ? t('Instalowanie…')
    : st.status === 'available' ? t('Dostępna jest wersja {0}.', st.version)
    : st.status === 'uptodate' ? t('Masz najnowszą wersję.')
    : st.status === 'failed' ? t('Nie udało się połączyć z GitHubem. Sprawdź połączenie z internetem i spróbuj ponownie.')
    : t('Sprawdź, czy na GitHubie jest nowsza wersja.');
  $('#updErr').hidden = !st.error;
  $('#updErr').textContent = st.error || '';
  const avail = st.status === 'available';
  $('#updInstall').hidden = !(avail && st.canInstall);
  $('#updSkip').hidden = !avail;
  $('#updPage').hidden = !(avail || st.error);
  for (const b of ['#updInstall', '#updCheck', '#updSkip']) $(b).disabled = busy;
  clearTimeout(updTimer);
  if (busy) updTimer = setTimeout(updLoad, 500); // follow the download
}
function updLoad() { return api('/api/update').then(updShow).catch(() => {}); }
async function updPost(path, data) {
  try { updShow(await post(path, data || {})); } catch (err) { showError(err); }
}
updLoad();
// found on an earlier day: the details needed to install it are asked for only now
$('#setBtn').addEventListener('click', () => { if (settingsOpen() && UPD && UPD.waiting && !UPD.store && UPD.status === 'none') updPost('/api/update/check'); });
$('#updStore').addEventListener('click', () => post('/api/update/store', {}).catch(showError));
$('#updLater').addEventListener('click', () => updPost('/api/update/skip'));
$('#updAuto').addEventListener('change', () => updPost('/api/update/auto', { on: $('#updAuto').checked }));
$('#updCheck').addEventListener('click', () => { $('#updStatus').textContent = t('Sprawdzanie…'); updPost('/api/update/check'); });
$('#updSkip').addEventListener('click', () => updPost('/api/update/skip'));
$('#updInstall').addEventListener('click', () => updPost('/api/update/install'));
$('#updPage').addEventListener('click', () => { if (UPD && UPD.page) post('/api/update/page', { url: UPD.page }).catch(showError); });
// from the app: an automatic check found a new version / this start finished an update
window.fotoUpdateFound = (v) => {
  updLoad();
  if (!v) return; // the Store build: the bell alone
  toast(t('Dostępna jest Fototeka {0}', v), { label: t('Pokaż'), run: () => { openSettings(false); $('#setUpdates').scrollIntoView({ block: 'start' }); } });
};

// "Co nowego" (WhatsNew.cs): once on the first start after an update (from the app: update = true), and again from
// Settings (the newest WN_RECENT versions, the older ones behind a button). After an update it lists only what is
// new since the previous one, at most the two newest versions.
const WN_RECENT = 2;
const WN_KINDS = [['new', t('Nowe')], ['better', t('Ulepszenia')], ['fix', t('Poprawki')], ['safe', t('Bezpieczeństwo')]]; // WhatsNew.cs: Kinds
const WN_ICON = '<svg class="wn-ico" viewBox="26 26 56 56" aria-hidden="true"><rect x="26" y="26" width="56" height="56" rx="10" fill="#17181B"/>'
  + '<rect x="32" y="32" width="20" height="20" rx="2" fill="#4F9CF7"/><rect x="56" y="32" width="20" height="20" rx="2" fill="#39D353"/>'
  + '<rect x="32" y="56" width="20" height="20" rx="2" fill="#F9D057"/><rect x="56" y="56" width="20" height="20" rx="2" fill="#F2F4F7"/>'
  + '<path d="M57 75l7-10 5 6 3-4 4 8z" fill="#1E2A38"/><circle cx="70" cy="62" r="3" fill="#EF6B6B"/></svg>';
async function showWhatsNew(update) {
  let w;
  try { w = await api('/api/whatsnew' + (update ? '?update=1' : '')); } catch { return; }
  const ul = (items) => `<ul>${items.map((i) => `<li>${esc(i)}</li>`).join('')}</ul>`;
  // grouped when the notes say what each item is (from 1.6.0 on); a group without items is not shown
  const groups = (s) => (s.kinds ? WN_KINDS.map(([k, name]) => [name, s.items.filter((_, i) => s.kinds[i] === k)])
    .filter(([, items]) => items.length).map(([name, items]) => `<div class="wn-kind">${esc(name)}</div>${ul(items)}`).join('') : ul(s.items));
  const html = (list) => list.map((s) => `<div class="wn-ver">${esc(t('Nowe w {0}', s.version))}</div>${groups(s)}`).join('');
  const older = update ? [] : w.sections.splice(WN_RECENT);
  const rest = older.length ? `<button type="button" id="wnOlderBtn" class="linkbtn">${esc(t('Pokaż starsze'))}</button><div id="wnOlder" tabindex="-1" hidden>${html(older)}</div>` : '';
  await dialog({
    title: update ? t('Fototeka zaktualizowana do wersji {0}', w.version) : t('Co nowego w Fototece {0}', w.version),
    body: `<div class="wn">${html(w.sections)}${rest}</div>`,
    link: { label: t('Wszystkie zmiany na GitHubie ↗'), run: () => post('/api/whatsnew/page', {}).catch(showError) },
    buttons: [{ label: 'OK', value: true, primary: true }],
    init: () => {
      $('#modal .modal-box').classList.add('wn-box');
      $('#modalTitle').insertAdjacentHTML('afterbegin', WN_ICON);
      $('#wnOlderBtn')?.addEventListener('click', () => {
        $('#wnOlderBtn').hidden = true;
        $('#wnOlder').hidden = false;
        $('#wnOlder').focus({ preventScroll: true }); // the focused button is gone: Tab goes on from the older versions
      });
    },
  });
  $('#modal .modal-box').classList.remove('wn-box');
}
window.fotoWhatsNew = (update) => showWhatsNew(!!update);
$('#whatsNewBtn').addEventListener('click', () => showWhatsNew(false));
$('#reportBtn').addEventListener('click', () => fire('/api/report'));
