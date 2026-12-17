import {follow,nav} from './discovery.js';
import { api } from '../api.js';
import { getEntry, watchedSet } from '../store.js';
import { app, animeHref, esc, slugify, viewNotFound } from '../app.js';

const href = (p) => '/person/tmdb/' + p.id + '/' + (slugify(p.name) || 'profile');
const picture = (name, src) =>
  `<span class="portrait"><span aria-hidden="true">${esc(
    name
      .split(/\s+/)
      .slice(0, 2)
      .map((n) => n[0])
      .join(''),
  )}</span>${src ? `<img loading="lazy" alt="" src="${esc(src)}">` : ''}</span>`;
function people(rows) {
  return `<div class="faces">${rows
    .map((p) => {
      const tag = p.id ? 'a' : 'div';
      return `<${tag} class="face" ${p.id ? 'href="' + href(p) + '"' : ''}>${picture(p.name, p.image)}
      <span><strong>${esc(p.name)}</strong><small>${esc(p.role || '')}</small></span></${tag}>`;
    })
    .join('')}</div>`;
}
document.addEventListener(
  'error',
  (e) => {
    if (e.target.matches?.('.portrait img')) e.target.remove();
  },
  true,
);

export function castPreview(rows) {
  return `<section class="section"><div class="section-head"><h2>Cast</h2>
    <a class="chip" href="${esc(location.pathname)}?credits=${rows.length ? 'cast' : 'crew'}">Full cast &amp; crew →</a></div>
    ${people(rows)}</section>`;
}

export async function viewCredits(a, q, alive) {
  const group = q.get('credits') === 'crew' ? 'crew' : 'cast';
  const page = Math.max(1, parseInt(q.get('page'), 10) || 1);
  const path = animeHref(a);
  const d = await api('/anime/' + a.id + '/credits?group=' + group + '&page=' + page);
  if (!alive()) return;
  document.title = a.title + ' · Cast and crew · cinemee';
  const link = (g, n, text) =>
    `<a class="btn" ${g === group && (n === d.page || text === 'Cast' || text === 'Crew') ? 'aria-current="page"' : ''} href="${path}?credits=${g}&page=${n}">${text}</a>`;
  app.innerHTML = `<section class="credits-view"><a class="credit-link" href="${path}">← ${esc(a.title)}</a>
    <h1>Cast &amp; crew</h1><nav class="actions">${link('cast', 1, 'Cast')}${link('crew', 1, 'Crew')}
    <span class="card-meta">${d.total} credits</span></nav>
    ${d.total ? people(d.people) : '<p>No credits listed for this group.</p>'}
    ${d.pages > 1 ? `<nav class="actions">${d.page > 1 ? link(group, d.page - 1, 'Previous') : ''} Page ${d.page} of ${d.pages} ${d.page < d.pages ? link(group, d.page + 1, 'Next') : ''}</nav>` : ''}</section>`;
}

const typeName = (type) => (type === 'tv' ? 'TV' : 'Movie');
const seen = (w) =>
  getEntry(w.id)?.status === 'completed' ? 'Watched' : watchedSet(w.id).size ? 'Started' : '';
const date = (value) =>
  value
    ? new Date(value + 'T00:00:00Z').toLocaleDateString('en', {
        day: 'numeric',
        month: 'short',
        year: 'numeric',
        timeZone: 'UTC',
      })
    : '';
export async function viewPerson(parts, q, alive) {
  if (parts[1] !== 'tmdb' || !/^[1-9]\d{0,9}$/.test(parts[2]) || parts.length > 4) return viewNotFound();
  const p = await api('/person/' + parts[2]);
  if (!alive()) return;
  if (location.pathname !== href(p)) history.replaceState(history.state, '', href(p) + location.search);
  document.title = p.name + ' · cinemee';
  const known = [...p.works].sort((a, b) => b.votes - a.votes).slice(0, 5);
  const roles = [...new Set(p.works.flatMap((w) => w.roles.map((r) => r.category)))].sort();
  const options = (items, value, all) =>
    '<option value="">' +
    all +
    '</option>' +
    items
      .map(
        ([id, name]) => `<option value="${esc(id)}" ${id === value ? 'selected' : ''}>${esc(name)}</option>`,
      )
      .join('');
  const bio = p.bio || '';
  app.innerHTML = nav(new URLSearchParams({scope:"person"})) + `<article class="credits-view">
    <header class="person-intro">${picture(p.name, p.image)}<div>
      <strong class="credit-link">${esc(p.department || 'Film & TV')}</strong><h1>${esc(p.name)}</h1><button id="creator-follow" class="btn">Follow</button>
      <p class="card-meta">${esc([p.born && 'Born ' + date(p.born), p.birthplace, p.died && 'Died ' + date(p.died)].filter(Boolean).join(' · '))}</p>
      ${bio ? `<p class="person-bio">${esc(bio)}</p>${bio.length > 260 ? '<button type="button" id="bio-more" class="credit-link" aria-expanded="false">Read more</button>' : ''}` : ''}
    </div></header>
    ${known.length ? `<h2>Known for</h2><div class="known">${known.map((w) => `<a href="${animeHref(w)}">${picture(w.title, w.cover)}<strong>${esc(w.title)}</strong><small>${[typeName(w.type), w.year].filter(Boolean).join(' · ')}</small></a>`).join('')}</div>` : ''}
    <h2>Filmography <span id="work-count" aria-live="polite"></span></h2>
    <div class="actions"><select class="input" id="work-type" aria-label="Format">${options(
      [
        ['movie', 'Movies'],
        ['tv', 'TV'],
      ],
      q.get('type'),
      'Movies & TV',
    )}</select>
    <select class="input" id="work-role" aria-label="Department">${options(
      roles.map((r) => [r, r]),
      q.get('role'),
      'All roles',
    )}</select></div>
    <div class="career"><input class="input" type="search" placeholder="Filter credits" aria-label="Filter credits" id="work-text"><div class="chips" id="career-years"></div></div>
    <div id="works"></div><div id="peers"></div></article>`;
  follow({...p,kind:'person'});
  const more = app.querySelector('#bio-more');
  if (more)
    more.onclick = () => {
      const expanded = more.previousElementSibling.classList.toggle('expanded');
      more.setAttribute('aria-expanded', String(expanded));
      more.textContent = expanded ? 'Show less' : 'Read more';
    };
  const type = app.querySelector('#work-type'),
    role = app.querySelector('#work-role');
  const years=app.querySelector('#career-years'),text=app.querySelector('#work-text');
  let decade=0;
  const decades=[...new Set(p.works.filter(w=>w.year).map(w=>Math.floor(w.year/10)*10))].sort();
  years.innerHTML=[0,...decades].map(y=>'<button class="chip" data-decade="'+y+'">'+(y?y+'s':'All years')+' · '+p.works.filter(w=>!y||Math.floor(w.year/10)*10===y).length+'</button>').join('');
  years.onclick=e=>{if(e.target.dataset.decade){decade=Number(e.target.dataset.decade);render()}};
  text.oninput=()=>render();
  import('./explore.js').then(m=>alive()&&m.peers(p,known,app.querySelector('#peers'))).catch(()=>{});
  function render() {
    for(const b of years.children)b.setAttribute('aria-pressed',Number(b.dataset.decade)===decade);
    const list = p.works.filter(w=>(!decade||Math.floor(w.year/10)*10===decade)&&w.title.toLowerCase().includes(text.value.trim().toLowerCase())).filter(
      (w) =>
        (!type.value || w.type === type.value) &&
        (!role.value || w.roles.some((r) => r.category === role.value)),
    );
    app.querySelector('#work-count').textContent = list.length + ' / ' + p.works.length;
    app.querySelector('#works').innerHTML =
      list
        .map(
          (w) => `<a class="work" href="${animeHref(w)}">
      <time>${w.year || '—'}</time><span><strong>${esc(w.title)}</strong><small>${esc(
        w.roles
          .filter((r) => !role.value || r.category === role.value)
          .map((r) => r.label)
          .join(' · '),
      )}</small></span>
      <span>${typeName(w.type)}<small class="credit-link">${seen(w)}</small></span></a>`,
        )
        .join('') || '<p>No credits for this selection.</p>';
  }
  type.onchange = role.onchange = () => {
    for (const [key, val] of [
      ['type', type.value],
      ['role', role.value],
    ])
      val ? q.set(key, val) : q.delete(key);
    history.replaceState(history.state, '', href(p) + (q.size ? '?' + q : ''));
    render();
  };
  render();
}
