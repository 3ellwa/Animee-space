import {event as metric} from '../metrics.js';
import { app, esc, animeHref, grid, go, slugify } from '../app.js';
import { api } from '../api.js';
import { SITE, IS_CINEMEE, IS_MANGEE } from '../site.js';
import { discoveryData as read, saveDiscovery as write, getEntry } from '../store.js';

const types = IS_CINEMEE
  ? { person: 'People', collection: 'Collections' }
  : IS_MANGEE
    ? { creator: 'Writers & artists' }
    : { character: 'Characters', voice: 'Voice actors & staff', studio: 'Studios' };
const groups = { ...types, saved: 'Saved' };
const url = (scope, id, q, page = 1) =>
  '/search?' +
  new URLSearchParams({
    ...(scope ? { scope } : {}),
    ...(id ? { id } : {}),
    ...(q ? { q } : {}),
    ...(page > 1 ? { page } : {}),
  });
export const profile = (p) =>
  p.kind === 'person'
    ? '/person/tmdb/' + Number(p.id) + '/' + (slugify(p.name) || 'profile')
    : url(p.kind, p.id);
const image = (p) =>
  p.image && /^https:\/\//.test(p.image) ? `<img src="${esc(p.image)}" alt="" loading="lazy">` : '';
const face = (p) =>
  `<a class="face" href="${esc(profile(p))}"><span class="portrait">${esc(p.name?.[0] || '?')}${image(p)}</span><span><strong dir="auto">${esc(p.name)}</strong><small>${esc(p.subtitle || types[p.kind] || '')}</small></span></a>`;
const faces = (items) => '<div class="faces">' + items.map(face).join('') + '</div>';
const saved = (k) => read()[k] || [];
function toggle(btn, group, item, add, remove) {
  const has = () => saved(group).some((x) => x.key === item.key);
  function paint() {
    btn.textContent = has() ? remove : add;
    btn.setAttribute('aria-pressed', String(has()));
  }
  paint();
  btn.onclick = () => {
    const rest = saved(group).filter((x) => x.key !== item.key);
    if (!write({ ...read(), [group]: has() ? rest : [item, ...rest] })) {
      btn.textContent = 'Storage unavailable';
      return;
    }
    paint();
  };
}
export function follow(p) {
  metric('profile',p.name,'',p.kind);
  const btn = app.querySelector('#creator-follow');
  toggle(
    btn,
    'following',
    {
      key: p.kind + ':' + p.id,
      id: p.id,
      kind: p.kind,
      name: p.name,
      image: p.image,
      known: p.works?.map((w) => w.id) || [],
    },
    'Follow',
    'Following ✓',
  );
}
export function cast(slot, rows) {
  let lang = 'Japanese';
  function draw() {
    const langs = ['Japanese', 'English'].filter((l) =>
      rows.some((c) => c.voices?.some((v) => v.language === l)),
    );
    if (!langs.includes(lang)) lang = langs[0] || 'Japanese';
    slot.innerHTML = `<section class="section"><div class="section-head"><h2>Characters & voices</h2><div class="chips">${langs.map((l) => `<button class="chip ${lang === l ? 'on' : ''}" aria-pressed="${lang === l}" data-voice="${l}">${l}</button>`).join('')}</div></div>
 <div class="voice-grid">${rows
   .map((c) => {
     const va =
       c.voices?.find((x) => x.language === lang) || (!c.voices && lang === 'Japanese' ? c.va : null);
     const cell = (p, kind, sub) => {
       const tag = p.id ? 'a' : 'span';
       return `<${tag} ${p.id ? 'href="' + esc(url(kind, p.id)) + '"' : ''}>${image(p)}<span>${esc(p.name)}<small>${esc(sub)}</small></span></${tag}>`;
     };
     return (
       '<div>' +
       cell(c, 'character', c.role) +
       (va ? cell(va, 'voice', lang) : '<small>No voice listed</small>') +
       '</div>'
     );
   })
   .join('')}</div></section>`;
    slot.querySelectorAll('[data-voice]').forEach(
      (b) =>
        (b.onclick = () => {
          lang = b.dataset.voice;
          draw();
          slot.querySelector('[aria-pressed=true]')?.focus({ preventScroll: true });
        }),
    );
  }
  draw();
}
export function nav(q) {
  const scope = q.get('scope') || '';
  return (
    '<nav class="chips discovery" aria-label="Search category">' +
    Object.entries({ '': 'Titles', ...groups })
      .map(
        ([k, name]) =>
          `<a href="${esc(url(k, null, q.get('q')))}" class="chip ${k === scope ? 'on' : ''}">${name}</a>`,
      )
      .join('') +
    '</nav>'
  );
}
export function creatorLinks(a) {
  const list = IS_MANGEE ? a.creators : a.studioLinks?.map((s) => ({ ...s, kind: 'studio' }));
  return list?.length
    ? list
        .map(
          (p) =>
            `<a href="${esc(profile(p))}">${esc(p.name)}</a>${p.subtitle ? ' (' + esc(p.subtitle) + ')' : ''}`,
        )
        .join(', ')
    : a.studios.map(esc).join(', ');
}
export function rememberTitle(a) {
  const entry = { id: a.id, title: a.title };
  write({ ...read(), recent: [entry, ...saved('recent').filter((x) => x.id !== a.id)].slice(0, 10) });
}
const aliases = {
  ناروتو: 'Naruto',
  'ون بيس': 'One Piece',
  'اتاك اون تايتن': 'Attack on Titan',
  هانتر: 'Hunter',
  جوجو: 'JoJo',
  'ديث نوت': 'Death Note',
  كونان: 'Conan',
  غوكو: 'Goku',
  لوفي: 'Luffy',
  ليفاي: 'Levi',
  نولان: 'Nolan',
  'كريستوفر نولان': 'Christopher Nolan',
  'توم كروز': 'Tom Cruise',
  'ادوارد نورتون': 'Edward Norton',
  'كيليان مورفي': 'Cillian Murphy',
  مابا: 'MAPPA',
  اراكي: 'Araki',
  اودا: 'Oda',
  بيرسيرك: 'Berserk',
};
export function alias(text) {
  const name = (text || '')
    .trim()
    .replace(/[أإآ]/g, 'ا')
    .replace(/[\u064b-\u065f]/g, '');
  if (aliases[name]) return aliases[name];
  if (!/^[ء-ي ]+$/.test(name)) return '';
  const letters = {
    ا: 'a',
    ب: 'b',
    ت: 't',
    ث: 'th',
    ج: 'j',
    ح: 'h',
    خ: 'kh',
    د: 'd',
    ذ: 'dh',
    ر: 'r',
    ز: 'z',
    س: 's',
    ش: 'sh',
    ص: 's',
    ض: 'd',
    ط: 't',
    ظ: 'z',
    ع: 'a',
    غ: 'gh',
    ف: 'f',
    ق: 'q',
    ك: 'k',
    ل: 'l',
    م: 'm',
    ن: 'n',
    ه: 'h',
    و: 'o',
    ي: 'i',
    ة: 'a',
    ى: 'a',
    ئ: 'i',
    ؤ: 'u',
    ء: '',
    ' ': ' ',
  };
  return [...name]
    .map((c) => letters[c] || '')
    .join('')
    .trim();
}
function savedView() {
  const searches = saved('searches'),
    recent = saved('recent'),
    following = saved('following');
  app.innerHTML += `<section class="credits-view"><h2>Following</h2><p class="card-meta">Saved in this browser. Open a profile to see current credits.</p>${faces(following)}${following.length ? '<button id="check-credits" class="btn">Check for new credits</button><div role="status" id="credit-feed"></div>' : ''}
 <h2>Saved searches</h2>${searches.map((s, i) => `<div class="actions"><a class="chip" href="/search?${esc(new URLSearchParams(s.query).toString())}">${esc(s.name)}</a><button class="btn sm" data-del="${i}">Remove</button></div>`).join('') || '<p>Save a title search to find it here.</p>'}
 <h2>Recently visited</h2><div class="chips">${recent.map((a) => `<a class="chip" href="${esc(animeHref(a))}">${esc(a.title)}</a>`).join('')}</div><button id="clear-visits" class="btn sm">Clear recent titles</button></section>`;
  const check = app.querySelector('#check-credits');
  if (check)
    check.onclick = async () => {
      check.disabled = true;
      const feed = app.querySelector('#credit-feed');
      feed.innerHTML = '';
      for (const f of following) {
        if (!feed.isConnected) return;
        try {
          const path =
            f.kind === 'person'
              ? '/person/' + f.id
              : f.kind === 'studio'
                ? '/search?studio=' + f.id
                : '/directory/' + f.kind + '/' + f.id;
          const d = await api(path, { fresh: true });
          if (!feed.isConnected) return;
          const works = d.works || d.results || [];
          const fresh = works.filter((w) => !f.known?.includes(w.id));
          const current = saved('following');
          if (!current.some((x) => x.key === f.key)) continue;
          feed.insertAdjacentHTML(
            'beforeend',
            '<h3>' +
              esc(f.name) +
              '</h3>' +
              (fresh.length
                ? '<div class="chips">' +
                  fresh
                    .map((w) => '<a class="chip" href="' + esc(animeHref(w)) + '">' + esc(w.title) + '</a>')
                    .join('') +
                  '</div>'
                : '<p>No new credits found.</p>'),
          );
          write({
            ...read(),
            following: current.map((x) =>
              x.key === f.key
                ? { ...x, known: [...new Set([...(x.known || []), ...works.map((w) => w.id)])] }
                : x,
            ),
          });
        } catch {
          feed.insertAdjacentHTML(
            'beforeend',
            '<p>Could not check ' + esc(f.name) + '. Try again later.</p>',
          );
        }
      }
      check.disabled = false;
    };
  app.querySelector('#clear-visits').onclick = () => {
    write({ ...read(), recent: [] });
    go(location.href, { replace: true });
  };
  app.querySelectorAll('[data-del]').forEach(
    (b) =>
      (b.onclick = () => {
        write({ ...read(), searches: searches.filter((_, i) => i !== Number(b.dataset.del)) });
        go(location.href, { replace: true });
      }),
  );
}
export async function directory(q, alive) {
  const kind = q.get('scope'),
    id = q.get('id'),
    text = q.get('q') || '',
    page = Math.max(1, parseInt(q.get('page')) || 1);
  if (!Object.prototype.hasOwnProperty.call(groups, kind)) return go('/search', { replace: true });
  document.title = groups[kind] + ' · ' + SITE;
  app.innerHTML = nav(q);
  if (kind === 'saved') return savedView();
  if (!id) {
    app.insertAdjacentHTML(
      'beforeend',
      `<form id="directory-form" class="filter-row"><input class="input" required dir="auto" maxlength="80" aria-label="Search ${groups[kind]}" value="${esc(text)}" placeholder="Search ${groups[kind]}"><button class="btn primary">Search</button></form>`,
    );
    app.querySelector('form').onsubmit = (e) => {
      e.preventDefault();
      go(url(kind, null, e.target.querySelector('input').value.trim()));
    };
    if (!text.trim()) return;
  }
  const path = '/directory/' + kind + (id ? '/' + encodeURIComponent(id) : '');
  app.insertAdjacentHTML(
    'beforeend',
    '<section class="credits-view" id="directory-results" aria-live="polite">Loading…</section>',
  );
  const slot = app.querySelector('#directory-results');
  const d = await api(path + '?' + new URLSearchParams({ q: text, page }));
  if (!alive()) return;
  const pager = `<nav class="pager">${page > 1 ? '<a class="btn" href="' + esc(url(kind, id, text, page - 1)) + '">Previous</a>' : ''}${d.more ? '<a class="btn" href="' + esc(url(kind, id, text, page + 1)) + '">Next →</a>' : ''}</nav>`;
  if (!id) {
    slot.innerHTML =
      (d.items.length ? faces(d.items) : '<p>No matches found.</p>') +
      (alias(text)
        ? '<a class="chip" href="' + esc(url(kind, null, alias(text))) + '">Try ' + alias(text) + '</a>'
        : '') +
      pager;
    return;
  }
  document.title = d.name + ' · ' + SITE;
  slot.innerHTML = `<header class="person-intro"><span class="portrait">${esc(d.name[0])}${image(d)}</span><div><strong class="credit-link">${groups[kind]}</strong><h1 dir="auto">${esc(d.name)}</h1>
 <p>${esc(d.aliases?.join(' · ') || (d.note ? 'Established ' + d.note : ''))}</p>
 <button id="creator-follow" class="btn"></button></div></header>
 ${d.voices?.length ? '<h2>Voice actors</h2>' + faces(d.voices) : ''}
 <h2>${d.studio ? 'Studio titles' : kind === 'creator' ? 'Bibliography' : kind === 'character' ? 'Appearances' : 'Credits'}</h2><div id="credits-body"></div>`;
  if (!d.studio) follow(d);
  const body = slot.querySelector('#credits-body');
  if (d.studio) {
    app.querySelector('#creator-follow').hidden = true;
    const link = '/search?studio=' + encodeURIComponent(d.id) + '&studioName=' + encodeURIComponent(d.name);
    body.innerHTML = '<a class="chip" href="' + esc(link) + '">Browse all →</a>';
    const data = await api('/search?studio=' + d.id);
    if (alive()) {
      follow({ ...d, works: data.results });
      app.querySelector('#creator-follow').hidden = false;
      body.insertAdjacentHTML('beforeend', grid(data.results));
      import('./explore.js').then(m=>alive()&&m.studios(d,data.results,body)).catch(()=>{});
    }
    return;
  }
  const works = d.works || [];
  if(kind==='collection'){
    const m=await import('./explore.js');
    if(alive())m.guide(body,works,d.id);
    return;
  }
  body.innerHTML =
    (kind === 'creator' || kind === 'collection'
      ? grid(works)
      : works
          .map(
            (w) =>
              `<div class="credit-row"><a href="${esc(animeHref(w))}">${esc(w.title)}</a><span>${w.roles.map((r) => (r.id ? '<a href="' + esc(profile(r)) + '">' + esc(r.name) + '</a>' : esc(r.name))).join(' · ')}</span></div>`,
          )
          .join('') || '<p>No titles listed.</p>') + pager;
  if (works.length > 20 && (kind === 'voice' || kind === 'character')) {
    const box = document.createElement('input');
    box.type = 'search';
    box.className = 'input';
    box.placeholder = 'Filter titles and roles';
    box.setAttribute('aria-label', box.placeholder);
    body.before(box);
    box.oninput = () => {
      for (const row of body.querySelectorAll('.credit-row'))
        row.hidden = !row.textContent.toLowerCase().includes(box.value.toLowerCase().trim());
    };
  }
}

export function filters(q, genres) {
  const select = (key, label, values) =>
    `<label>${label}<select name="${key}"><option value="">Any</option>${values.map(([v, n]) => `<option value="${esc(v)}" ${q.get(key) === v ? 'selected' : ''}>${esc(n)}</option>`).join('')}</select></label>`;
  return (
    select(
      'exclude',
      'Exclude genre',
      genres.map((g) => [g, g]),
    ) +
    select('hideDone', 'Progress', [['1', 'Hide completed']]) +
    (!IS_MANGEE && (!IS_CINEMEE || !q.get('q'))
      ? select(
          'minutes',
          'Runtime up to',
          ['30', '60', '90', '120'].map((t) => [t, t + ' min']),
        )
      : '') +
    (IS_MANGEE || IS_CINEMEE
      ? select('lang', IS_MANGEE ? 'Chapter language' : 'Original language', [
          ['ar', 'Arabic'],
          ['en', 'English'],
          ...(IS_CINEMEE
            ? [
                ['ja', 'Japanese'],
                ['ko', 'Korean'],
                ['fr', 'French'],
                ['es', 'Spanish'],
              ]
            : []),
        ])
      : '')
  );
}
export function filterRows(rows, q) {
  return rows.filter(
    (a) =>
      !(q.get('exclude') && a.genres?.includes(q.get('exclude'))) &&
      !(q.get('hideDone') === '1' && getEntry(a.id)?.status === 'completed') &&
      !(
        q.get('minutes') &&
        !IS_CINEMEE &&
        !IS_MANGEE &&
        !(a.duration && a.duration <= Number(q.get('minutes')))
      ) &&
      !(IS_CINEMEE && q.get('lang') && a.originalLanguage !== q.get('lang')),
  );
}
export function searchTools(form, q) {
  const clean = new URLSearchParams(q);
  clean.delete('page');
  clean.delete('reset');
  const base = new URLSearchParams(clean);
  base.delete('q');
  base.delete('studio');
  base.delete('studioName');
  const alt = alias(q.get('q'));
  form.insertAdjacentHTML(
    'afterend',
    `<div class="actions save-find">${alt ? '<a class="chip" href="' + esc(url('', null, alt)) + '">Try ' + alt + '</a>' : ''}
 <input class="input" maxlength="60" placeholder="Name this search" aria-label="Search name">
 <button class="btn sm" id="save-find">Save search</button>
 <button class="btn sm" id="save-default">${[...base.keys()].length ? 'Set default filters' : 'Reset defaults'}</button>
 <small role="status"></small></div>`,
  );
  const tools = form.nextElementSibling;
  const message = tools.querySelector('small');
  tools.querySelector('#save-find').onclick = () => {
    const name = tools.querySelector('input').value.trim() || q.get('q');
    if (!name) {
      message.textContent = 'Enter a name first.';
      return;
    }
    message.textContent = write({
      ...read(),
      searches: [{ name, query: clean.toString() }, ...saved('searches').filter((s) => s.name !== name)],
    })
      ? 'Saved in Search → Saved'
      : 'Storage unavailable';
  };
  tools.querySelector('#save-default').onclick = () => {
    message.textContent = write({ ...read(), defaults: base.toString() })
      ? 'Preferences saved on this browser'
      : 'Storage unavailable';
  };
}
export function defaults(q) {
  if (![...q.keys()].length && read().defaults) return new URLSearchParams(read().defaults);
  return q;
}
