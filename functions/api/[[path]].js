import {collect,settings,publicConfig} from '../_lib/dashboard.js';
// Tenrai catalogue API with direct multi-provider playback. User accounts remain on D1.
import * as tenrai from '../_lib/providers/tenrai.js';
import * as tmdb from '../_lib/providers/tmdb.js';
import { handleAccount } from '../_lib/account.js';
import { handleReport } from '../_lib/reports.js';
import { handleCalendar } from '../_lib/calendar.js';
import {trending} from '../_lib/dashboard.js';
import {quality,recordIssue,normalizeQuery} from '../_lib/quality.js';
import {viewing} from '../_lib/viewing.js';
import {community} from '../_lib/community.js';
import { handleRequests } from '../_lib/requests.js';
import { handleNotice } from '../_lib/notice.js';
import { handleClientError, recordError, routeOf } from '../_lib/errors.js';
import { handleContinue } from '../_lib/crosssite.js';
import { publicList } from '../_lib/share.js';
import { handlePlay, popularHere } from '../_lib/popular.js';
import { handleSubs } from '../_lib/subs.js';
import * as mangadex from '../_lib/providers/mangadex.js';
import { handleImage } from '../_lib/mdimg.js';
import { handlePush } from '../_lib/push.js';
import { importAniList } from '../_lib/importers.js';
import * as megaplay from '../_lib/providers/megaplay.js';
import * as playback from '../_lib/providers/registry.js';
import { proxyStream } from '../_lib/providers/stream-proxy.js';

// Browsers keep API responses for at most 10 minutes, so a deploy reaches everyone quickly.
// The edge cache below keeps its own, longer lifetime.
const BROWSER_MAX_AGE = 600;
const browserCache = ttl => (ttl ? 'public, max-age=' + Math.min(ttl, BROWSER_MAX_AGE) : 'no-store');
const json = (data, status = 200, ttl = 0) => new Response(JSON.stringify(data), {
  status,
  headers: { 'Content-Type': 'application/json; charset=utf-8', 'Cache-Control': browserCache(ttl) },
});
async function cached(ctx, ttl, fn) {
  const cache = globalThis.caches?.default;
  const url = new URL(ctx.request.url);
  url.searchParams.set('__cachev', '18');
  if(ctx.env.playConfig?.healthAt)url.searchParams.set('__health',String(ctx.env.playConfig.healthAt));
  if(ctx.env.playConfig?.updated)url.searchParams.set('__cfg',String(ctx.env.playConfig.updated));
  const key = new Request(url.toString(), { method: 'GET' });
  if (cache) {
    const hit = await cache.match(key).catch(() => null);
    if (hit) {
      const response = new Response(hit.body, hit);
      response.headers.set('Cache-Control', browserCache(ttl));
      return response;
    }
  }
  const payload=await fn();
  if(payload?.issues?.length)return json(payload,200,60);
  const response = json(payload, 200, ttl);
  if (cache) {
    // The edge copy carries the full lifetime; the browser copy gets the short one.
    const edgeCopy = new Response(response.clone().body, response);
    edgeCopy.headers.set('Cache-Control', 'public, max-age=' + ttl);
    const put = cache.put(key, edgeCopy).catch(() => {});
    if (ctx.waitUntil) ctx.waitUntil(put);
    else await put;
  }
  return response;
}
const validId = raw => {
  const id = String(raw ?? '').trim();
  if (!/^\d{1,12}$/.test(id)) throw Object.assign(new Error('That link doesn\'t point to a title.'), { status: 400 });
  return id;
};
function episodeRef(raw) {
  const decoded = decodeURIComponent(raw || '');
  const match = decoded.match(/^(\d{1,12}):(\d{1,4})$/);
  if (!match) throw Object.assign(new Error('Invalid episode reference'), { status: 400 });
  return { animeId: validId(match[1]), episode: Number(match[2]) };
}

export async function onRequest(ctx) {
  const { request, params } = ctx;
  const url = new URL(request.url);
  const parts = Array.isArray(params.path) ? params.path : String(params.path || '').split('/').filter(Boolean);
  if(parts[0]==='viewing'&&['correction','recent'].includes(parts[1]))return quality(ctx,parts[1]);
  if(parts[0]==='viewing'&&['votes','rooms','profiles'].includes(parts[1]))return viewing(ctx);
  if(parts[0]==='trending')return trending(ctx.env);
  if(parts[0]==='community')return community(ctx);
  if (parts[0]==='metrics') return collect(ctx).catch(()=>new Response(null,{status:204}));
  if (parts[0]==='editorial') return publicConfig(ctx.env);
  if (parts[0]==='episode' && ['sources','servers'].includes(parts[2])) {
    const config=await settings(ctx.env);
    ctx={...ctx,env:{...ctx.env,playConfig:config}};
  }
  if (parts[0] === 'me' && parts[1] === 'continue' && parts.length === 2) {
    try { return await handleContinue(ctx); } catch (err) { console.error(err); return json({ items: [] }, 500); }
  }
  if (parts[0] === 'auth' || parts[0] === 'me') return handleAccount(ctx, parts);
  if (parts[0] === 'requests' || parts[0] === 'admin') return handleRequests(ctx, parts);
  if (parts[0] === 'push') return handlePush(ctx, parts);
  if (parts[0] === 'notice' && parts.length === 1) return handleNotice(ctx);
  // mangee: covers and chapter pages from MangaDex, proxied (they block hotlinking).
  if (parts[0] === 'mdimg' && parts.length === 1) {
    try { return await handleImage(request, ctx); } catch (err) { console.error(err); return new Response('Image unavailable', { status: 502 }); }
  }
  if (parts[0] === 'subs' && parts.length <= 2) {
    try { return await handleSubs(ctx, parts); } catch (err) { console.error(err); return json({ error: 'Upload failed, try again.' }, 500); }
  }
  if (parts[0] === 'play' && parts.length === 1) {
    try { return await handlePlay(request, ctx.env || {}); } catch (err) { console.error(err); return json({ ok: true }); }
  }
  if (parts[0] === 'error' && parts.length === 1) {
    try { return await handleClientError(request, ctx.env || {}); } catch { return json({ ok: true }); }
  }
  if (parts[0] === 'cal' && parts.length === 2) {
    try { return await handleCalendar(ctx, parts[1]); } catch (err) {
      console.error(err);
      return new Response('Calendar failed, try again later.', { status: 500 });
    }
  }
  if (parts[0] === 'report' && parts.length === 1) {
    try { return await handleReport(request, ctx.env || {}); } catch (err) {
      console.error(err);
      return json({ error: 'Internal error' }, 500);
    }
  }
  if (request.method !== 'GET') return json({ error: 'Method not allowed' }, 405);
  // animee's catalogue is anime (Tenrai); cinemee's is movies and TV (TMDB); mangee's is manga
  // (MangaDex). All three in the same shape.
  const cinemee = ctx.env?.SITE === 'cinemee';
  const mangee = ctx.env?.SITE === 'mangee';
  const cat = cinemee ? tmdb : mangee ? mangadex : tenrai;
  if (cinemee) tmdb.useToken(ctx.env);
  if (mangee) mangadex.useEnv(ctx.env);
  // Whether an episode (or chapter) is out: MegaPlay for anime, the catalogue for the others.
  const availability = cinemee ? tmdb : mangee ? mangadex : megaplay;
  try {
    const [a, b, c] = parts;
    if (a === 'stream-proxy' && !b) {
      try { return await proxyStream(request); }
      catch (error) { return json({ error: error?.message || 'Stream proxy failed.' }, error.status || 502); }
    }
    if (a === 'provider' && !b) return json({
      catalogue: cinemee ? { id: 'tmdb', name: 'TMDB' } : mangee ? { id: 'mangadex', name: 'MangaDex' } : { id: 'tenrai', name: 'Tenrai' },
      playback: playback.getProviderList(ctx.env || {}),
    });
    if (a === 'home' && !b) return await cached(ctx, 600, async () => {
      const result = await cat.getSeasonalAnime();
      // Genres ride along, so the home page needs one request less.
      const genres = cat.GENRES.map(([name]) => name).filter(name => !cat.BROWSE_HIDDEN.includes(name));
      return { recent: result.results, pagination: result.pagination, genres };
    });
    // "Picked for you": recommendations from up to three titles, mixed, in one request.
    if (a === 'picks' && !b) return await cached(ctx, 3600, async () => {
      const ids = [...new Set((url.searchParams.get('ids') || '').split(',').filter(id => /^\d{1,12}$/.test(id)))].slice(0, 3);
      const lists = await Promise.all(ids.map(id => cat.getExtras(id).then(x => x.recommendations || []).catch(() => [])));
      const seen = new Set();
      const results = [];
      for (let i = 0; i < 12; i++) for (const list of lists) {
        const rec = list[i];
        if (rec && !seen.has(String(rec.id))) { seen.add(String(rec.id)); results.push(rec); }
      }
      return { results };
    });
    // Whether the next episode is out, for several shows at once (?items=id:ep,id:ep).
    if (a === 'next-out' && !b) return await cached(ctx, 1800, async () => {
      const items = (url.searchParams.get('items') || '').split(',').map(x => x.split(':'))
        .filter(([id, ep]) => /^\d{1,12}$/.test(id) && /^\d{1,4}$/.test(ep)).slice(0, 8);
      const out = {};
      await Promise.all(items.map(async ([id, ep]) => {
        try { const d = await availability.getEpisodeAvailability(id, ep); out[`${id}:${ep}`] = Boolean(d.sub || d.dub); }
        catch { out[`${id}:${ep}`] = false; }
      }));
      return { out };
    });
    if (a === 'directory' && b) {
      const q = (url.searchParams.get('q') || '').trim().slice(0,80);
      const page = Math.min(100,Math.max(1,parseInt(url.searchParams.get('page'),10)||1));
      if (!c && !q) return json({items:[]});
      return await cached(ctx,1800,()=>cat.directory(b,c,q,page));
    }
    if (a === 'search' && !b) return await cached(ctx, 600, async () => {
      const p = url.searchParams;
      const original=p.get('q');
      const query=mangee||!original?original:normalizeQuery(original);
      const search=text=>cat.searchAnime({
        query: text, page: p.get('page'), type: p.get('type'), status: p.get('status'),
        rating: p.get('rating'), season: p.get('season'), year: p.get('year'), score: p.get('score'),
        genres: p.get('genres') || p.get('genre'), order: p.get('order'),
        minutes:p.get('minutes'), lang:p.get('lang'), letter: p.get('letter'), studio: p.get('studio'),
      });
      let data=await search(query);
      if(!mangee&&original&&original!==query&&!data.results?.length)data=await search(original);
      if(!mangee&&Array.isArray(data.results))data={...data,results:[...new Map(data.results.map(x=>[String(x.id),x])).values()]};
      return data;
    });
    if (a === 'list' && b && !c) return await cached(ctx, 1800, async () => cat.getList(b, url.searchParams.get('limit')));
    if (a === 'schedule' && !b) return await cached(ctx, 1800, async () => cat.getSchedule(url.searchParams.get('day')));
    if (a === 'random' && !b) return json(await cat.getRandom());
    if (a === 'import' && b === 'anilist' && !c) return json(await importAniList(url.searchParams.get('user')));
    // Hidden themes stay searchable (?genres=Harem works) but get no chip of their own.
    if (a === 'genres' && !b) return json({ genres: cat.GENRES.map(([name]) => name).filter(name => !cat.BROWSE_HIDDEN.includes(name)) }, 200, 86400);
    // How many episodes MegaPlay can play in sub and dub (checked against the listed count).
    if (a === 'anime' && b && c === 'availability') return await cached(ctx, 3600, async () => {
      if (cinemee) return tmdb.getAvailability(validId(b));
      if (mangee) return mangadex.getAvailability(validId(b));
      const { total } = await cat.getEpisodes(validId(b));
      return megaplay.getAvailability(b, total);
    });
    // Whether one episode plays, for "new episode" badges.
    if (a === 'anime' && b && c === 'available') return await cached(ctx, 1800, async () =>
      availability.getEpisodeAvailability(validId(b), url.searchParams.get('ep')));
    if (a === 'anime' && b && c === 'seasons') return await cached(ctx, 86400, async () => cat.getSeasons(validId(b)));
    if (cinemee && a === 'person' && b && !c) return await cached(ctx, 3600, () => tmdb.getPerson(b));
    if (cinemee && a === 'anime' && b && c === 'credits') {
      const group = url.searchParams.get('group') === 'crew' ? 'crew' : 'cast';
      const page = Math.max(1, parseInt(url.searchParams.get('page'), 10) || 1);
      return await cached(ctx, 3600, () => tmdb.getCredits(validId(b), group, page));
    }
    if (a === 'anime' && b && c === 'extras') return await cached(ctx, 3600, async () => cat.getExtras(validId(b)));
    if (a === 'anime' && b && !c) return await cached(ctx, 3600, async () => cat.getAnimeWithCount(validId(b)));
    // mangee: ?lang=en | ar | en,ar picks the chapter languages.
    if (a === 'anime' && b && c === 'episodes') return await cached(ctx, mangee ? 900 : 1800, async () => {
      const d=await cat.getEpisodes(validId(b),url.searchParams.get('lang'));
      if(cinemee&&d.issues?.length&&ctx.waitUntil)ctx.waitUntil(Promise.all(d.issues.map(kind=>recordIssue(ctx.env,b,kind))).catch(()=>{}));
      return d;
    });
    // mangee: one chapter's pages (on our image proxy). The page server address MangaDex gives
    // lasts about 15 minutes, so this is kept for 4.
    if (mangee && a === 'episode' && b && c === 'pages') return await cached(ctx, 240, async () => {
      const reference = episodeRef(b);
      return mangadex.getPages(reference.animeId, reference.episode, url.searchParams.get('lang'), url.searchParams.get('quality'));
    });
    if (a === 'episode' && b && c === 'servers') return await cached(ctx, 600, async () => {
      const reference = episodeRef(b);
      // Enforce the catalogue's strict SFW gate even when the API is called directly.
      await cat.getAnime(reference.animeId);
      return { episodeId: b, servers: await playback.getServers(reference.animeId, reference.episode, ctx.env || {}) };
    });
    if (a === 'episode' && b && c === 'sources') {
      // Do not edge-cache playback URLs: some providers issue short-lived,
      // request-context-bound stream tokens that must be resolved per viewer.
      const reference = episodeRef(b);
      // A direct playback URL must not bypass the strict SFW catalogue check.
      await cat.getAnime(reference.animeId);
      const language = url.searchParams.get('category') === 'dub' ? 'dub' : 'sub';
      const server = url.searchParams.get('server') || 'megaplay';
      // No preference: the server list order (ad-free servers first).
      const preferred = url.searchParams.get('preferred') || '';
      // The show's AniList ID, found by the browser (AniList refuses Cloudflare's servers).
      const al = url.searchParams.get('al');
      const opts = { aniListId: /^\d{1,9}$/.test(al || '') ? al : null };
      if (server === 'auto') {
        return json(await playback.getFallbackSource(reference.animeId, reference.episode, preferred, language, ctx.env || {}, opts));
      }
      return json({
        episodeId: b,
        ...await playback.getDirectSources(reference.animeId, reference.episode, server, language, ctx.env || {}, opts),
      });
    }
    if (a === 'popular-here' && !b) return await cached(ctx, 1800, async () => popularHere(ctx.env || {}, cat));
    // A shared list (only when its owner turned sharing on; see share.js).
    // Not edge-cached, so turning sharing off takes effect at once.
    if (a === 'u' && b && !c) return json(await publicList(ctx.env || {}, b, cat));
    if (a === 'batch' && !b) return await cached(ctx, 600, async () => {
      const ids = [...new Set((url.searchParams.get('ids') || '').split(',').filter(id => /^\d{1,12}$/.test(id)))].slice(0, 6);
      const results = [];
      for (const id of ids) {
        try { results.push(await cat.getAnime(id)); } catch { /* return the successful portion */ }
      }
      return { results };
    });
    return json({ error: 'Not found' }, 404);
  } catch (error) {
    // Upstream timeouts are a gateway problem, not an Animee crash.
    const timedOut = error?.name === 'TimeoutError' || error?.name === 'AbortError';
    const status = error.status || (timedOut ? 504 : 500);
    if (status === 500) console.error('Animee API failure', url.pathname, error?.stack || error);
    // Counted per route and day for the admin page (5xx only: "not found" is normal).
    if (status >= 500) {
      const counted = recordError(ctx.env || {}, 'api', `${routeOf(url.pathname)} (${status})`);
      if (ctx.waitUntil) ctx.waitUntil(counted); else counted.catch(() => {});
    }
    return json({ error: status === 500 ? 'The catalogue had a problem. Try again shortly.' : timedOut && !error.status ? 'An upstream service did not respond in time.' : error.message }, status);
  }
}
