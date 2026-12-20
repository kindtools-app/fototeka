'use strict';
// Settings (⚙ in the title bar): folders (library.js), tile shape, videos (photos.js: playerSel), language, support.

const setPanel = $('#setPanel'), setBack = $('#setBack');

/** Opens the panel; folders = scroll to the folder list (first start, nothing chosen yet). */
function openSettings(folders) {
  setPanel.hidden = setBack.hidden = false;
  if (!$('#setVer').textContent) api('/api/version').then((v) => { $('#setVer').textContent = `${v.product} ${v.version}`; }).catch(() => {});
  if (folders) $('#setFolders').scrollIntoView({ block: 'start' });
  $('#setClose').focus();
}
function closeSettings() { setPanel.hidden = setBack.hidden = true; }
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

// Updates of the exe from GitHub (AppUpdates.cs); the card stays hidden in the Store build
let UPD = null, updTimer = 0;
function updShow(st) {
  UPD = st;
  $('#setUpdates').hidden = !st.enabled;
  if (!st.enabled) return;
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
$('#updAuto').addEventListener('change', () => updPost('/api/update/auto', { on: $('#updAuto').checked }));
$('#updCheck').addEventListener('click', () => { $('#updStatus').textContent = t('Sprawdzanie…'); updPost('/api/update/check'); });
$('#updSkip').addEventListener('click', () => updPost('/api/update/skip'));
$('#updInstall').addEventListener('click', () => updPost('/api/update/install'));
$('#updPage').addEventListener('click', () => { if (UPD && UPD.page) post('/api/update/page', { url: UPD.page }).catch(showError); });
// from the app: an automatic check found a new version / this start finished an update
window.fotoUpdateFound = (v) => {
  updLoad();
  toast(t('Dostępna jest Fototeka {0}', v), { label: t('Pokaż'), run: () => { openSettings(false); $('#setUpdates').scrollIntoView({ block: 'start' }); } });
};

// "Co nowego" (WhatsNew.cs): once on the first start after an update (from the app: update = true), and again from
// Settings. Lists the newest versions' notes; older versions are only named.
const WN_ICON = '<svg class="wn-ico" viewBox="26 26 56 56" aria-hidden="true"><rect x="26" y="26" width="56" height="56" rx="10" fill="#17181B"/>'
  + '<rect x="32" y="32" width="20" height="20" rx="2" fill="#4F9CF7"/><rect x="56" y="32" width="20" height="20" rx="2" fill="#39D353"/>'
  + '<rect x="32" y="56" width="20" height="20" rx="2" fill="#F9D057"/><rect x="56" y="56" width="20" height="20" rx="2" fill="#F2F4F7"/>'
  + '<path d="M57 75l7-10 5 6 3-4 4 8z" fill="#1E2A38"/><circle cx="70" cy="62" r="3" fill="#EF6B6B"/></svg>';
async function showWhatsNew(update) {
  let w;
  try { w = await api('/api/whatsnew' + (update ? '?update=1' : '')); } catch { return; }
  const secs = w.sections.map((s) => `<div class="wn-ver">${esc(t('Nowe w {0}', s.version))}</div>`
    + `<ul>${s.items.map((i) => `<li>${esc(i)}</li>`).join('')}</ul>`).join('');
  const more = w.more.length ? `<div class="wn-more">${esc(t('…oraz zmiany z {0}', w.more.join(', ')))}</div>` : '';
  await dialog({
    title: update ? t('Fototeka zaktualizowana do wersji {0}', w.version) : t('Co nowego w Fototece {0}', w.version),
    body: `<div class="wn">${secs}${more}</div>`,
    link: { label: t('Wszystkie zmiany na GitHubie ↗'), run: () => post('/api/whatsnew/page', {}).catch(showError) },
    buttons: [{ label: 'OK', value: true, primary: true }],
    init: () => { $('#modal .modal-box').classList.add('wn-box'); $('#modalTitle').insertAdjacentHTML('afterbegin', WN_ICON); },
  });
  $('#modal .modal-box').classList.remove('wn-box');
}
window.fotoWhatsNew = (update) => showWhatsNew(!!update);
$('#whatsNewBtn').addEventListener('click', () => showWhatsNew(false));
$('#reportBtn').addEventListener('click', () => fire('/api/report'));
