import { esc, onCleanup } from '../app.js';
import { SITE } from '../site.js';

const num = (x) => Number(x || 0).toLocaleString('en-US', { maximumFractionDigits: 1 });
const pct = (a, b) => (b ? num((100 * a) / b) + '%' : '—');
const sum = (rows, key = 'n') => rows.reduce((s, r) => s + Number(r[key] || 0), 0);
const panel = (title, body, note = '') =>
  `<section class="dash-box"><h3>${esc(title)}</h3>${note ? '<p>' + esc(note) + '</p>' : ''}${body}</section>`;
const empty = '<p class="dash-empty">No observations in this period yet.</p>';
const buttons = [
  'Overview',
  'Live',
  'Content',
  'Search',
  'Audience',
  'Retention',
  'Servers',
  'Insights',
  'Operations',
  'Editorial',
  'Infrastructure',
];
const origins = {
  animee: 'https://animee.endermost.space',
  cinemee: 'https://cinemee.endermost.space',
  mangee: 'https://mangee.endermost.space',
};
const fmt = (t) => new Date(t * 1000).toLocaleString('en-GB', { timeZone: 'Africa/Cairo' });
const shift = (s, n) => new Date(Date.parse(s) + 86400000 * n).toISOString().slice(0, 10);
function bars(rows) {
  const max = Math.max(...rows.map((x) => x.n), 1);
  return rows.length
    ? rows
        .slice(0, 12)
        .map(
          (x) =>
            `<div class="dash-bar"><span>${esc(String(x.label))}</span><i style="width:${(100 * x.n) / max}%"></i><b>${num(x.n)}</b></div>`,
        )
        .join('')
    : empty;
}
function totals(rows) {
  const out = new Map();
  for (const r of rows) out.set(r.label, (out.get(r.label) || 0) + r.n);
  return [...out].map(([label, n]) => ({ label, n })).sort((a, b) => b.n - a.n);
}
function tiles(data) {
  return (
    '<div class="dash-tiles">' +
    data
      .map(
        ([title, v, prev]) =>
          `<section><small>${esc(title)}</small><strong>${esc(String(v))}</strong>${prev != null ? '<small>' + esc(String(prev)) + '</small>' : ''}</section>`,
      )
      .join('') +
    '</div>'
  );
}
function table(head, rows, action = '') {
  if (!rows.length) return empty;
  return `<div class="dash-scroll"><table><thead><tr>${head.map((x, i) => '<th><button data-sort="' + i + '">' + esc(x) + ' ↕</button></th>').join('')}</tr></thead><tbody>${rows.map((r, j) => '<tr>' + r.map((v, i) => '<td>' + (i === 0 && action ? '<button class="dash-link" data-' + action + '="' + j + '">' + esc(String(v)) + '</button>' : esc(String(v ?? '—'))) + '</td>').join('') + '</tr>').join('')}</tbody></table></div>`;
}
function chart(rows, key) {
  const max = Math.max(1, ...rows.map((x) => x[key]));
  return rows.length
    ? `<div class="dash-chart">${rows.map((r) => `<button title="${r.day} · ${num(r[key])}" aria-label="${r.day} · ${num(r[key])}" data-tip="${r.day} · ${num(r[key])}" style="height:${Math.max(2, (100 * r[key]) / max)}%"></button>`).join('')}</div><div class="dash-line"><small>${rows[0].day}</small><b id="tip">Select a day</b><small>${rows.at(-1).day}</small></div>`
    : empty;
}
function rank(rows, providers = false) {
  const map = new Map();
  for (const r of rows) {
    if (
      providers
        ? !r.kind.startsWith('provider-')
        : !/^\d+$/.test(r.item) ||
          ![
            'viewer',
            'title',
            'attempt',
            'started',
            'ended',
            'seconds',
            'chapter',
            'pages',
            'readtime',
            'completed',
            'failed',
            'switched',
            'unknown',
            'saved',
            'favorite',
            'followed',
            'rating',
            'share',
            'replay',
            'tenmin',
          ].includes(r.kind)
    )
      continue;
    const key = r.site + '-' + r.item;
    const v = map.get(key) || { site: r.site, id: r.item, name: r.label, rows: [] };
    const k = r.kind.replace('provider-', '');
    v[k] = (v[k] || 0) + r.n;
    v[k + 'Total'] = (v[k + 'Total'] || 0) + r.total;
    v.rows.push(r);
    v.plays = (v.started || 0) + (v.chapter || 0);
    map.set(key, v);
  }
  return [...map.values()].sort((a, b) =>
    providers ? (b.attempt || 0) - (a.attempt || 0) : b.plays - a.plays,
  );
}
function serverTable(list) {
  return table(
    [
      'Provider',
      'Site',
      'Attempts',
      'Starts',
      'Failures',
      'Unknown',
      'Start / attempt',
      'Avg launch',
      'Switches',
    ],
    list.map((v) => [
      v.name,
      v.site,
      v.attempt || 0,
      v.started || 0,
      v.failed || 0,
      v.unknown || 0,
      pct(v.started || 0, v.attempt),
      v.startup ? num(v.startupTotal / v.startup / 1000) + 's' : '—',
      v.switched || 0,
    ]),
  );
}
function csv(data) {
  const keys = ['site', 'kind', 'item', 'label', 'segment', 'n', 'total'];
  const cell = (x) =>
    '"' +
    String(x ?? '')
      .replace(/^([\s]*[=+@-])/, "'$1")
      .replaceAll('"', '""') +
    '"';
  const blob = new Blob(
    [[keys.join(','), ...data.rows.map((r) => keys.map((k) => cell(r[k])).join(','))].join('\r\n')],
    { type: 'text/csv;charset=utf-8' },
  );
  const a = document.createElement('a');
  a.href = URL.createObjectURL(blob);
  a.download = data.scope + '-' + data.start + '-' + data.end + '.csv';
  a.click();
  setTimeout(() => URL.revokeObjectURL(a.href), 1000);
}

function editor(d) {
  const c = d.config;
  const field = (k, label, t = 'text') => {
    const val =
      t === 'datetime-local'
        ? c[k]
          ? new Date(c[k] - new Date(c[k]).getTimezoneOffset() * 60000).toISOString().slice(0, 16)
          : ''
        : k === 'proposals' && Array.isArray(c[k])
          ? c[k].join('; ')
          : k === 'storyOrders' && Array.isArray(c[k])
            ? c[k].map((x) => x.join(',')).join('; ')
            : k === 'redirects' || k === 'posters'
              ? Object.entries(c[k] || {})
                  .map((x) => x.join('='))
                  .join(', ')
              : c[k] || '';
    return `<label>${esc(label)}<input class="input" name="${k}" type="${t}" value="${esc(String(val))}"></label>`;
  };
  const flag = (k, label) =>
    `<label><input type="checkbox" name="${k}" ${c[k] ? 'checked' : ''}> ${esc(label)}</label>`;
  return panel(
    'Publishing · ' + SITE,
    `<form id="dash-edit">
 <h4>Homepage</h4>${field('pins', 'Spotlight pins · up to 6 title IDs')}${field('heading', 'Featured shelf name')}${field('collection', 'Collection · up to 24 title IDs')}
 ${field('from', 'Show from', 'datetime-local')}${field('end', 'Hide after', 'datetime-local')}
 ${field('news', 'Extra What’s New entry · 500 characters')}${field('newsAt', 'Publish news at', 'datetime-local')}
 ${SITE === 'mangee' ? '' : field('proposals', 'Missing titles to put to a vote · separate names with semicolons') + field('experiment', 'Homepage test name · blank stops test. B moves picks below Top 10') + field('storyOrders', 'Story chronology · IDs in order, separate franchises with semicolons')}
 <label>Site notice audience<select class="input" name="noticeDevice">${['', 'mobile', 'desktop', 'tv'].map((x) => '<option value="' + x + '" ' + (x === c.noticeDevice ? 'selected' : '') + '>' + (x || 'All devices') + '</option>').join('')}</select></label>
 <h4>Catalogue</h4>${field('posters', 'Poster overrides · ID=https://image.tmdb.org/t/p/w500/file.jpg, …')}${field('hidden', 'Hide title IDs')}${field('redirects', 'Remap IDs · old=new, old=new')}
 <h4>Playback</h4><p>${esc(d.providers.map((p) => p.name + ' = ' + p.id).join(' · '))}</p>
 ${field('order', 'Priority · provider IDs in order')}${field('disabled', 'Pause provider IDs')}
 ${field('until', 'Resume providers and end maintenance', 'datetime-local')}
 <h4>Site controls</h4>${flag('noSpotlight', 'Hide spotlight')}${flag('noPicks', 'Hide recommendations shelf')}${flag('metricsOff', 'Pause dashboard analytics')}${flag('maintenance', 'Maintenance screen · recovery time required')}
 <button class="btn primary" type="submit">Review and publish</button><output></output></form>`,
    'Changes apply only to ' +
      SITE +
      ' regardless of the reporting filter. Times use this device’s timezone. Separate IDs with commas. Blank fields restore defaults. Allow 30 seconds and reload.',
  );
}

export function mount(host, operations, call) {
  let selected = 'Overview',
    d,
    version = 0,
    interval,
    metric = 'visitors',
    scope = 'all',
    range = '7',
    detail = null;
  host.innerHTML = `<aside><b>Control room</b>${buttons.map((k) => '<button data-tab="' + k + '">' + k + '</button>').join('')}</aside>
 <div class="dash-main"><div class="dash-line"><h2 id="dash-title">Overview</h2>
 <select aria-label="Site" id="dash-site"><option value="all">All sites</option>${Object.keys(origins)
   .map((k) => '<option>' + k + '</option>')
   .join('')}</select>
 <select aria-label="Period" id="dash-range"><option value="1">Today</option><option value="y">Yesterday</option><option selected value="7">7 days</option><option value="30">30 days</option><option value="90">90 days</option><option value="c">Custom</option></select>
 <button id="dash-refresh" class="btn sm">Refresh</button><button class="btn sm" id="dash-csv">CSV</button></div>
 <div id="dash-dates" hidden><input type="date" aria-label="Start"><input type="date" aria-label="End"></div>
 <p id="dash-status" role="status"></p><div id="dash-body"></div><div id="dash-ops" hidden></div></div>`;
  const $ = (sel) => host.querySelector(sel);
  const body = $('#dash-body'),
    status = $('#dash-status');
  $('#dash-ops').append(operations);
  if (SITE !== 'mangee') {
    const queue = document.createElement('section');
    queue.className = 'dash-box';
    operations.prepend(queue);
    const issues = document.createElement('section');
    issues.className = 'dash-box';
    operations.prepend(issues);
    async function review() {
      try {
        const { results } = await call('corrections');
        issues.innerHTML =
          '<h3>Catalogue corrections · ' +
          esc(SITE) +
          '</h3><p>Use Catalogue below to replace posters or remap duplicate IDs. Resolve after verifying the fix.</p>' +
          (results
            .map((r, i) => {
              const id = Number(r.title_id);
              return (
                '<div class="guide-line"><a target="_blank" rel="noopener" href="/' +
                (SITE === 'animee' ? 'anime' : id % 10 === 1 ? 'movie' : 'tv') +
                '/' +
                id +
                '">' +
                id +
                '</a> ' +
                esc(r.kind) +
                ' × ' +
                Number(r.n) +
                ' · ' +
                fmt(r.updated) +
                ' <button class="chip" data-fix="' +
                i +
                '">Resolve</button></div>'
              );
            })
            .join('') || '<p>No open issues.</p>');
        issues.onclick = async (e) => {
          const row = results[e.target.dataset.fix];
          if (!row) return;
          try {
            await call('corrections', { id: row.title_id, kind: row.kind });
            await review();
          } catch (err) {
            status.textContent = err.message;
          }
        };
      } catch (err) {
        issues.textContent = err.message;
      }
    }
    review();
    async function refresh() {
      try {
        const { results = [] } = await call('community');
        queue.innerHTML =
          '<h3>Reported community posts · ' +
          esc(SITE) +
          '</h3>' +
          (results
            .map(
              (r) =>
                '<article class="club-post"><b>' +
                esc(r.kind) +
                ' · #' +
                esc(r.title_id) +
                '</b><p>' +
                esc(r.body) +
                '</p><button class="btn sm" data-restore="' +
                esc(r.id) +
                '">Restore</button> <button class="btn sm" data-delete="' +
                esc(r.id) +
                '">Delete</button></article>',
            )
            .join('') || '<p>No posts awaiting review.</p>');
      } catch {
        queue.textContent = 'Could not load moderation queue.';
      }
    }
    queue.onclick = async (e) => {
      const id = e.target.dataset.restore || e.target.dataset.delete;
      if (!id) return;
      if (e.target.dataset.delete && !confirm('Delete this reported post?')) return;
      try {
        await call('community', { action: e.target.dataset.restore ? 'restore' : 'delete', id });
        await refresh();
      } catch {
        queue.textContent = 'Could not moderate this post.';
      }
    };
    refresh();
  }
  const stop = () => {
    version++;
    clearInterval(interval);
  };
  onCleanup(stop);
  async function load(light) {
    const ticket = ++version;
    const today = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Africa/Cairo' }).format(new Date());
    const dates = $('#dash-dates').querySelectorAll('input');
    const end = range === 'c' ? dates[1].value : range === 'y' ? shift(today, -1) : today;
    const start = range === 'c' ? dates[0].value : shift(end, range === 'y' ? 0 : 1 - Number(range));
    if (!start || !end) {
      status.textContent = 'Choose both dates and refresh.';
      return;
    }
    status.textContent = 'Updating…';
    try {
      const pulse = light === true && d?.scope === scope && d.start === start && d.end === end;
      const result = await call(
        'dashboard?' + new URLSearchParams({ site: scope, start, end, pulse: pulse ? '1' : '0' }),
      );
      if (ticket !== version || !host.isConnected) return;
      d = pulse
        ? {
            ...d,
            live: result.live,
            peak: result.peak,
            rows: [...d.rows.filter((x) => x.kind !== 'hourly'), ...result.hourly],
          }
        : result;
      paint();
    } catch (e) {
      if (ticket === version) status.textContent = e.message;
    }
  }
  function paint() {
    const ops = selected === 'Operations';
    $('#dash-ops').hidden = !ops;
    body.hidden = ops;
    $('#dash-title').textContent = selected;
    host
      .querySelectorAll('[data-tab]')
      .forEach((b) => b.setAttribute('aria-current', String(b.dataset.tab === selected)));
    if (ops) {
      status.textContent = 'Reports, requests and notices for ' + SITE;
      return;
    }
    if (!d) return;
    status.textContent =
      d.start +
      ' – ' +
      d.end +
      ' · Cairo time · ' +
      (d.since ? 'Tracking since ' + d.since : 'Waiting for visitors') +
      ' · ' +
      fmt(Date.now() / 1000);
    const c = d.current,
      prev = d.previous,
      rows = d.rows,
      of = (k) => rows.filter((r) => r.kind === k),
      total = (k) => sum(of(k));
    const titles = rank(rows),
      providers = rank(rows, true),
      online = sum(d.live);
    const trend = (k) =>
      !prev[k] ? 'No prior baseline' : num((100 * (c[k] - prev[k])) / prev[k]) + '% vs prior period';
    const leaders = (items) =>
      table(
        ['Title', 'Site', 'Viewer-days', 'Starts / reads', 'Hours', 'Ends', 'Failures', 'Change'],
        items.map((v) => {
          const old = d.prior.find((x) => x.site === v.site && String(x.item) === String(v.id))?.n;
          return [
            v.name,
            v.site,
            v.viewer || 0,
            v.plays,
            num(((v.secondsTotal || 0) + (v.readtimeTotal || 0)) / 3600),
            (v.ended || 0) + (v.completed || 0),
            v.failed || 0,
            old ? num((100 * (v.plays - old)) / old) + '%' : '—',
          ];
        }),
        'title',
      );
    const insights = [];
    for (const v of providers)
      if (v.attempt >= 10 && v.failed / v.attempt >= 0.2)
        insights.push(
          v.site + ' · ' + v.name + ' recorded ' + v.failed + ' failures across ' + v.attempt + ' attempts.',
        );
    for (const r of of('empty').slice(0, 4))
      insights.push(r.site + ' · ' + r.n + ' searches with no results for “' + r.label + '”.');
    if (prev.visitors >= 10 && c.visitors < prev.visitors * 0.7)
      insights.push(
        'Traffic is down ' + pct(prev.visitors - c.visitors, prev.visitors) + ' versus the prior period.',
      );
    for (const v of titles.slice(0, 10)) {
      const old = d.prior.find((x) => x.site === v.site && String(x.item) === String(v.id))?.n;
      if (old >= 5 && v.plays > old * 1.4)
        insights.push(v.name + ' grew ' + pct(v.plays - old, old) + ' in starts.');
    }
    const notices = panel(
      'Needs attention',
      insights.length
        ? insights.map((x) => '<p class="dash-insight">' + esc(x) + '</p>').join('')
        : '<p>No thresholds crossed.</p>',
    );
    const log = panel(
      'Activity log',
      table(
        ['Cairo time', 'Site', 'Event', 'Details'],
        d.log.map((r) => [fmt(r.at), r.site, r.action, r.details]),
      ),
    );
    const time = panel(
      'Traffic',
      `<div class="dash-line">${['visitors', 'views', 'starts'].map((k) => '<button class="chip ' + (k === metric ? 'on' : '') + '" data-metric="' + k + '">' + (k === 'starts' ? 'Sessions with starts' : k) + '</button>').join('')}</div>` +
        chart(d.days, metric),
      'Days without samples are omitted.',
    );
    const groups = (k) => bars(d.groups[k]);
    const split = (a, b) => '<div class="dash-split">' + a + b + '</div>';
    const top = tiles([
      ['Visitors', num(c.visitors), trend('visitors')],
      ['Online now', num(online), 'Last 5 minutes'],
      ['Watch hours', num(sum(of('seconds'), 'total') / 3600), 'Reported progress'],
      [
        'New accounts',
        num(scope === 'all' ? d.users : total('registration')),
        scope === 'all' ? 'Shared accounts · UTC' : 'Tracked signups',
      ],
    ]);
    const tabs = {
      Overview: () =>
        top +
        split(time, panel('Sessions by site', groups('site'))) +
        panel('Top titles', leaders(titles.slice(0, 8)), 'Select a title for episodes and engagement.') +
        notices,
      Live: () =>
        tiles([
          ['Online', online],
          ['Watching', sum(d.live.filter((x) => x.activity === 'watch'))],
          ['Reading', sum(d.live.filter((x) => x.activity === 'read'))],
          ['Sampled peak', d.peak ?? '—'],
        ]) +
        panel(
          'Active sessions',
          table(
            ['Site', 'Activity', 'Browsers'],
            d.live.map((x) => [x.site, x.activity, x.n]),
          ),
          'Refreshes every 10 seconds. Last five minutes. Peak sampled every ten minutes.',
        ) +
        panel(
          'Starts this hour',
          bars(totals(of('hourly').filter((x) => +x.item === Math.floor(Date.now() / 3600000)))),
        ),
      Content: () =>
        panel(
          'Content performance',
          leaders(titles),
          'One viewer-day per browser and title per day. A start means playback reported or a chapter opened. Select a row for details.',
        ) +
        split(
          panel('Genres', bars(totals(of('genre')))),
          panel('Profiles opened', bars(totals(of('profile')))),
        ) +
        panel(
          'Legacy popularity',
          table(
            ['Site', 'Title ID', 'Counts'],
            d.legacy.map((r) => [r.site, r.id, r.n]),
          ),
          'Last 7 days only. Includes unconfirmed starts.',
        ),
      Search: () =>
        panel(
          'Demand and availability',
          table(
            ['Query', 'Searches', 'No results', 'Followed by play'],
            totals(of('search'))
              .slice(0, 30)
              .map((r) => [
                r.label,
                r.n,
                ...['empty', 'converted'].map((k) => sum(of(k).filter((x) => x.label === r.label)) || '—'),
              ]),
          ),
          'Small groups are suppressed. A match does not confirm playback.',
        ) +
        tiles([
          ['Queries shown', total('search')],
          ['No results', total('empty')],
          ['Approximate matches', total('typo')],
          ['Followed by play', total('converted')],
        ]) +
        split(
          panel('Top searches', bars(totals(of('search')))),
          panel('Unmet demand', bars(totals(of('empty')))),
        ) +
        split(
          panel('Approximate matches', bars(totals(of('typo')))),
          panel('Filters used', bars(totals(of('filter')))),
        ) +
        panel(
          'Search language',
          bars(totals(of('search').map((x) => ({ ...x, label: x.segment })))),
          'Only groups with 3+ events are displayed. Query labels expire after 30 days. Conversion is a start within ten minutes in the same tab.',
        ),
      Audience: () =>
        panel(
          'Sessions around the world',
          '<div id="world-map"></div>',
          'Select a country to see session counts. Small territories are included in the table.',
        ) +
        table(
          ['Country', 'Sessions'],
          d.groups.country.map((x) => [country(x.label), x.n]),
        ) +
        panel(
          'Active browsers · ending ' + d.end,
          tiles([
            ['1 day', num(d.active.daily)],
            ['7 days', num(d.active.weekly)],
            ['30 days', num(d.active.monthly)],
            ['Daily / monthly', pct(d.active.daily, d.active.monthly)],
          ]),
        ) +
        tiles([
          ['Sessions', num(c.sessions)],
          ['Returning visitors', num(c.returningCount)],
          ['Signed-in sessions', pct(c.members, c.sessions)],
          ['TV page views', total('tv')],
        ]) +
        split(
          panel('Countries', bars(d.groups.country.map((x) => ({ ...x, label: country(x.label) })))),
          panel('Referrals', groups('source')),
        ) +
        split(panel('Devices', groups('device')), panel('Browser families', groups('browser'))) +
        panel('Page views', bars(totals(of('page')))) +
        panel('Page views by weekday and hour · Cairo', heatmap(d.heat)),
      Retention: () =>
        panel(
          'Returning browsers',
          table(
            ['Days', 'Ending ' + d.end, 'Prior period'],
            (d.returns || []).map((r) => [r.days, r.currentN, r.previousN]),
          ),
          'Equal windows. Today may be incomplete.',
        ) +
        panel(
          'Homepage to play',
          table(
            ['Shelf', 'Clicks', 'Plays', 'Conversion'],
            totals(of('shelfClick')).map((r) => {
              const n = sum(of('shelfPlay').filter((x) => x.label === r.label));
              return [r.label, r.n, n, pct(n, r.n)];
            }),
          ),
          'Same title started within 30 minutes in the same tab. Date boundaries can separate clicks and starts.',
        ) +
        tiles([
          ['Page views', num(c.views)],
          ['Single-page bounces', pct(c.bounces, c.sessions)],
          ['Session minutes', num(c.duration / (c.sessions || 1) / 60)],
          ['Plays per session', num(total('started') / (c.sessions || 1))],
        ]) +
        panel(
          'Session milestones',
          bars(
            ['sessions', 'detail', 'opened', 'starts', 'engaged', 'finished'].map((k, i) => ({
              label: ['Visited', 'Title', 'Player / reader', 'Started', '10 min video', 'Finished'][i],
              n: c[k] || 0,
            })),
          ),
          'Independent session milestones. Direct links can skip steps.',
        ) +
        panel(
          'Return cohorts',
          table(
            ['First visit', 'Site', 'Browsers', 'Day 1', 'Day 7', 'Day 30'],
            d.cohorts
              .filter((x) => x.base)
              .map((x) => [
                x.cohort,
                x.site,
                x.base,
                ...[1, 7, 30].map((n) => (shift(x.cohort, n) > d.end ? '—' : pct(x['d' + n], x.base))),
              ]),
          ),
        ) +
        panel(
          'Feature use',
          bars(
            [
              'spotlight',
              'resume',
              'recommendation',
              'party',
              'share',
              'related',
              'cross',
              'saved',
              'followed',
              'favorite',
              'replay',
            ].map((k) => ({ label: k, n: total(k) })),
          ),
        ),
      Servers: () =>
        panel(
          'Daily server history',
          table(
            ['Day', 'Site', 'Server', 'Attempts', 'Failures'],
            (d.serverDays || []).map((r) => [r.day, r.site, r.item, r.tries, r.failed]),
          ),
          'Up to 500 rows.',
        ) +
        panel(
          'Automatic server priority',
          table(
            ['Site', 'Server', 'Failure rate', 'Action', 'Checked'],
            (d.reliability || []).map((r) => [
              r.site,
              r.provider,
              pct(r.score, 1),
              r.score >= 0.35 ? 'Deprioritized' : 'Ranked',
              fmt(r.checked),
            ]),
          ),
          'At least 10 attempts in six ten-minute buckets. Penalties expire as failures leave the window.',
        ) +
        panel(
          'Playback signals',
          serverTable(providers),
          'Attempts are player requests. A fallback can start on a different provider. Unknown means no signal. Failures can occur after a start.',
        ) +
        panel(
          'Device breakdown',
          table(
            ['Site', 'Provider', 'Device · browser', 'Signal', 'Count'],
            rows
              .filter((x) => x.kind.startsWith('provider-'))
              .map((x) => [x.site, x.label, x.segment, x.kind.slice(9), x.n]),
          ),
        ) +
        panel(
          'Watch parties',
          tiles([
            ['Party events', total('party')],
            [
              'Average room size',
              total('partySize') ? num(sum(of('partySize'), 'total') / total('partySize')) : '—',
            ],
          ]),
          'Room size sampled when membership changes.',
        ) +
        panel('Audio choices', bars(totals(of('language')))),
      Insights: () =>
        (d.release
          ? panel(
              'Latest release · ' + d.release.details.slice(0, 8),
              table(
                ['Session start', 'Visitors', 'Starts'],
                d.release.sides.map((r, i) => [i ? 'After' : 'Before', r.visitors, r.starts || 0]),
              ),
              num(d.release.seconds / 60) +
                ' min each side of first detection at ' +
                fmt(d.release.at) +
                '. Includes sessions still in progress.',
            )
          : '') +
        notices +
        panel(
          'Weekly reports',
          table(
            ['Site', 'Generated', 'Last seven days'],
            (d.weekly || []).map((x) => [x.site, fmt(x.at), x.details]),
          ),
          'Generated Mondays in Cairo.',
        ) +
        panel(
          'Content requests',
          table(
            ['Site', 'Catalogue ID', 'Votes'],
            (d.votes || []).map((x) => [x.site, x.title_id, x.n]),
          ),
          'Current votes across all dates.',
        ) +
        panel(
          'Homepage layout tests',
          table(
            ['Test and variant', 'Views', 'Starts', 'Conversion'],
            totals(of('layoutView')).map((x) => {
              const plays = sum(of('layoutPlay').filter((y) => y.label === x.label));
              return [x.label, x.n, plays, pct(plays, x.n)];
            }),
          ),
          'First reported play within 30 minutes of a home view, in the same app session. A keeps the usual order. B places picks below Top 10.',
        ) +
        log,
      Editorial: () => editor(d),
      Infrastructure: () =>
        panel(
          'Analytics ingestion · D1',
          table(
            ['Site', 'Batches', 'Rows read', 'Rows written'],
            (d.usage || []).map((r) => [r.site, num(r.requests), num(r.reads), num(r.writes)]),
          ) + '<div id="usage-cost"></div>',
          'Measured analytics batches only. Excludes the meter, other routes and included allowances. Enter your marginal rates to estimate cost.',
        ) +
        panel(
          'Database sizes',
          table(
            ['Site', 'Size'],
            d.storage.map((x) => [x.site, x.bytes ? num(x.bytes / 1048576) + ' MB' : 'Unavailable']),
          ),
        ) +
        panel(
          'Worker version',
          '<p>' +
            esc(d.version || 'Unavailable') +
            '</p><p>Webhook ' +
            (d.alerts ? 'configured' : 'not connected') +
            ' · Cloudflare usage and billing are available in the <a href="https://dash.cloudflare.com/" target="_blank" rel="noopener">Cloudflare dashboard ↗</a>.</p>',
        ) +
        log,
    };
    function showTitle(v) {
      const ep = new Map();
      for (const r of v.rows.filter((r) =>
        ['started', 'chapter', 'ended', 'failed', 'pages', 'seconds', 'readtime'].includes(r.kind),
      )) {
        const id = r.segment.split('|').at(-1);
        const row = ep.get(id) || { id };
        row[r.kind] = (row[r.kind] || 0) + r.n;
        row.time = (row.time || 0) + r.total;
        ep.set(id, row);
      }
      const url =
        origins[v.site] +
        '/' +
        (v.site === 'cinemee'
          ? String(v.id).endsWith('1')
            ? 'movie'
            : 'tv'
          : v.site === 'animee'
            ? 'anime'
            : 'manga') +
        '/' +
        Number(v.id);
      body.innerHTML =
        '<button class="btn sm" id="dash-back">← Back</button> <a class="dash-link" target="_blank" rel="noopener" href="' +
        url +
        '">Open title ↗</a>' +
        panel(
          v.name,
          tiles([
            ['Starts / reads', v.plays],
            ['End events', pct((v.ended || 0) + (v.completed || 0), v.plays)],
            ['Viewer-days', v.viewer || 0],
            ['Avg rating action', v.rating ? num(v.ratingTotal / v.rating) : '—'],
          ]),
        ) +
        panel(
          'Daily starts',
          chart(d.history.filter((r) => r.site === v.site && r.item === v.id).reverse(), 'n'),
          'Days with starts only. Up to 8,000 title-day groups across sites.',
        ) +
        panel(
          'Episodes / chapters',
          table(
            ['Number', 'Starts', 'Ends', 'Failures', 'Pages', 'Minutes'],
            [...ep.values()].map((x) => [
              x.id,
              x.started || x.chapter || 0,
              x.ended || 0,
              x.failed || 0,
              x.pages || 0,
              num(x.time / 60),
            ]),
          ),
        ) +
        split(
          panel(
            'Provider starts',
            bars(
              totals(
                v.rows
                  .filter((x) => x.kind === 'started')
                  .map((x) => ({ ...x, label: x.segment.split('|')[0] })),
              ),
            ),
          ),
          panel(
            'Engagement',
            bars(
              ['saved', 'followed', 'favorite', 'share', 'replay', 'tenmin'].map((k) => ({
                label: k,
                n: v[k] || 0,
              })),
            ),
          ),
        ) +
        panel(
          'Progress milestones',
          bars(
            of('progression')
              .filter((x) => x.site === v.site && x.item === v.id)
              .map((x) => ({ label: x.segment + '%', n: x.n })),
          ),
        );
      body
        .querySelectorAll('[data-tip]')
        .forEach(
          (b) => (b.onclick = b.onfocus = b.onmouseover = () => ($('#tip').textContent = b.dataset.tip)),
        );
      $('#dash-back').onclick = () => {
        detail = null;
        paint();
      };
    }
    if (detail) {
      const found = titles.find((v) => v.id === detail.id && v.site === detail.site);
      if (found) return showTitle(found);
    }
    body.innerHTML =
      tabs[selected]() +
      '<p class="dash-foot">Browser estimates. IDs rotate every 30 days. Site totals may count the same person twice. Only reported playback contributes watch time. Up to 8,000 grouped metrics.</p>';
    if ($('#world-map')) renderWorld($('#world-map'), d.groups.country);
    if ($('#usage-cost')) costMeter($('#usage-cost'), d.usage || []);
    body.querySelectorAll('[data-title]').forEach(
      (b) =>
        (b.onclick = () => {
          detail = titles[+b.dataset.title];
          showTitle(detail);
          host.scrollIntoView({ block: 'start' });
        }),
    );
    body.querySelectorAll('[data-metric]').forEach(
      (b) =>
        (b.onclick = () => {
          metric = b.dataset.metric;
          paint();
        }),
    );
    body
      .querySelectorAll('[data-tip]')
      .forEach(
        (b) => (b.onfocus = b.onmouseover = b.onclick = () => ($('#tip').textContent = b.dataset.tip)),
      );
    const form = $('#dash-edit');
    if (form)
      form.onsubmit = async (e) => {
        e.preventDefault();
        const values = {};
        for (const input of form.querySelectorAll('input,select'))
          values[input.name] =
            input.type === 'checkbox'
              ? input.checked
              : input.type === 'datetime-local'
                ? Date.parse(input.value) || 0
                : input.value;
        if (
          !confirm(
            'Publish these settings to ' +
              SITE +
              '?' +
              (values.maintenance ? ' This pauses visitor access.' : ''),
          )
        )
          return;
        const out = form.querySelector('output');
        try {
          await call('editorial', values);
          out.textContent = 'Published on ' + SITE + '.';
          d.config = values;
        } catch (e) {
          out.textContent = e.message;
        }
      };
  }
  function choose(k) {
    stop();
    selected = k;
    detail = null;
    paint();
    if (['Overview', 'Live', 'Servers'].includes(k)) {
      load();
      interval = setInterval(
        () => {
          if (!document.hidden && host.isConnected) load(true);
        },
        k === 'Live' ? 10000 : 30000,
      );
    } else if (!d && k !== 'Operations') load();
  }
  host.addEventListener('click', (e) => {
    const b = e.target.closest('[data-sort]');
    if (!b) return;
    const t = b.closest('table').tBodies[0],
      i = +b.dataset.sort,
      dir = b.dataset.asc === 'yes' ? -1 : 1;
    b.dataset.asc = dir === 1 ? 'yes' : 'no';
    const value = (r) => r.cells[i].textContent.replace(/[, %]/g, '');
    [...t.rows]
      .sort(
        (a, b) =>
          dir *
          (Number.isFinite(+value(a)) && Number.isFinite(+value(b))
            ? +value(a) - value(b)
            : value(a).localeCompare(value(b), undefined, { numeric: true })),
      )
      .forEach((r) => t.append(r));
  });
  host.querySelectorAll('[data-tab]').forEach((b) => (b.onclick = () => choose(b.dataset.tab)));
  $('#dash-site').onchange = (e) => {
    scope = e.target.value;
    detail = null;
    load();
  };
  $('#dash-range').onchange = (e) => {
    range = e.target.value;
    $('#dash-dates').hidden = range !== 'c';
    if (range !== 'c') load();
  };
  $('#dash-refresh').onclick = load;
  $('#dash-csv').onclick = () => d && csv(d);
  choose('Overview');
}
function country(code) {
  try {
    return new Intl.DisplayNames(['en'], { type: 'region' }).of(code);
  } catch {
    return code;
  }
}

function heatmap(rows) {
  if (!rows.length) return empty;
  const max = Math.max(...rows.map((r) => r.n));
  return (
    '<div class="dash-scroll"><div class="dash-heat">' +
    ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat']
      .map(
        (day, i) =>
          '<b>' +
          day +
          '</b>' +
          Array.from({ length: 24 }, (_, h) => {
            const n = rows.find((r) => +r.weekday === i && +r.hour === h)?.n || 0;
            return (
              '<i title="' +
              day +
              ' ' +
              h +
              ':00 · ' +
              n +
              '" style="opacity:' +
              (0.08 + (0.92 * n) / max) +
              '"></i>'
            );
          }).join(''),
      )
      .join('') +
    '<b></b>' +
    Array.from({ length: 24 }, (_, i) => '<small>' + i + '</small>').join('') +
    '</div></div>'
  );
}

async function renderWorld(host, rows) {
  try {
    const { default: map } = await import('../world.js');
    if (!host.isConnected) return;
    const counts = new Map(rows.map((r) => [r.label, r.n])),
      max = Math.max(1, ...counts.values());
    host.innerHTML =
      '<svg viewBox="0 0 1440 720" aria-label="World sessions">' +
      Object.entries(map)
        .map(
          ([code, path]) =>
            '<path d="' +
            path +
            '" data-code="' +
            code +
            '" fill-rule="evenodd" ' +
            (counts.has(code) ? 'tabindex="0"' : '') +
            ' style="fill:' +
            (counts.has(code) ? 'var(--accent)' : '#454751') +
            ';fill-opacity:' +
            (0.25 + 0.75 * Math.sqrt((counts.get(code) || 0) / max)) +
            '"><title>' +
            esc(country(code)) +
            ' · ' +
            num(counts.get(code)) +
            '</title></path>',
        )
        .join('') +
      '</svg><p aria-live="polite">Select a country</p>';
    host.onpointerover =
      host.onfocusin =
      host.onclick =
        (e) => {
          const code = e.target.dataset.code;
          if (code)
            host.querySelector('p').textContent = country(code) + ' · ' + num(counts.get(code)) + ' sessions';
        };
  } catch {
    host.textContent = 'Map unavailable. See country totals below.';
  }
}
function costMeter(host, rows) {
  const keys = ['requests', 'reads', 'writes'];
  host.innerHTML =
    '<div class="dash-line">' +
    keys
      .map(
        (k) =>
          '<label>USD / million ' +
          k +
          ' <input type="number" min="0" step="any" placeholder="Rate" style="width:100px"></label>',
      )
      .join('') +
    '</div><p role="status"></p>';
  const inputs = [...host.querySelectorAll('input')];
  try {
    inputs.forEach((el, i) => (el.value = localStorage.getItem('admin:rate:' + keys[i]) || ''));
  } catch {}
  host.oninput = () => {
    const complete = inputs.every((el) => el.value !== '' && el.validity.valid);
    const cost = inputs.reduce((n, el, i) => n + (Number(el.value) * sum(rows, keys[i])) / 1e6, 0);
    host.querySelector('p').textContent = complete
      ? 'Estimated marginal cost · $' + cost.toFixed(5)
      : 'Enter all three rates, including zero where applicable.';
    try {
      inputs.forEach((el, i) => localStorage.setItem('admin:rate:' + keys[i], el.value));
    } catch {}
  };
  host.oninput();
}
