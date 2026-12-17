import { app, esc, animeHref, go, section } from '../app.js';
import * as store from '../store.js';
import { api } from '../api.js';
import { SITE } from '../site.js';
const root = '/stats?community=1';
const profile = (s) => root + '&profile=' + encodeURIComponent(s);
const button = (label, action, target = '') =>
  '<button type="button" class="btn sm" data-act="' +
  action +
  '" data-target="' +
  esc(target) +
  '">' +
  label +
  '</button>';
const banners = ['dusk', 'ocean', 'orchid', 'forest'];
export async function viewCommunity(q, alive) {
  const account = store.currentUser(),
    id = q.get('title'),
    ep = Number(q.get('episode') || 0),
    feed = q.has('feed');
  const get = async (body) => {
    const r = await fetch('/api/community?' + q, {
      cache: 'no-store',
      ...(body
        ? {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ ...body, owner: account?.id }),
          }
        : {}),
    });
    const d = await r.json();
    if (!r.ok) throw Error(d.error || 'Community unavailable');
    return d;
  };
  const { me, profile: p, posts, people, canEdit } = await get();
  if (!alive()) return;
  const mine = me && p?.slug === me,
    who = q.get('profile'),
    find = q.get('find');
  const person = (x) =>
    '<a class="chip" href="' +
    profile(x.slug) +
    '">' +
    esc(x.name) +
    (x.following && x.follows ? ' · mutual' : '') +
    '</a>';
  const following = people.filter((x) => x.following || x.follows);
  const named = people.filter((x) => x.name === find?.trim().toLowerCase());
  const panel = (title, body) => section(title, '<div class="card-box">' + body + '</div>');
  const label = ep ? 'Episode ' + ep + ' discussion' : 'Reviews';
  const prompt = !account
    ? '<a class="btn" href="/account">Sign in to participate</a>'
    : !me
      ? '<a class="btn" href="' + root + '">Create a public profile first</a>'
      : '';
  const board = p && !id && !feed && !find;
  const onProfile = board && !mine;
  const titles = [...new Set([id, ...posts.map((x) => x.title_id)].filter(Boolean))];
  const link = (x) =>
    '<a data-work="' + Number(x) + '" href="' + animeHref({ id: x }) + '">Title #' + Number(x) + '</a>';
  const post = (x) =>
    '<article class="club-post"><div class="chips"><a class="chip" href="' +
    profile(x.author) +
    '">' +
    esc(x.name) +
    '</a>' +
    (id ? '' : link(x.title_id)) +
    '<small>' +
    new Date(x.created * 1000).toLocaleDateString() +
    '</small></div>' +
    (x.kind === 'pick'
      ? '<p>Added to <a href="' + profile(x.board) + '">shared watchlist</a></p>'
      : x.spoiler
        ? '<details><summary>Reveal spoiler</summary><p>' + esc(x.body) + '</p></details>'
        : '<p>' + esc(x.body) + '</p>') +
    (me && (x.author === me || x.board === me)
      ? button('Remove', 'remove', x.id)
      : me
        ? button('Report', 'report', x.id)
        : '') +
    '</article>';
  const render = (list, empty) => list.map(post).join('') || '<p class="card-meta">' + empty + '</p>';
  const editor =
    account && !who && !id && !feed && !find
      ? panel(
          me ? 'Edit profile' : 'Go public',
          `<form id="publish"><p>Your username, banner, watchlist picks, reviews and comments will be public on ${SITE}. Your viewing history and private library stay private. Mutual follows can add picks to your board.</p>
 <div class="chips">${banners.map((b) => '<label class="club-banner ' + b + '"><input type="radio" name="banner" value="' + b + '" ' + ((p?.banner || 'dusk') === b ? 'checked' : '') + '> ' + b + '</label>').join('')}</div>
 <button class="btn">${me ? 'Save banner' : 'Publish profile'}</button> ${me ? button('Delete public profile', 'erase') : ''}</form>`,
        )
      : '';
  app.innerHTML =
    '<div class="club"><h1 class="page-title">Community</h1><div class="chips"><a class="chip" href="' +
    root +
    '">My profile</a><a class="chip" href="' +
    root +
    '&feed=1">Friends’ picks</a><a class="chip" href="/stats?year=' +
    new Date().getFullYear() +
    '">Year in review</a></div>' +
    '<form id="lookup" class="dash-line"><input class="input" aria-label="Exact username" name="find" placeholder="Find a public username" required maxlength="40"><button class="btn sm">Find</button></form><p role="status" id="club-status"></p>' +
    (find ? panel('Search', named.map(person).join('') || 'No public profile found.') : '') +
    (board
      ? '<div class="club-banner ' +
        p.banner +
        '"><h2>' +
        esc(p.name) +
        '</h2><div class="chips">' +
        (onProfile && me
          ? button(p.following ? 'Unfollow' : 'Follow', p.following ? 'unfollow' : 'follow', p.slug)
          : '') +
        '<a class="chip" href="' +
        profile(p.slug) +
        '">Public link</a> ' +
        button('Copy link', 'copy', p.slug) +
        '</div></div>'
      : who && !p
        ? '<p>Profile unavailable.</p>'
        : '') +
    (editor || prompt) +
    (id
      ? panel(
          label,
          link(id) +
            (me
              ? `<form id="post"><textarea class="input" rows="4" name="body" maxlength="800" placeholder="Keep it kind. No personal details or links." required></textarea><label><input type="checkbox" name="spoiler" checked> Contains spoilers</label> <button class="btn">Publish ${ep ? 'comment' : 'review'}</button></form>
 <div class="chips">${button('Add to my shared watchlist', 'pick', me)}${following
   .filter((x) => x.follows && x.following)
   .map((x) => button('Add to ' + esc(x.name) + '’s board', 'pick', x.slug))
   .join('')}</div>`
              : '') +
            render(posts, 'Start the conversation.'),
        )
      : '') +
    (feed
      ? panel('Friends’ picks', render(posts, 'Follow public profiles to see their picks and reviews.'))
      : '') +
    (board
      ? panel(
          'Shared watchlist',
          (canEdit ? '<p>Open any title and select Reviews & shared watchlists to add it here.</p>' : '') +
            render(
              posts.filter((x) => x.kind === 'pick'),
              'No picks yet.',
            ),
        ) +
        panel(
          'Reviews',
          render(
            posts.filter((x) => x.kind === 'review'),
            'No reviews yet.',
          ),
        )
      : '') +
    (!id && !feed && me
      ? panel('Following & followers', '<div class="chips">' + following.map(person).join('') + '</div>')
      : '') +
    '</div>';
  const host = app.querySelector('.club'),
    status = host.querySelector('#club-status');
  let busy = false;
  async function submit(body) {
    if (busy) return;
    busy = true;
    try {
      await get(body);
      if (!alive()) return;
      if (body.action === 'erase') go(root);
      else {
        await viewCommunity(q, alive);
        if (alive())
          app.querySelector('#club-status').textContent =
            body.action === 'report' ? 'Flagged for review.' : 'Saved.';
      }
    } catch (e) {
      status.textContent = e.message;
      status.scrollIntoView({ block: 'center' });
    } finally {
      busy = false;
    }
  }
  host.onsubmit = (e) => {
    e.preventDefault();
    const values = Object.fromEntries(new FormData(e.target));
    if (e.target.id === 'lookup') return go(root + '&find=' + encodeURIComponent(values.find));
    submit({
      ...values,
      title: id,
      episode: ep,
      action: e.target.id === 'publish' ? 'publish' : ep ? 'discussion' : 'review',
    });
  };
  host.onclick = async (e) => {
    const b = e.target.closest('[data-act]');
    if (!b) return;
    const { act: action, target } = b.dataset;
    if (action === 'copy') {
      try {
        await navigator.clipboard.writeText(location.origin + profile(target));
        status.textContent = 'Profile link copied.';
      } catch {
        status.textContent = location.origin + profile(target);
      }
      return;
    }
    if (
      action === 'erase' &&
      !confirm('Delete your public profile, posts, connections and shared board on this site?')
    )
      return;
    if (action === 'report' && !confirm('Hide this post and send it to site moderators?')) return;
    submit({ action, target, id: target, title: id });
  };
  for (let i = 0; i < titles.length && host.isConnected; i += 6) {
    const d = await api('/batch?ids=' + titles.slice(i, i + 6).join(',')).catch(() => null);
    for (const a of d?.results || [])
      for (const l of host.querySelectorAll('[data-work]'))
        if (l.dataset.work === String(a.id)) l.textContent = a.title;
  }
}
export function recap(year) {
  const y = new Date().getFullYear();
  if (!Number.isInteger(year) || year < 2026 || year > y) year = y;
  const rows = Object.values(store.yearLog(year)).sort((a, b) => b.seconds - a.seconds);
  const total = rows.reduce((n, r) => n + r.seconds, 0);
  const genres = {};
  for (const r of rows) for (const g of r.genres || []) genres[g] = (genres[g] || 0) + r.seconds;
  const fav = Object.keys(genres).sort((a, b) => genres[b] - genres[a])[0];
  app.innerHTML =
    '<h1 class="page-title">Your ' +
    year +
    ' in review</h1><div class="chips"><a class="chip" href="/stats">My stats</a>' +
    Array.from(
      { length: y - 2025 },
      (_, i) => '<a class="chip" href="/stats?year=' + (y - i) + '">' + (y - i) + '</a>',
    ).join('') +
    '</div><div class="club-banner orchid"><h2>' +
    Math.round(total / 60).toLocaleString() +
    ' minutes · ' +
    rows.length +
    ' titles</h2><p>' +
    esc(fav ? 'Most watched genre · ' + fav : 'Your story starts with the next play.') +
    '</p></div><p class="card-meta">Recorded on this browser from supported playback progress since December 2026. No previous history was estimated.</p>' +
    section(
      'Most watched',
      rows
        .slice(0, 10)
        .map(
          (r, i) =>
            '<p class="club-post"><a href="' +
            animeHref(r) +
            '">' +
            (i + 1) +
            ' · ' +
            esc(r.title) +
            '</a> · ' +
            Math.round(r.seconds / 60) +
            ' min</p>',
        )
        .join(''),
    );
}
