'use strict';

// ---------------------------------------------------------------- saved views: what fills an album ✦ (picked.js)
// A view = kind, favourites, search text, filters (camera, GPS, dates, motion, no EXIF), calendar period, folders and map
// area (areaView, picked.js). The photos are whatever matches it now (no copies).

function currentView() {
  return {
    kind: S.kind,
    fav: S.favOnly,
    q: $('#q').value.trim(),
    ai: aiOn() && !!$('#q').value.trim(), // the text is an AI search (what is in the picture), not a file name
    f: { ...S.f },
    period: S.period || null,
    fold: S.fold || null,
    area: null,
  };
}

/** The photos a view shows now: the grid's own filter, run with the view's settings for a moment.
 * AI views: the matches come from the server, so they are known only for the text asked last (else null). */
function viewItems(v) {
  const q = (v.q || '').trim(), ai = v.ai && q;
  const seen = !ai ? null : S.aiQ === q && S.aiHits ? S.aiHits : aiSeen && aiSeen.q === q && aiSeen.gen === S.loadGen ? aiSeen.hits : null;
  if (ai && !(seen && aiReady())) return null;
  const { kind, favOnly, q: text, qRaw, ai: wasAi, aiQ, aiHits, aiMore, f, filter, fold, album } = S;
  try {
    applyViewState(v);
    if (ai) Object.assign(S, { aiQ: q, aiHits: seen, aiMore: S.aiQ === q ? aiMore : 0 });
    const list = gridItems().filter(inFold);
    return v.period ? list.filter((p) => inPeriod(p, v.period)) : list;
  } finally { Object.assign(S, { kind, favOnly, q: text, qRaw, ai: wasAi, aiQ, aiHits, aiMore, f, filter, fold, album }); }
}

/** The filters of a view (its period: v.period). */
function applyViewState(v) {
  S.kind = kindStr(kindSet(v.kind || 'all'));
  S.favOnly = !!v.fav;
  setQuery(v.q || '');
  S.ai = !!v.ai; // older views (no flag) searched file names
  S.f = { ...NO_FILTERS, ...(v.f || {}) };
  S.filter = v.area ? { type: 'bounds', b: v.area.b, year: v.area.year || 0, kind: v.area.kind || '' } : null;
  S.album = null;
  S.fold = Array.isArray(v.fold) ? v.fold : null; // views saved before 1.7.0 have none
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
    f.motion && t('ruchome'), f.noexif && t('bez daty zrobienia'), f.noprev && t('bez podglądu'),
    v.period && periodText(v.period),
    v.fold && '📁 ' + foldText(v.fold),
    v.area && t('obszar z mapy') + (v.area.year ? ` (${v.area.year})` : '') + (kindText(v.area.kind) ? ' · ' + t('tylko {0}', kindText(v.area.kind)) : ''),
  ].filter(Boolean).join(' · ');
}

/** The same without "Wszystko", when it says more than that. */
const viewAbout = (v) => { const s = viewText(v), all = t('Wszystko') + ' · '; return s.startsWith(all) ? s.slice(all.length) : s; };
