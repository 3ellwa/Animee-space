import { app, esc, animeHref, section, grid, onCleanup, fmtCountdown, go } from '../app.js';
import { api } from '../api.js';
import { IS_CINEMEE } from '../site.js';
import * as store from '../store.js';
import { config } from '../metrics.js';
const ids = ['moon', 'sun', 'star', 'comet', 'planet'],
  symbols = ['☾', '☀', '★', '☄', '♄'];
const request = async (path, values) => {
  const r = await fetch('/api/viewing/' + path, {
    cache: 'no-store',
    ...(values
      ? {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ ...values, owner: store.currentUser()?.id }),
        }
      : {}),
  });
  const d = await r.json();
  if (!r.ok) throw Error(d.error || 'Unavailable');
  return d.results || [];
};
function insert(title, body, where = app, first = false) {
  const box = document.createElement('div');
  box.className = 'explore-panel';
  box.innerHTML = section(title, body);
  if (first) where.prepend(box);
  else where.append(box);
  return box;
}
export function decorate(parts, q, alive) {
  const page = parts[0] || 'home';
  document.body.dataset.view = page;
  if (!document.getElementById('mobile-dock')) {
    const nav = document.createElement('nav');
    nav.id = 'mobile-dock';
    nav.setAttribute('aria-label', 'Quick navigation');
    nav.innerHTML = [
      ['/', 'Home', 'M3 10 12 3l9 7v11h-6v-7H9v7H3Z'],
      ['/search', 'Browse', 'M15 15l6 6M17 10a7 7 0 1 1-14 0 7 7 0 1 1 14 0'],
      ['/pick', 'Tonight', 'M5 3l16 9-16 9Z'],
      ['/watchlist', 'My list', 'M5 3h14v18l-7-5-7 5Z'],
      ['/account', 'Account', 'M16 7a4 4 0 1 1-8 0 4 4 0 1 1 8 0M4 21a8 7 0 0 1 16 0'],
    ]
      .map(
        ([path, name, d]) =>
          '<a href="' +
          path +
          '"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="' +
          d +
          '"/></svg>' +
          name +
          '</a>',
      )
      .join('');
    document.body.append(nav);
  }
  for (const a of document.querySelectorAll('#mobile-dock a'))
    a.setAttribute('aria-current', a.pathname === location.pathname ? 'page' : 'false');
  if (page === 'account' && store.currentUser()) profiles(alive).catch(() => {});
  if (page === 'requests') votes(alive).catch(() => {});
  if (page === 'stats' && !q.has('community') && !q.has('year')) milestones();
  if (page === 'settings' || page === 'account') importer();
  if (page === 'pick') {
    if (q.get('series') && /^\d+$/.test(q.get('series'))) {
      const id = q.get('series');
      api('/anime/' + id + '/seasons')
        .then((d) => {
          if (!alive() || !d.seasons?.length) return;
          app.innerHTML = '<h1 class="page-title">Franchise guide</h1><div id="guide"></div>';
          guide(app.querySelector('#guide'), d.seasons, id);
        })
        .catch(() => {});
    } else {
      const form = app.querySelector('#pick');
      if (form) {
        form.insertAdjacentHTML(
          'beforeend',
          '<label class="chip check"><input type="checkbox" name="one"> Choose just one for tonight</label>',
        );
        const h = app.querySelector('h1');
        if (h) h.textContent = 'What should we watch tonight?';
      }
      rooms(alive).catch(() => {});
    }
  }
  if (page === 'home') {
    const anchor = app.querySelector('#resume-shelf');
    if (anchor)
      anchor.insertAdjacentHTML(
        'afterend',
        '<div class="tonight"><a href="/pick">What should we watch tonight? <b>Pick for me →</b></a><a href="/pick?rooms=1">Public parties ↗</a><a href="/requests">Vote for titles ↗</a></div>',
      );
  }
}
async function profiles(alive) {
  const list = await request('profiles');
  if (!alive()) return;
  if (!list.some((x) => !x.slot)) list.unshift({ slot: 0, name: 'Main', avatar: 'moon', accent: 'default' });
  const form = insert(
    'Who’s watching?',
    '<div class="viewer-list">' +
      list
        .map(
          (v) =>
            '<button class="chip" data-viewer="' +
            v.slot +
            '" aria-pressed="' +
            (store.viewer === v.slot) +
            '">' +
            symbols[ids.indexOf(v.avatar)] +
            ' ' +
            esc(v.name) +
            '</button>',
        )
        .join('') +
      '</div><p class="card-meta">Separate lists and progress. Sign-in, public identity, shared list links and notifications belong to the account. Shared list links show the main profile.</p><form class="filter-row"><select class="input" name="slot" aria-label="Edit profile">' +
      list.map((v) => '<option value="' + v.slot + '">Edit ' + esc(v.name) + '</option>').join('') +
      (list.length < 5 ? '<option value="' + list.length + '">New profile</option>' : '') +
      '</select><input class="input" name="name" maxlength="24" placeholder="Profile name" aria-label="Profile name" required><select class="input" name="avatar" aria-label="Avatar">' +
      ids.map((x, i) => '<option value="' + x + '">' + symbols[i] + ' ' + x + '</option>').join('') +
      '</select><select class="input" name="accent" aria-label="Accent">' +
      ['default', 'mint', 'sky', 'peach', 'lilac'].map((x) => '<option>' + x + '</option>').join('') +
      '</select><button class="btn">Save & switch</button></form><p role="status"></p>',
    app,
    true,
  );
  const f = form.querySelector('form'),
    c = f.elements;
  c.slot.value = store.viewer;
  c.slot.onchange = () => {
    const v = list.find((x) => x.slot === Number(c.slot.value));
    c.namedItem('name').value = v?.name || '';
    c.avatar.value = v?.avatar || ids[Number(c.slot.value)];
    c.accent.value = v?.accent || 'default';
  };
  c.slot.onchange();
  for (const b of form.querySelectorAll('[data-viewer]'))
    b.onclick = () => store.chooseViewer(Number(b.dataset.viewer));
  f.onsubmit = async (e) => {
    e.preventDefault();
    try {
      const v = Object.fromEntries(new FormData(f));
      v.slot = Number(v.slot);
      await request('profiles', v);
      if (alive()) store.chooseViewer(v.slot);
    } catch (err) {
      form.querySelector('[role=status]').textContent = err.message;
    }
  };
}
async function rooms(alive) {
  const list = await request('rooms');
  if (!alive()) return;
  const box = insert(
    'Public watch parties',
    '<p class="card-meta">Open Watch party on a title, then List publicly. Guests can see your display name and chat. Keep personal details private.</p><div class="chips">' +
      (list
        .map(
          (r) =>
            '<a class="chip" data-room-id="' +
            esc(r.title_id) +
            '" href="/watch/' +
            Number(r.title_id) +
            '?ep=' +
            Number(r.episode) +
            '&party=' +
            esc(r.code) +
            '"><span>#' +
            Number(r.title_id) +
            '</span> · Ep ' +
            Number(r.episode) +
            ' · ' +
            Number(r.n) +
            ' watching</a>',
        )
        .join('') || 'No public rooms right now.') +
      '</div>',
    app,
    location.search.includes('rooms=1'),
  );
  await resolveNames(box, list);
}
async function resolveNames(box, list) {
  const all = [...new Set(list.map((r) => r.title_id).filter((id) => /^\d+$/.test(id)))];
  for (let i = 0; box.isConnected && i < all.length; i += 6) {
    const d = await api('/batch?ids=' + all.slice(i, i + 6).join(',')).catch(() => ({}));
    for (const a of d.results || [])
      for (const l of box.querySelectorAll('[data-room-id]'))
        if (l.dataset.roomId === String(a.id)) l.querySelector('span').textContent = a.title;
  }
}
async function votes(alive) {
  const raw = await request('votes');
  if (!alive()) return;
  const list = [
    ...(config.proposals || []).map(
      (x) => raw.find((r) => r.title_id === '@' + x) || { title_id: '@' + x, votes: 0, mine: 0 },
    ),
    ...raw.filter((r) => !r.title_id.startsWith('@')),
  ];
  const box = insert(
    'Vote for coverage',
    '<p class="card-meta">Request better availability for an existing title. Use the private form below for missing titles.</p><form class="filter-row"><input class="input" name="term" required placeholder="Find a title" aria-label="Find a title"><button class="btn">Search</button></form><div class="vote-results chips"></div><div class="chips">' +
      list
        .map(
          (x) =>
            '<button class="chip" data-room-id="' +
            esc(x.title_id) +
            '" data-remove="' +
            x.mine +
            '"><span>' +
            (x.title_id.startsWith('@') ? esc(x.title_id.slice(1)) : '#' + Number(x.title_id)) +
            '</span> · ' +
            x.votes +
            (x.mine ? ' ✓' : ' +') +
            '</button>',
        )
        .join('') +
      '</div><p role="status"></p>',
    app,
    true,
  );
  const status = box.querySelector('[role=status]');
  box.querySelector('form').onsubmit = async (e) => {
    e.preventDefault();
    const d = await api('/search?q=' + encodeURIComponent(e.target.elements.term.value)).catch(() => ({}));
    box.querySelector('.vote-results').innerHTML =
      (d.results || [])
        .slice(0, 8)
        .map(
          (x) =>
            '<button class="chip" data-room-id="' +
            Number(x.id) +
            '"><span>' +
            esc(x.title) +
            '</span> +</button>',
        )
        .join('') || 'No matches.';
  };
  box.onclick = async (e) => {
    const b = e.target.closest('[data-room-id]');
    if (!b) return;
    if (!store.currentUser()) {
      status.textContent = 'Sign in to vote.';
      return;
    }
    try {
      await request('votes', { id: b.dataset.roomId, remove: b.dataset.remove === '1' });
      box.remove();
      await votes(alive);
    } catch (err) {
      status.textContent = err.message;
    }
  };
  await resolveNames(box, list);
}
function milestones() {
  const rows = store.libraryRows(),
    ratings = store.ratedList();
  const n = rows.filter((r) => r.status === 'completed').length;
  const top = rows
    .filter((r) => r.watched)
    .sort((a, b) => b.watched - a.watched)
    .slice(0, 5);
  const goal = [1, 5, 10, 25, 50, 100, 250, 500, 1000].find((x) => x > n) || Math.ceil((n + 1) / 100) * 100;
  insert(
    'Milestones',
    '<div class="card-box"><h3>' +
      n +
      ' completed · next milestone ' +
      goal +
      '</h3><progress style="width:100%;accent-color:var(--accent)" value="' +
      n +
      '" max="' +
      goal +
      '"></progress><p>' +
      ratings.length +
      ' rated · ' +
      (ratings.length
        ? (ratings.reduce((s, x) => s + x.rating, 0) / ratings.length).toFixed(1) + '/10 average'
        : 'Start rating to see your average') +
      '</p><h3>Most episodes marked watched</h3>' +
      top
        .map(
          (r) => '<p><a href="' + animeHref(r) + '">' + esc(r.title || r.id) + '</a> · ' + r.watched + '</p>',
        )
        .join('') +
      '</div>',
  );
}
export function release(a) {
  const date = a.startDate;
  const at =
    a.nextAiring?.airingAt ||
    (date?.day && date.month ? new Date(date.year, date.month - 1, date.day).getTime() : 0);
  const slot = document.getElementById('info-box');
  if (!slot || !(at > Date.now())) return;
  const el = document.createElement('div');
  el.className = 'release-box';
  slot.before(el);
  const iso = new Date(at).toISOString().replace(/[-:]/g, '').slice(0, 15) + 'Z';
  const text = String(a.title).replace(/[\r\n,;\\]/g, ' ');
  const ics = [
    'BEGIN:VCALENDAR',
    'VERSION:2.0',
    'PRODID:-//Space//Releases//EN',
    'BEGIN:VEVENT',
    'UID:' + a.id + '-' + iso + '@' + location.hostname,
    'DTSTAMP:' + new Date().toISOString().replace(/[-:]/g, '').slice(0, 15) + 'Z',
    'DTSTART:' + iso,
    'SUMMARY:' + text,
    'BEGIN:VALARM',
    'ACTION:DISPLAY',
    'DESCRIPTION:' + text,
    'TRIGGER:-PT1H',
    'END:VALARM',
    'END:VEVENT',
    'END:VCALENDAR',
    '',
  ].join('\r\n');
  const href = URL.createObjectURL(new Blob([ics], { type: 'text/calendar' }));
  el.innerHTML = '<b></b> <a class="chip" download="release.ics" href="' + href + '">Calendar reminder</a>';
  const update = () =>
    (el.querySelector('b').textContent =
      at > Date.now()
        ? (a.nextAiring?.airingAt ? 'Next episode in ' : 'Release date in ') +
          fmtCountdown(Math.ceil((at - Date.now()) / 1000))
        : 'Check availability');
  update();
  const timer = setInterval(update, 30000);
  onCleanup(() => {
    clearInterval(timer);
    URL.revokeObjectURL(href);
  });
}

export function guide(box, works, key) {
  const sorted = [...works].sort(
    (a, b) =>
      (a.year || 9999) - (b.year || 9999) ||
      (a.startDate?.month || 0) - (b.startDate?.month || 0) ||
      (a.startDate?.day || 0) - (b.startDate?.day || 0),
  );
  const index = sorted
    .map((x) => String(x.id))
    .sort()
    .join('-');
  const saved = store.discoveryData().orders?.[index];
  const preset = (config.storyOrders || []).find(
    (seq) => seq.length === works.length && seq.every((id) => works.some((x) => String(x.id) === id)),
  );
  let mode = 'release',
    story = [...sorted];
  if (saved || preset) {
    const seq = saved || preset;
    story.sort((a, b) => seq.indexOf(String(a.id)) - seq.indexOf(String(b.id)));
  }
  const draw = () => {
    box.innerHTML =
      '<div class="chips"><button class="chip" data-order="release" aria-pressed="' +
      (mode === 'release') +
      '">Release order</button><button class="chip" data-order="story" aria-pressed="' +
      (mode === 'story') +
      '">Story chronology</button></div>' +
      (mode === 'story'
        ? '<p class="card-meta">' +
          (preset && !saved
            ? 'Site order. '
            : 'Custom order. Starts in release order unless a story order is available. ') +
          'Use the arrows to adjust and save on this browser.</p>'
        : '') +
      (mode === 'release'
        ? grid(sorted)
        : story
            .map(
              (a, i) =>
                '<div class="guide-line"><span>' +
                (i + 1) +
                '</span><a href="' +
                animeHref(a) +
                '">' +
                esc(a.title) +
                ' · ' +
                esc(a.year || '—') +
                '</a><button class="chip" data-move="-1" data-i="' +
                i +
                '" aria-label="Move up">↑</button><button class="chip" data-move="1" data-i="' +
                i +
                '" aria-label="Move down">↓</button></div>',
            )
            .join(''));
  };
  box.addEventListener('click', (e) => {
    const d = e.target.dataset;
    if (d.order) {
      mode = d.order;
      draw();
    }
    if (d.move) {
      const i = Number(d.i),
        j = i + Number(d.move);
      if (!story[j]) return;
      [story[i], story[j]] = [story[j], story[i]];
      const data = store.discoveryData();
      store.saveDiscovery({ ...data, orders: { ...data.orders, [index]: story.map((x) => String(x.id)) } });
      draw();
    }
  });
  draw();
}
export async function peers(p, works, box) {
  if (!box) return;
  const map = new Map();
  for (const w of works.slice(0, 3)) {
    if (!box.isConnected) return;
    const group = w.roles?.some((x) => x.category === 'Directing') ? 'crew' : 'cast';
    const d = await api('/anime/' + w.id + '/credits?group=' + group + '&page=1').catch(() => ({}));
    for (const person of d.people || []) {
      if (String(person.id) === String(p.id) || !person.id) continue;
      const row = map.get(person.id) || { ...person, n: 0 };
      row.n++;
      map.set(row.id, row);
    }
  }
  const rows = [...map.values()].sort((a, b) => b.n - a.n).slice(0, 10);
  if (rows.length)
    box.innerHTML = section(
      'Shared credits',
      '<div class="chips">' +
        rows
          .map((x) => '<a class="chip" href="/person/tmdb/' + Number(x.id) + '">' + esc(x.name) + '</a>')
          .join('') +
        '</div>',
    );
}
export function studios(d, list, box) {
  const names = new Set((list || []).flatMap((x) => x.studios || []).filter((s) => s && s !== d.name));
  if (names.size)
    insert(
      'Studios on the same titles',
      '<div class="chips">' +
        [...names]
          .slice(0, 10)
          .map(
            (s) =>
              '<a class="chip" href="/search?scope=studio&q=' +
              encodeURIComponent(s) +
              '">' +
              esc(s) +
              '</a>',
          )
          .join('') +
        '</div>',
      box,
    );
}
export function parseExport(raw) {
  const text = raw.replace(/^\uFEFF/, '').trim();
  if (text.startsWith('[') || text.startsWith('{')) {
    const data = JSON.parse(text);
    const rows = Array.isArray(data) ? data : data.movies || data.items || data.history || [];
    return rows
      .map((x) => {
        const w = x.movie || x.show || x;
        return {
          title: w.title,
          year: w.year,
          type: x.show ? 'TV' : x.movie ? 'MOVIE' : '',
          tmdb: w.ids?.tmdb,
        };
      })
      .filter((x) => x.title);
  }
  const rows = [];
  let row = [],
    cell = '',
    quoted = false;
  for (let i = 0; i <= text.length; i++) {
    const c = text[i] ?? '\n';
    if (c === '"') {
      if (quoted && text[i + 1] === '"') {
        cell += '"';
        i++;
      } else quoted = !quoted;
    } else if (!quoted && [',', '\n'].includes(c)) {
      row.push(cell.trim());
      cell = '';
      if (c === '\n') {
        rows.push(row);
        row = [];
      }
    } else if (c !== '\r') cell += c;
  }
  const head = (rows.shift() || []).map((x) => x.toLowerCase());
  return rows
    .map((r) => ({
      title: r[head.indexOf('name')] || r[head.indexOf('title')],
      year: r[head.indexOf('year')],
      type: head.includes('letterboxd uri') ? 'MOVIE' : '',
    }))
    .filter((x) => x.title);
}
function importer() {
  const box = insert(
    'Letterboxd & Trakt',
    '<details class="card-box"><summary>Import a CSV or Trakt JSON export</summary><p>Only title names are searched. Matches must agree on title and available year. Review before adding. Existing entries are preserved.</p><input type="file" accept=".csv,.json" aria-label="Export file"><select class="input" aria-label="List status"><option value="planning">Plan to watch</option><option value="completed">Completed</option><option value="watching">Watching</option></select><button class="btn sm" data-scan>Match titles</button><p role="status"></p><div class="matches"></div><button class="btn" data-add hidden>Add selected</button></details>',
  );
  const status = box.querySelector('[role=status]'),
    scan = box.querySelector('[data-scan]'),
    add = box.querySelector('[data-add]'),
    matches = box.querySelector('.matches');
  let found = [],
    pending = [];
  box.querySelector('input').onchange = () => {
    pending = [];
    found = [];
    matches.replaceChildren();
    add.hidden = true;
    scan.textContent = 'Match titles';
  };
  scan.onclick = async () => {
    const input = box.querySelector('input'),
      file = input.files[0];
    if (!file) return;
    scan.disabled = input.disabled = true;
    add.hidden = true;
    try {
      if (file.size > 8000000) throw Error('Choose a file under 8 MB.');
      if (!pending.length) {
        pending = parseExport(await file.text());
        found = [];
        matches.replaceChildren();
      }
      if (!pending.length) throw Error('No titles found. Check the export format.');
      let n = 0;
      for (const row of pending.splice(0, 30)) {
        if (!box.isConnected) return;
        status.textContent = 'Checking ' + ++n + ' · ' + row.title;
        const d = await api('/search?q=' + encodeURIComponent(String(row.title).slice(0, 100))).catch(
          () => ({}),
        );
        const list = (d.results || []).filter(
          (x) =>
            x.title?.toLowerCase() === String(row.title).toLowerCase() &&
            (!row.year || Number(row.year) === x.year) &&
            (!IS_CINEMEE || !row.type || x.format === row.type),
        );
        if (list.length !== 1 || found.some((x) => x.id === list[0].id)) continue;
        const w = list[0];
        found.push(w);
        matches.insertAdjacentHTML(
          'beforeend',
          '<label><input type="checkbox" checked> ' + esc(w.title) + ' · ' + esc(w.year || '—') + '</label>',
        );
      }
      add.hidden = !found.length;
      status.textContent = found.length + ' matches · ' + pending.length + ' left';
      scan.textContent = pending.length ? 'Match next 30' : 'Start over';
    } catch (e) {
      status.textContent = e.message;
    } finally {
      scan.disabled = input.disabled = false;
    }
  };
  add.onclick = () => {
    const checks = matches.querySelectorAll('input');
    const n = store.importEntries(
      found
        .filter((_, i) => checks[i].checked)
        .map((x) => ({ ...x, status: box.querySelector('select').value })),
    );
    status.textContent = n + ' titles added.';
  };
}
