import { app, animeHref, esc, section, grid, onCleanup } from '../app.js';
import { api } from '../api.js';
import * as store from '../store.js';
import { IS_CINEMEE } from '../site.js';
const read = store.discoveryData;
const save = (patch) => store.saveDiscovery({ ...read(), ...patch });
const queue = () => read().queue || [];
const shelves = {
  top: 'Top 10',
  airing: 'Airing',
  season: 'This season',
  upcoming: 'Upcoming',
  completed: 'Completed',
  popular: 'Popular',
  favorite: 'Fan favourites',
  ...(IS_CINEMEE ? {airing:'On TV this week',season:'In cinemas now',upcoming:'Coming to cinemas',completed:'Complete series',popular:'Trending this week',favorite:'Top rated'} : {}),
  'discover-gems': 'Hidden gems',
  'discover-because': 'Because you watched',
  'discover-credits': 'From people you follow',
  here: 'Popular here',
};
export async function personal(action, body) {
  const user = store.currentUser();
  if (!user) throw Error('Sign in first.');
  const r = await fetch('/api/viewing/' + action + '?viewer=' + store.viewer + '&owner=' + user.id, {
    cache: 'no-store',
    ...(body
      ? {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(body),
          keepalive: true,
        }
      : {}),
  });
  if (!r.ok) throw Error('Could not save. Try again.');
  return r.json();
}
export function titleActions(a) {
  const info = document.getElementById('info-box');
  if (!info) return;
  const box = document.createElement('div');
  box.className = 'comfort-actions';
  info.before(box);
  const id = String(a.id);
  const queued = () => queue().some((x) => x.id === id);
  box.innerHTML =
    '<button class="btn sm" type="button"></button><details><summary>Report catalogue issue</summary><select class="input" aria-label="Issue">' +
    [
      'Missing season',
      'Episode gap',
      'Wrong episode',
      'Unavailable',
      'Wrong poster',
      'Duplicate title',
      'Wrong metadata',
    ]
      .map((v) => '<option>' + v + '</option>')
      .join('') +
    '</select><button class="btn sm" type="button">Report</button></details><small role="status"></small>';
  const [toggle, report] = box.querySelectorAll('button'),
    status = box.querySelector('small');
  const update = () => (toggle.textContent = queued() ? '✓ In queue' : '+ Watch queue');
  toggle.onclick = () => {
    const list = queue().filter((x) => x.id !== id);
    if (!queued()) list.push({ id, title: a.title });
    if (!save({ queue: list })) status.textContent = 'Browser storage is full.';
    update();
  };
  update();
  report.onclick = async () => {
    try {
      await personal('correction', { id, kind: box.querySelector('select').value });
      status.textContent = 'Thanks. Sent for review.';
      report.disabled = true;
    } catch (e) {
      status.textContent = e.message;
    }
  };
  if (read().syncRecent && store.currentUser()) personal('recent', { id }).catch(() => {});
}
function paintQueue(box) {
  const rows = queue();
  box.innerHTML = section(
    'Watch queue',
    rows.length
      ? rows
          .map(
            (x, i) =>
              '<div class="guide-line"><span>' +
              (i + 1) +
              '</span><a href="' +
              animeHref(x) +
              '">' +
              esc(x.title) +
              '</a><a class="chip" href="/watch/' +
              Number(x.id) +
              '">Play</a>' +
              ['↑', '↓', '×']
                .map(
                  (label, n) =>
                    '<button class="chip" type="button" data-i="' +
                    i +
                    '" data-action="' +
                    n +
                    '" aria-label="' +
                    ['Move up', 'Move down', 'Remove'][n] +
                    '">' +
                    label +
                    '</button>',
                )
                .join('') +
              '</div>',
          )
          .join('')
      : '<p class="card-meta">Use + Watch queue on any title. Saved in this browser.</p>',
  );
  box.onclick = (e) => {
    const b = e.target.closest('[data-i]');
    if (!b) return;
    const i = Number(b.dataset.i),
      n = Number(b.dataset.action),
      j = i + (n ? 1 : -1);
    if (n === 2) rows.splice(i, 1);
    else if (rows[j]) [rows[i], rows[j]] = [rows[j], rows[i]];
    save({ queue: rows });
    paintQueue(box);
  };
}
export function comfort(page) {
  if (page === 'watchlist' || (page === 'home' && queue().length)) {
    const box = document.createElement('div');
    if (page === 'watchlist') {
      app.prepend(box);
      paintQueue(box);
    } else document.getElementById('resume-shelf')?.after(box);
    if (page === 'home')
      box.innerHTML =
        '<div class="tonight"><a href="/watch/' +
        Number(queue()[0].id) +
        '">Next in queue · ' +
        esc(queue()[0].title) +
        '</a><a href="/watchlist">Manage queue →</a></div>';
  }
  if (page === 'home') {
    const hide = () => {
      for (const k of read().hiddenShelves || [])
        document.getElementById(k==='here' ? 'popular-here' : k.startsWith('discover-') ? k : 'shelf-' + k)?.setAttribute('hidden', '');
    };
    hide();
    const ob = new MutationObserver(hide);
    ob.observe(app, { childList: true, subtree: true });
    onCleanup(() => ob.disconnect());
  }
  if (page === 'settings') {
    const data = read(),
      user = store.currentUser(),
      box = document.createElement('section');
    box.className = 'card-box preferences';
    box.innerHTML =
      '<h2>Viewing preferences</h2><label>Interface language <select class="input" id="ui-language"><option value="en">English</option><option value="ar">العربية (تجريبي)</option></select></label><label><input type="checkbox" id="spoilers"> Hide episode titles and descriptions</label>' +
      (user
        ? '<label><input type="checkbox" id="sync-recent"> Sync recently viewed titles for this profile</label><p class="card-meta">Stores the last ten title IDs on your account. Turning this off clears the synced copy.</p>'
        : '') +
      '<p role="status"></p><details><summary>Homepage shelves</summary><div class="shelf-prefs">' +
      Object.entries(shelves)
        .map(
          ([k, v]) =>
            '<label><input type="checkbox" data-shelf="' +
            k +
            '" ' +
            (data.hiddenShelves?.includes(k) ? '' : 'checked') +
            '> ' +
            v +
            '</label>',
        )
        .join('') +
      '</div></details>';
    app.prepend(box);
    const lang = box.querySelector('#ui-language');
    lang.value = document.documentElement.lang === 'ar' ? 'ar' : 'en';
    lang.onchange = () => {
      localStorage.setItem('interface-language', lang.value);
      location.reload();
    };
    const spoiler = box.querySelector('#spoilers');
    spoiler.checked = !!data.spoiler;
    spoiler.onchange = () => {
      save({ spoiler: spoiler.checked });
      document.documentElement.classList.toggle('no-spoilers', spoiler.checked);
    };
    for (const input of box.querySelectorAll('[data-shelf]'))
      input.onchange = () =>
        save({
          hiddenShelves: Array.from(
            box.querySelectorAll('[data-shelf]:not(:checked)'),
            (x) => x.dataset.shelf,
          ),
        });
    if (user) {
      const recent = box.querySelector('#sync-recent');
      recent.checked = !!data.syncRecent;
      recent.onchange = async () => {
        recent.disabled = true;
        try {
          if (!recent.checked) await personal('recent', { clear: true });
          save({ syncRecent: recent.checked });
          box.querySelector('[role=status]').textContent = 'Saved.';
        } catch (e) {
          recent.checked = true;
          box.querySelector('[role=status]').textContent = e.message;
        } finally {
          recent.disabled = false;
        }
      };
    }
  }
  if (page === 'watchlist' && read().syncRecent && store.currentUser()) {
    const slot = document.createElement('div');
    app.append(slot);
    personal('recent')
      .then(async (d) => {
        const list = [];
        for (let i = 0; i < d.ids.length && slot.isConnected; i += 6) {
          const data = await api('/batch?ids=' + d.ids.slice(i, i + 6).join(','));
          list.push(...(data.results || []));
        }
        if (slot.isConnected && list.length)
          slot.innerHTML = section(
            'Recently viewed across devices',
            grid(list.sort((a, b) => d.ids.indexOf(String(a.id)) - d.ids.indexOf(String(b.id)))),
          );
      })
      .catch(() => {
        slot.textContent = 'Recently viewed is unavailable.';
      });
  }
}
export function install() {
  document.addEventListener(
    'error',
    (e) => {
      const img = e.target;
      if (img.tagName !== 'IMG' || !img.closest('.poster,.hero,.season,.portrait')) return;
      img.hidden = true;
      img.parentElement.classList.add('art-missing');
    },
    true,
  );
  if (
    !matchMedia('(hover:hover) and (min-width:960px)').matches ||
    navigator.connection?.saveData ||
    document.documentElement.classList.contains('tv')
  )
    return;
  let timer,
    last = 0;
  document.addEventListener('pointerover', (e) => {
    const link = e.target.closest?.('[data-card]');
    if (!link || link.contains(e.relatedTarget)) return;
    clearTimeout(timer);
    timer = setTimeout(() => {
      if (!link.isConnected || Date.now() - last < 3000 || !link.matches(':hover')) return;
      last = Date.now();
      api('/anime/' + link.dataset.card).catch(() => {});
    }, 550);
  });
}
