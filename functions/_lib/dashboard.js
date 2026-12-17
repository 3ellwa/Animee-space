import { getProviderList } from './providers/registry.js';
const sites = ['animee', 'cinemee', 'mangee'];
const database = (env) => env.USERS_DB || env.DB;
const reply = (body, status = 200) =>
  Response.json(body, { status, headers: { 'Cache-Control': 'private, no-store' } });
const now = () => Math.floor(Date.now() / 1000);
const iso = (t) => new Date(t).toISOString().slice(0, 10);
const clock = new Intl.DateTimeFormat('sv-SE', {
  timeZone: 'Africa/Cairo',
  year: 'numeric',
  month: '2-digit',
  day: '2-digit',
  hour: '2-digit',
  hourCycle: 'h23',
});
const date = (ms = Date.now()) => clock.format(new Date(ms)).slice(0, 10);
const clean = (x, n = 80) =>
  String(x || '')
    .replace(/[\u0000-\u001f]/g, ' ')
    .trim()
    .slice(0, n);
const kinds = new Set(
  'page title attempt started ended seconds chapter pages minutes readtime reading completed failed switched startup unknown search empty typo converted filter saved rated rating followed favorite party partySize share spotlight recommendation resume related profile creator genre cross registration replay viewer tenmin depth language tv progression'.split(
    ' ',
  ),
);
const byTitle = new Set(
  'title attempt started ended seconds chapter pages readtime reading completed failed switched startup unknown saved rated rating followed favorite party share replay viewer tenmin depth progression'.split(
    ' ',
  ),
);
const token = (x) => typeof x === 'string' && /^[a-zA-Z0-9_-]{12,60}$/.test(x || '');
const classifier = (s, values) => values.find((v) => s?.toLowerCase().includes(v)) || 'other';
export async function collect({ env, request }) {
  const db = database(env),
    site = env.SITE;
  if (
    request.method !== 'POST' ||
    request.headers.get('origin') !== new URL(request.url).origin ||
    !request.headers.get('content-type')?.includes('application/json')
  )
    return reply({}, 403);
  const ua = request.headers.get('user-agent') || '';
  if (
    !db ||
    /bot|spider|crawler|headless|preview|slurp/i.test(ua) ||
    request.headers.get('sec-gpc') === '1' ||
    request.headers.get('dnt') === '1'
  )
    return reply({});
  if (
    env.METRIC_LIMITER &&
    !(await env.METRIC_LIMITER.limit({ key: request.headers.get('CF-Connecting-IP') || 'local' })).success
  )
    return reply({}, 429);
  const raw = await request.text();
  if (raw.length > 12000) return reply({}, 413);
  let b;
  try {
    b = JSON.parse(raw);
  } catch {
    return reply({}, 400);
  }
  if (!token(b?.sid) || !token(b?.bid) || !Array.isArray(b.events)) return reply({}, 400);
  const day = date(),
    ts = now(),
    hour = clock.format(new Date()).slice(-2);
  const country = request.cf?.country || 'XX';
  const device = b.tv
    ? 'TV'
    : /ipad|tablet/i.test(ua)
      ? 'Tablet'
      : /mobile|android/i.test(ua)
        ? 'Mobile'
        : 'Desktop';
  const browser = classifier(ua, ['edg', 'firefox', 'opr', 'samsungbrowser', 'chrome', 'safari']);
  const source = ['direct', 'search', 'social', 'discord', 'sibling', 'referral'].includes(b.source)
    ? b.source
    : 'other';
  const rows = b.events.slice(0, 24).filter((e) => e && kinds.has(e.k));
  const has = (k) => Number(rows.some((e) => e.k === k));
  const hash = async (v) =>
    Array.from(
      new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(site + '|' + v))),
    )
      .slice(0, 12)
      .map((n) => n.toString(16).padStart(2, '0'))
      .join('');
  const cohort = /^\d{4}-\d\d-\d\d$/.test(b.cohort) && b.cohort <= day ? b.cohort : day;
  const statements = [
    db
      .prepare(
        `INSERT INTO visits VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)
 ON CONFLICT(site,day,session_key) DO UPDATE SET last_seen=excluded.last_seen,views=views+excluded.views,
 activity=excluded.activity,member=excluded.member,started=max(started,excluded.started),engaged=max(engaged,excluded.engaged),
 detail=max(detail,excluded.detail),opened=max(opened,excluded.opened),finished=max(finished,excluded.finished)`,
      )
      .bind(
        site,
        day,
        await hash(b.bid),
        await hash(b.sid),
        ts,
        ts,
        country,
        device,
        browser,
        source,
        Number(cohort < day),
        cohort,
        rows.filter((e) => e.k === 'page').length,
        has('started') || has('chapter'),
        has('tenmin'),
        ['watch', 'read'].includes(b.activity) ? b.activity : 'browse',
        Number(!!b.member),
        has('title'),
        Number(rows.some((e) => e.k === 'page' && ['watch', 'read'].includes(e.label))),
        has('ended') || has('completed'),
      ),
  ];
  function add(k, item, label, segment = '', value = 0) {
    statements.push(
      db
        .prepare(
          `INSERT INTO rollups VALUES(?,?,?,?,?,?,1,?) ON CONFLICT(site,day,kind,item,segment) DO UPDATE SET n=n+1,total=total+excluded.total`,
        )
        .bind(site, day, k, item, label, segment, value),
    );
  }
  for (const e of rows) {
    const label = clean(e.label),
      id = clean(e.id, 12),
      seg = clean(e.seg, 48);
    if (byTitle.has(e.k) && !/^\d{1,12}$/.test(id)) continue;
    if (
      ['search', 'empty', 'converted', 'typo'].includes(e.k) &&
      (!/^[\p{L}\p{N} .:'!?-]{2,60}$/u.test(label) || /\d{5}|https?|www\.|[.]\w{2,}$/i.test(label))
    )
      continue;
    const v = Math.max(
      0,
      Math.min(
        { seconds: 120, readtime: 120, startup: 120000, rating: 10, partySize: 100 }[e.k] || 0,
        Math.round(+e.v || 0),
      ),
    );
    add(e.k, byTitle.has(e.k) ? id : label, label, seg, v);
    if (e.k === 'page') add('hour', hour, hour);
    if (['started', 'failed', 'attempt', 'startup', 'switched', 'unknown'].includes(e.k))
      add('provider-' + e.k, seg.split('|')[0], seg.split('|')[0], device + ' · ' + browser, v);
    if (['started', 'chapter'].includes(e.k)) add('hourly', String(Math.floor(ts / 3600)), label, id);
  }
  await db.batch(statements);
  return reply({ ok: true });
}

const memo = new Map();
export async function settings(env) {
  const site = env.SITE,
    db = database(env);
  if (!db) return {};
  const effective = (c) =>
    c.until && Date.now() >= c.until ? { ...c, disabled: [], maintenance: false, updated: c.updated + 1 } : c;
  const prev = memo.get(site);
  if (prev?.until > Date.now()) return effective(prev.value);
  const row = await db
    .prepare('SELECT settings FROM editorial WHERE site=?')
    .bind(site)
    .first()
    .catch(() => null);
  const value = JSON.parse(row?.settings || '{}');
  memo.set(site, { until: Date.now() + 30000, value });
  return effective(value);
}
export async function publicConfig(env) {
  return reply(await settings(env));
}
export async function edit(env, b) {
  const site = env.SITE,
    db = database(env),
    providers = getProviderList(env).map((p) => p.id);
  const ids = (v) =>
    [
      ...new Set(
        String(v || '')
          .split(/[,\s]+/)
          .filter((x) => /^\d{1,12}$/.test(x)),
      ),
    ].slice(0, 24);
  const servers = (v) => [
    ...new Set(
      String(v || '')
        .split(/[,\s]+/)
        .filter((x) => providers.includes(x)),
    ),
  ];
  const disabled = servers(b.disabled);
  if (disabled.length >= providers.length && providers.length)
    return reply({ error: 'Keep at least one server.' }, 400);
  const config = {
    pins: ids(b.pins),
    collection: ids(b.collection),
    heading: clean(b.heading),
    hidden: ids(b.hidden),
    disabled,
    order: servers(b.order),
    until: Number(b.until) || 0,
    from: Number(b.from) || 0,
    end: Number(b.end) || 0,
    news: clean(b.news, 500),
    newsAt: Number(b.newsAt) || 0,
    maintenance: !!b.maintenance,
    noSpotlight: !!b.noSpotlight,
    noPicks: !!b.noPicks,
    metricsOff: !!b.metricsOff,
    updated: Date.now(),
    redirects: Object.fromEntries(
      String(b.redirects || '')
        .split(/[,\s]+/)
        .filter((x) => /^\d{1,12}=\d{1,12}$/.test(x))
        .slice(0, 30)
        .map((x) => x.split('=')),
    ),
  };
  if (config.end && config.from >= config.end) return reply({ error: 'End must be after start.' }, 400);
  if (
    config.maintenance &&
    (!config.until || config.until <= Date.now() || config.until > Date.now() + 86400000)
  )
    return reply({ error: 'Set a recovery time within 24 hours.' }, 400);
  const prev = await settings(env);
  const changed = Object.keys(config).filter(
    (k) => k !== 'updated' && JSON.stringify(config[k]) !== JSON.stringify(prev[k]),
  );
  await db.batch([
    db.prepare('INSERT OR REPLACE INTO editorial VALUES(?,?,?)').bind(site, JSON.stringify(config), now()),
    db.prepare('INSERT INTO ops_log VALUES(?,?,?,?)').bind(site, now(), 'Settings', changed.join(', ')),
  ]);
  memo.delete(site);
  return reply({ ok: true });
}

export async function dashboard(env, url) {
  const db = database(env),
    p = url.searchParams,
    scope = p.get('site') || env.SITE;
  const end = p.get('end') || date(),
    start = p.get('start') || iso(Date.parse(date()) - 6 * 86400000);
  const span = Date.parse(end) - Date.parse(start);
  if (
    ![...sites, 'all'].includes(scope) ||
    ![start, end].every((x) => /^\d{4}-\d\d-\d\d$/.test(x)) ||
    !Number.isFinite(span) ||
    span < 0 ||
    span > 90 * 86400000
  )
    return reply({ error: 'Choose up to 91 days.' }, 400);
  const previous = iso(Date.parse(start) - span - 86400000);
  const site = scope === 'all' ? '1' : "site='" + scope + "'";
  const q = (sql, ...args) => (args.length ? db.prepare(sql).bind(...args) : db.prepare(sql));
  const where = ' WHERE ' + site + ' AND day BETWEEN ? AND ?';
  const summary = `count(distinct browser_key) visitors,count(*) sessions,sum(views) views,sum(started) starts,sum(engaged) engaged,sum(detail) detail,sum(opened) opened,sum(finished) finished,count(distinct case when is_returning=1 then browser_key end) returningCount,sum(views<=1 AND started=0) bounces, sum(last_seen-first_seen) duration,sum(member) members`;
  const dim = ['country', 'device', 'browser', 'source', 'site'];
  const batch = await db.batch([
    q('SELECT ' + summary + ' FROM visits' + where, start, end),
    q('SELECT ' + summary + ' FROM visits' + where, previous, iso(Date.parse(start) - 86400000)),
    q('SELECT day,' + summary + ' FROM visits' + where + ' GROUP BY day ORDER BY day', start, end),
    q(
      'SELECT site,activity,count(*) n FROM (SELECT site,activity,row_number() OVER(PARTITION BY site,browser_key ORDER BY last_seen DESC, started DESC) pos FROM visits WHERE ' +
        site +
        ' AND last_seen>=?) WHERE pos=1 GROUP BY site,activity',
      now() - 300,
    ),
    q('SELECT max(n) peak FROM peaks WHERE site=? AND day BETWEEN ? AND ?', scope, start, end),
    q(
      `SELECT site,kind,item,max(label) label,segment,sum(n) n,sum(total) total FROM rollups` +
        where +
        ` AND (kind!='hourly' OR CAST(item AS INTEGER)>=?) GROUP BY site,kind,item,segment HAVING kind NOT IN ('search','empty','converted','typo') OR sum(n)>=3 ORDER BY n DESC LIMIT 8000`,
      start,
      end,
      Math.floor(now() / 3600) - 1,
    ),
    q(
      'SELECT site,item,sum(n) n FROM rollups' +
        where +
        " AND kind IN ('started','chapter') GROUP BY site,item",
      previous,
      iso(Date.parse(start) - 86400000),
    ),
    q(
      `SELECT site,cohort,count(distinct case when day=cohort then browser_key end) base,
 ${[1, 7, 30].map((n) => 'count(distinct case when julianday(day)-julianday(cohort)=' + n + ' then browser_key end) d' + n).join(',')} FROM visits WHERE ${site} AND cohort BETWEEN ? AND ? AND day<=? GROUP BY site,cohort`,
      start,
      end,
      end,
    ),
    q('SELECT site,at,action,details FROM ops_log WHERE ' + site + ' ORDER BY at DESC LIMIT 40'),
    q('SELECT min(day) since FROM visits WHERE ' + site),
    q(
      'SELECT count(*) n FROM users WHERE created>=? AND created<?',
      Date.parse(start) / 1000,
      Date.parse(end) / 1000 + 86400,
    ),
    q(
      "SELECT strftime('%w',day) weekday,item hour,sum(n) n FROM rollups" +
        where +
        " AND kind='hour' GROUP BY weekday,item",
      start,
      end,
    ),
    q(
      'SELECT site,day,item,sum(n) n FROM rollups' +
        where +
        " AND kind IN ('started','chapter') GROUP BY site,day,item ORDER BY day DESC LIMIT 8000",
      start,
      end,
    ),
    q(
      'SELECT count(distinct case when day=? then browser_key end) daily,count(distinct case when day>=? then browser_key end) weekly,count(distinct browser_key) monthly FROM visits' +
        where,
      end,
      iso(Date.parse(end) - 6 * 86400000),
      iso(Date.parse(end) - 29 * 86400000),
      end,
    ),
    ...dim.map((d) =>
      q(
        'SELECT ' + d + ' label,count(*) n FROM visits' + where + ' GROUP BY ' + d + ' ORDER BY n DESC',
        start,
        end,
      ),
    ),
  ]);
  const [
    cur,
    prev,
    days,
    live,
    peak,
    rows,
    prior,
    cohorts,
    log,
    since,
    users,
    heat,
    history,
    active,
    ...groups
  ] = batch.map((x) => x.results);
  const legacy = [],
    storage = [];
  for (const [name, d] of [
    ['animee', db],
    ['cinemee', env.CINEMEE_DB],
    ['mangee', env.MANGEE_DB],
  ]) {
    if (!d || (scope !== 'all' && scope !== name)) continue;
    const old = await d
      .prepare(
        'SELECT anime_id id,sum(n) n FROM plays WHERE day>=? GROUP BY anime_id ORDER BY n DESC LIMIT 20',
      )
      .bind(Math.floor(now() / 86400) - 6)
      .all()
      .catch(() => null);
    if (old) legacy.push(...old.results.map((x) => ({ ...x, site: name })));
    storage.push({
      site: name,
      bytes: old?.meta?.size_after ?? (d === db ? batch[0].meta?.size_after : null),
    });
  }
  return reply({
    heat,
    history,
    active: active[0],
    scope,
    start,
    end,
    today: date(),
    since: since[0].since,
    current: cur[0],
    previous: prev[0],
    days,
    live,
    peak: peak[0].peak,
    rows,
    prior,
    cohorts,
    log,
    users: users[0].n,
    legacy,
    storage,
    groups: Object.fromEntries(dim.map((d, i) => [d, groups[i]])),
    config: await settings(env),
    providers: env.SITE === 'mangee' ? [] : getProviderList(env).map(({ id, name }) => ({ id, name })),
    version: env.VERSION?.id || '',
    alerts: !!env.ADMIN_ALERT_WEBHOOK,
  });
}
export async function maintain(env) {
  const db = env.DB;
  if (!db) return;
  const t = now(),
    day = date();
  const statements = [...sites, 'all'].map((s) =>
    db
      .prepare(
        "INSERT INTO peaks SELECT ?,?,count(distinct browser_key) FROM visits WHERE last_seen>=? AND (site=? OR ?='all') ON CONFLICT(site,day) DO UPDATE SET n=max(n,excluded.n)",
      )
      .bind(s, day, t - 300, s, s),
  );
  if (t % 3600 < 600) {
    const cutoff = iso(Date.now() - 91 * 86400000);
    statements.push(
      db.prepare('DELETE FROM visits WHERE day<?').bind(cutoff),
      db
        .prepare(
          "DELETE FROM rollups WHERE day<? OR (kind IN ('search','empty','converted','typo') AND day<?)",
        )
        .bind(iso(Date.now() - 182 * 86400000), iso(Date.now() - 30 * 86400000)),
      db.prepare('DELETE FROM peaks WHERE day<?').bind(cutoff),
      db.prepare('DELETE FROM ops_log WHERE at<?').bind(t - 90 * 86400),
    );
  }
  if (env.VERSION?.id)
    statements.push(
      db
        .prepare(
          "INSERT INTO ops_log SELECT 'animee',?,'Worker',? WHERE NOT EXISTS (SELECT 1 FROM ops_log WHERE action='Worker' AND details=?)",
        )
        .bind(t, env.VERSION.id, env.VERSION.id),
    );
  await db.batch(statements);
  const { results } = await db
    .prepare(
      "SELECT site,item,sum(CASE WHEN kind='provider-failed' THEN n ELSE 0 END) bad,sum(CASE WHEN kind='provider-attempt' THEN n ELSE 0 END) tries FROM rollups WHERE day=? AND kind IN ('provider-attempt','provider-failed') GROUP BY site,item HAVING tries>=15 AND bad>=tries*0.3",
    )
    .bind(day)
    .all();
  for (const r of results.slice(0, 6)) {
    const note = clean(r.item, 32).replace(/[^a-z0-9_-]/gi, '') + ' playback failures';
    const last = await db
      .prepare('SELECT 1 FROM ops_log WHERE site=? AND details=? AND at>?')
      .bind(r.site, note, t - 21600)
      .first();
    if (last) continue;
    await db.prepare('INSERT INTO ops_log VALUES(?,?,?,?)').bind(r.site, t, 'Alert', note).run();
    if (env.ADMIN_ALERT_WEBHOOK?.startsWith('https://'))
      await fetch(env.ADMIN_ALERT_WEBHOOK, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          content: r.site + ' · ' + note + ' · ' + r.bad + ' failures / ' + r.tries + ' attempts today',
          allowed_mentions: { parse: [] },
        }),
      });
  }
}
