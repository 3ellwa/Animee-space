import { currentUser, usersDb } from './auth.js';
const reply = (body, status = 200) =>
  Response.json(body, { status, headers: { 'Cache-Control': 'private, no-store' } });
const valid = (id) => /^\d{1,12}$/.test(String(id));
const kinds = [
  'Missing season',
  'Episode gap',
  'Wrong episode',
  'Unavailable',
  'Wrong poster',
  'Duplicate title',
  'Wrong metadata',
];
export async function recordIssue(env, id, kind) {
  if (!valid(id) || !kinds.includes(kind) || env.SITE === 'mangee') return;
  await usersDb(env)
    .prepare(
      'INSERT INTO catalogue_issues VALUES(?,?,?,1,unixepoch(),0) ON CONFLICT(site,title_id,kind) DO UPDATE SET n=n+1,updated=unixepoch(),resolved=0 WHERE resolved=0 OR updated<unixepoch()-604800',
    )
    .bind(env.SITE, String(id), kind)
    .run();
}
export async function corrections(env, b) {
  const db = usersDb(env);
  if (b) {
    if (!valid(b.id) || !kinds.includes(b.kind)) return reply({ error: 'Invalid report' }, 400);
    await db
      .prepare(
        'UPDATE catalogue_issues SET resolved=1,updated=unixepoch() WHERE site=? AND title_id=? AND kind=?',
      )
      .bind(env.SITE, String(b.id), b.kind)
      .run();
  }
  const { results } = await db
    .prepare(
      'SELECT title_id,kind,n,updated FROM catalogue_issues WHERE site=? AND resolved=0 ORDER BY n DESC,updated DESC LIMIT 100',
    )
    .bind(env.SITE)
    .all();
  return reply({ results });
}
export async function quality({ request, env }, action) {
  if (!['animee', 'cinemee'].includes(env.SITE)) return reply({}, 404);
  const u = await currentUser(request, env);
  if (!u) return reply({ error: 'Sign in first' }, 401);
  const db = usersDb(env),
    url = new URL(request.url);
  const slot = Number(url.searchParams.get('viewer') || 0);
  if (!Number.isInteger(slot) || slot < 0 || slot > 4 || String(u.id) !== url.searchParams.get('owner'))
    return reply({ error: 'Account changed' }, 403);
  const key = [env.SITE, u.id, slot];
  if (
    slot &&
    !(await db
      .prepare('SELECT 1 FROM viewers WHERE site=? AND uid=? AND slot=?')
      .bind(...key)
      .first())
  )
    return reply({}, 403);
  if (request.method === 'POST') {
    if (
      request.headers.get('origin') !== url.origin ||
      !request.headers.get('content-type')?.includes('application/json')
    )
      return reply({}, 403);
    if (env.METRIC_LIMITER && !(await env.METRIC_LIMITER.limit({ key: 'quality:' + u.id })).success)
      return reply({}, 429);
    const b = await request.json().catch(() => null);
    if (action === 'recent' && b?.clear) {
      await db
        .prepare('DELETE FROM viewed WHERE site=? AND uid=? AND slot=?')
        .bind(...key)
        .run();
      return reply({ ok: true });
    }
    if (!valid(b?.id)) return reply({}, 400);
    if (action === 'correction') {
      if (!kinds.includes(b.kind)) return reply({}, 400);
      await recordIssue(env, b.id, b.kind);
      return reply({ ok: true });
    }
    await db.batch([
      db.prepare('INSERT OR REPLACE INTO viewed VALUES(?,?,?,?,?)').bind(...key, String(b.id), Date.now()),
      db
        .prepare(
          'DELETE FROM viewed WHERE site=? AND uid=? AND slot=? AND title_id NOT IN (SELECT title_id FROM viewed WHERE site=? AND uid=? AND slot=? ORDER BY seen DESC LIMIT 10)',
        )
        .bind(...key, ...key),
    ]);
    return reply({ ok: true });
  }
  if (action !== 'recent' || request.method !== 'GET') return reply({}, 405);
  const { results } = await db
    .prepare('SELECT title_id FROM viewed WHERE site=? AND uid=? AND slot=? ORDER BY seen DESC LIMIT 10')
    .bind(...key)
    .all();
  return reply({ ids: results.map((x) => x.title_id) });
}
export function inspectEpisodes(raw, seasons, day, id) {
  const episodes = [],
    issues = new Set(),
    seen = new Set();
  const meta = [...(raw.seasons || [])]
    .filter((s) => s.season_number > 0)
    .sort((a, b) => a.season_number - b.season_number)
    .slice(0, 40);
  let offset = 0;
  for (const [i, s] of meta.entries()) {
    const rows = seasons[i]?.episodes;
    const count = Number(s.episode_count) || 0;
    if (s.air_date > day) continue;
    if ((i && s.season_number !== meta[i - 1].season_number + 1) || (!rows?.length && count))
      issues.add('Missing season');
    let max = 0;
    for (const e of [...(rows || [])].sort((a, b) => a.episode_number - b.episode_number)) {
      const n = e.episode_number;
      if (
        !Number.isInteger(n) ||
        n < 1 ||
        e.season_number !== s.season_number ||
        seen.has(s.season_number + ':' + n) ||
        (count && n > count)
      ) {
        issues.add('Wrong episode');
        continue;
      }
      if (n > max + 1) issues.add('Episode gap');
      max = n;
      seen.add(s.season_number + ':' + n);
      const number = offset + n;
      if (!e.air_date || e.air_date > day || number > 2000) continue;
      episodes.push({
        id: id + ':' + number,
        number,
        title: e.name || 'Episode ' + n,
        season: e.season_number,
        episode: n,
        label: 'S' + e.season_number + ' · E' + n,
        airDate: e.air_date,
        isFiller: false,
        isRecap: false,
      });
    }
    if (rows?.length && max < count && i < meta.length - 1) issues.add('Episode gap');
    offset += count || max;
  }
  return { episodes, issues: [...issues] };
}
export function normalizeQuery(q) {
  const text = String(q || '')
    .normalize('NFKC')
    .replace(/[\u064b-\u065f\u0670ـ]/g, '')
    .replace(/[أإآ]/g, 'ا')
    .replace(/[٠-٩]/g, (n) => String('٠١٢٣٤٥٦٧٨٩'.indexOf(n)))
    .replace(/\s+/g, ' ')
    .trim();
  const aliases = {
    'هجوم العمالقة': 'Attack on Titan',
    'هجوم العمالقه': 'Attack on Titan',
    'اتاك اون تايتن': 'Attack on Titan',
    'ون بيس': 'One Piece',
    ناروتو: 'Naruto',
    'قاتل الشياطين': 'Demon Slayer',
    'ديث نوت': 'Death Note',
    فريـرن: 'Frieren',
    فريرن: 'Frieren',
    'جوجوتسو كايسن': 'Jujutsu Kaisen',
    'المحقق كونان': 'Detective Conan',
    انترستيلر: 'Interstellar',
    'نادي القتال': 'Fight Club',
    'صراع العروش': 'Game of Thrones',
    'الرجل العنكبوت': 'Spider-Man',
    باتمان: 'Batman',
    'هاري بوتر': 'Harry Potter',
    المنتقمون: 'Avengers',
  };
  return Object.hasOwn(aliases, text) ? aliases[text] : text;
}
