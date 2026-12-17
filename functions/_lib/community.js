import { currentUser, usersDb } from './auth.js';
const reply = (v, status = 200) =>
  Response.json(v, { status, headers: { 'Cache-Control': 'private, no-store' } });
const error = (error, status = 400) => reply({ error }, status);
const slug = (x) => /^[a-f0-9]{16}$/.test(String(x));
const title = (x) => /^[1-9]\d{0,11}$/.test(String(x));
const fields = 'p.id,p.title_id,p.episode,p.kind,p.body,p.spoiler,p.created,p.author,p.board,u.name';
export async function community({ env, request }) {
  const db = usersDb(env),
    site = env.SITE,
    url = new URL(request.url),
    q = url.searchParams;
  if (!['animee', 'cinemee'].includes(site)) return error('Unavailable', 404);
  const sql = (s, ...a) => db.prepare(s).bind(...a);
  const user = await currentUser(request, env);
  const mine =
    user && (await sql('SELECT slug,banner FROM profiles WHERE site=? AND uid=?', site, user.id).first());
  const me = mine?.slug || '';
  const mutual = async (other) =>
    !!me &&
    !!(await sql(
      'SELECT 1 FROM connections a JOIN connections b ON a.owner=b.target AND a.target=b.owner WHERE a.owner=? AND a.target=?',
      me,
      other,
    ).first());
  if (request.method === 'GET') {
    const id = q.get('title'),
      ep = Number(q.get('episode') || 0),
      who = q.get('profile') || me;
    if (id && (!title(id) || !Number.isSafeInteger(ep) || ep < 0)) return error('Invalid title');
    const people = await sql(
      'SELECT a.slug,a.banner,u.name,EXISTS(SELECT 1 FROM connections WHERE owner=? AND target=a.slug) following,EXISTS(SELECT 1 FROM connections WHERE owner=a.slug AND target=?) follows FROM profiles a JOIN users u ON u.id=a.uid WHERE a.site=? AND (a.slug=? OR following OR follows OR u.name=?) ORDER BY (a.slug=? OR u.name=?) DESC, following DESC LIMIT 100',
      me,
      me,
      site,
      who,
      (q.get('find') || '').trim().toLowerCase(),who,(q.get('find') || '').trim().toLowerCase(),
    ).all();
    const profile = people.results.find((p) => p.slug === who);
    const feed = q.has('feed');
    const scope = id
      ? "p.title_id=? AND p.episode=? AND p.kind IN ('review','discussion')"
      : feed
        ? "p.author IN (SELECT target FROM connections WHERE owner=?) AND p.kind IN ('review','pick')"
        : "((p.author=? AND p.kind='review') OR (p.board=? AND p.kind='pick'))";
    const posts = await sql(
      'SELECT ' +
        fields +
        ' FROM community_posts p JOIN profiles a ON a.slug=p.author JOIN users u ON u.id=a.uid WHERE p.site=? AND p.flagged=0 AND ' +
        scope +
        ' ORDER BY p.created DESC LIMIT 60',
      site,
      ...(id ? [id, ep] : feed ? [me] : [who, who]),
    ).all();
    return reply({
      me,
      profile,
      people: people.results,
      posts: posts.results,
      canEdit: !!me && (who === me || (await mutual(who))),
    });
  }
  if (request.method !== 'POST' || !user) return error('Sign in first', 401);
  if (
    request.headers.get('origin') !== url.origin ||
    !request.headers.get('content-type')?.includes('application/json')
  )
    return error('Bad origin', 403);
  if (env.METRIC_LIMITER && !(await env.METRIC_LIMITER.limit({ key: 'community:' + user.id })).success)
    return error('Try later', 429);
  const raw = await request.text();
  if (raw.length > 4000) return error('Message too long');
  let b;
  try {
    b = JSON.parse(raw);
  } catch {
    return error('Invalid message');
  }
  if (!b || b.owner !== user.id) return error('Refresh after switching accounts', 403);
  const { action, target } = b;
  if (action === 'publish') {
    if (!['dusk', 'ocean', 'orchid', 'forest'].includes(b.banner)) return error('Select a banner');
    await sql(
      'INSERT INTO profiles VALUES(?,?,?,?) ON CONFLICT(site,uid) DO UPDATE SET banner=excluded.banner',
      site,
      user.id,
      crypto.randomUUID().replaceAll('-', '').slice(0, 16),
      b.banner,
    ).run();
    return reply({ ok: true });
  }
  if (!me) return error('Create a public profile first', 403);
  if (action === 'erase') {
    await db.batch([
      sql('DELETE FROM community_posts WHERE author=? OR board=?', me, me),
      sql('DELETE FROM connections WHERE owner=? OR target=?', me, me),
      sql('DELETE FROM profiles WHERE slug=?', me),
    ]);
  } else if (action === 'follow' || action === 'unfollow') {
    if (!slug(target) || target === me) return error('Invalid profile');
    await (
      action === 'follow'
        ? sql(
            'INSERT OR IGNORE INTO connections SELECT ?,slug FROM profiles WHERE site=? AND slug=?',
            me,
            site,
            target,
          )
        : sql('DELETE FROM connections WHERE owner=? AND target=?', me, target)
    ).run();
  } else if (action === 'remove') {
    await sql(
      'DELETE FROM community_posts WHERE site=? AND id=? AND (author=? OR board=?)',
      site,
      String(b.id),
      me,
      me,
    ).run();
  } else if (action === 'report') {
    await sql(
      'UPDATE community_posts SET flagged=1 WHERE site=? AND id=? AND author<>?',
      site,
      String(b.id),
      me,
    ).run();
  } else if (['review', 'discussion', 'pick'].includes(action)) {
    const ep = action === 'discussion' ? Number(b.episode) : 0;
    const board = action === 'pick' ? String(target || me) : me;
    if (!title(b.title) || !Number.isSafeInteger(ep) || ep < 0 || ep > 1000000)
      return error('Invalid title or episode');
    if (board !== me && (!slug(board) || !(await mutual(board))))
      return error('Only mutual follows can contribute', 403);
    const body = action === 'pick' ? '' : String(b.body || '').trim();
    if (action !== 'pick' && (!body || body.length > 800 || /https?:|www\.|@|\d{8}/i.test(body)))
      return error('Use 1–800 characters without links or contact details.');
    const now = Math.floor(Date.now() / 1000);
    if (
      (await sql('SELECT count(*) n FROM community_posts WHERE author=? AND created>?', me, now - 60).first())
        .n >= 8
    )
      return error('Please slow down', 429);
    const suffix =
      action === 'review'
        ? " ON CONFLICT(author,title_id) WHERE kind='review' DO UPDATE SET body=excluded.body,spoiler=excluded.spoiler,created=excluded.created"
        : ' ON CONFLICT DO NOTHING';
    await sql(
      'INSERT INTO community_posts VALUES(?,?,?,?,?,?,?,?,?,?,0)' + suffix,
      crypto.randomUUID(),
      site,
      me,
      board,
      String(b.title),
      ep,
      action,
      body,
      Number(!!b.spoiler),
      now,
    ).run();
  } else return error('Unknown action');
  return reply({ ok: true });
}
export async function moderate(env, body) {
  const db = usersDb(env);
  if (body) {
    if (!['restore', 'delete'].includes(body.action)) return error('Invalid action');
    await db
      .prepare(
        (body.action === 'restore' ? 'UPDATE community_posts SET flagged=0' : 'DELETE FROM community_posts') +
          ' WHERE site=? AND id=? AND flagged=1',
      )
      .bind(env.SITE, String(body.id))
      .run();
    return reply({ ok: true });
  }
  const { results } = await db
    .prepare(
      'SELECT id,title_id,body,kind FROM community_posts WHERE site=? AND flagged=1 ORDER BY created LIMIT 60',
    )
    .bind(env.SITE)
    .all();
  return reply({ results });
}
