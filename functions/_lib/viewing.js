import { currentUser, usersDb } from './auth.js';
const reply = (data, status = 200) =>
  Response.json(data, { status, headers: { 'Cache-Control': 'private,no-store' } });
const fail = (error, status = 400) => reply({ error }, status);
export const options = (o) =>
  Object.fromEntries(
    Object.entries(o || {}).filter(([k, v]) =>
      ['hideStarted', 'showContinue', 'skipFiller'].includes(k)
        ? typeof v === 'boolean'
        : k === 'titles'
          ? ['english', 'japanese'].includes(v)
          : k === 'countdown' && ['3', '5', '10', '15'].includes(String(v)),
    ),
  );
export async function viewing({ request, env }) {
  const db = usersDb(env),
    site = env.SITE,
    action = new URL(request.url).pathname.split('/').pop();
  if (!['cinemee', 'animee'].includes(site)) return fail('Unavailable', 404);
  if (action === 'rooms') {
    const { results } = await db
      .prepare(
        'SELECT code,title_id,episode,n FROM open_rooms WHERE site=? AND expires>? ORDER BY n DESC LIMIT 30',
      )
      .bind(site, Date.now())
      .all();
    return reply({ results });
  }
  const user = await currentUser(request, env);
  if (request.method === 'GET') {
    if (action === 'votes') {
      const { results } = await db
        .prepare(
          'SELECT title_id,count(*) votes,max(uid=?) mine FROM title_votes WHERE site=? GROUP BY title_id ORDER BY votes DESC LIMIT 60',
        )
        .bind(user?.id || 0, site)
        .all();
      return reply({ results });
    }
    if (!user) return fail('Sign in', 401);
    const { results } = await db
      .prepare('SELECT slot,name,avatar,accent FROM viewers WHERE site=? AND uid=? ORDER BY slot')
      .bind(site, user.id)
      .all();
    return reply({ results });
  }
  if (
    !user ||
    request.method !== 'POST' ||
    request.headers.get('origin') !== new URL(request.url).origin ||
    !request.headers.get('Content-Type')?.includes('application/json')
  )
    return fail('Sign in again', 403);
  const raw = await request.text();
  if (raw.length > 2000) return fail('Too large');
  let b;
  try {
    b = JSON.parse(raw);
  } catch {
    return fail('Invalid data');
  }
  if (user.id !== b?.owner) return fail('Account changed', 403);
  if (action === 'votes') {
    if (!/^[1-9]\d{0,11}$/.test(String(b.id))) {
      const cfg = await db.prepare('SELECT settings FROM editorial WHERE site=?').bind(site).first();
      if (!JSON.parse(cfg?.settings || '{}').proposals?.some((x) => '@' + x === b.id))
        return fail('Invalid title');
    }
    if (env.METRIC_LIMITER && !(await env.METRIC_LIMITER.limit({ key: 'vote:' + user.id })).success)
      return fail('Slow down', 429);
    await db
      .prepare(
        b.remove
          ? 'DELETE FROM title_votes WHERE site=? AND title_id=? AND uid=?'
          : 'INSERT OR IGNORE INTO title_votes SELECT ?,?,?,unixepoch()',
      )
      .bind(site, String(b.id), user.id)
      .run();
    return reply({ ok: true });
  }
  if (
    !Number.isInteger(b.slot) ||
    b.slot < 0 ||
    b.slot > 4 ||
    !['moon', 'sun', 'star', 'comet', 'planet'].includes(b.avatar) ||
    !['default', 'mint', 'sky', 'peach', 'lilac'].includes(b.accent) ||
    !String(b.name || '').trim()
  )
    return fail('Choose a name and color.');
  await db
    .prepare(
      'INSERT INTO viewers(site,uid,slot,name,avatar,accent) VALUES(?,?,?,?,?,?) ON CONFLICT(site,uid,slot) DO UPDATE SET name=excluded.name,avatar=excluded.avatar,accent=excluded.accent',
    )
    .bind(site, user.id, b.slot, String(b.name).trim().slice(0, 24), b.avatar, b.accent)
    .run();
  return reply({ ok: true });
}
