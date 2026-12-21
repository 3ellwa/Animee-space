// my.animee.space: the download page for MySpace for Windows.
//
//   /              the page (public/sites/my/index.html, its my.css and my.js)
//   /latest.json   newest release: { version, size, url, published }
//   /download      straight to the newest installer on GitHub
//
// Releases live on GitHub (Endermost/Animee-space); the answer is kept at the edge 10 minutes.

export const REPO = 'Endermost/Animee-space';
export const INSTALLER = 'MySpaceApp-win-Setup.exe';
const releaseUrl = version => `https://github.com/${REPO}/releases/download/app-v${version}/${INSTALLER}`;
// Always keep a working, verified installer when GitHub's shared API quota runs out.
const fallback = { version: '2.1.1', url: releaseUrl('2.1.1'), size: null, published: null };

/** Electron uses GitHub's latest release. Velopack has a separate app-v channel. */
export function pickRelease(json) {
  const releases = Array.isArray(json) ? [...json] : [json];
  releases.sort((a, b) => String(b?.tag_name).localeCompare(String(a?.tag_name), "en", { numeric: true }));
  for (const r of releases) {
    const version = /^app-v(\d+\.\d+\.\d+)$/.exec(r?.tag_name)?.[1];
    if (!version || r.draft || !Array.isArray(r.assets)) continue;
    const url = releaseUrl(version);
    const asset = r.assets.find(a => a.name === INSTALLER && a.browser_download_url === url);
    if (asset) return { version, size: asset.size || null, url, published: r.published_at || null };
  }
  return { version: null };
}

export async function latestRelease(ctx) {
  const cache = globalThis.caches?.default;
  const key = new Request('https://my.endermost.space/__latest?v=endermost-winui-2.1.1');
  const hit = cache && await cache.match(key).catch(() => null);
  if (hit) return hit.json();
  let info = fallback;
  try {
    const res = await fetch(`https://api.github.com/repos/${REPO}/releases`, {
      headers: { 'User-Agent': 'animee-space', Accept: 'application/vnd.github+json' },
      signal: AbortSignal.timeout(3000),
    });
    if (res.ok) {
      const found = pickRelease(await res.json());
      if (found.url && found.version.localeCompare(fallback.version, 'en', { numeric: true }) >= 0) info = found;
    }
  } catch { /* The verified Windows release remains available without the API. */ }
  if (cache) ctx.waitUntil(cache.put(key, new Response(JSON.stringify(info), { headers: { 'Cache-Control': 'public, max-age=120', 'Content-Type': 'application/json' } })).catch(() => {}));
  return info;
}

/** Answers every request on my.animee.space. `file(key, site)` serves a bundled file. */
export async function handleMy(request, url, ctx, file) {
  const json = (data) => new Response(JSON.stringify(data), { headers: { 'Content-Type': 'application/json', 'Cache-Control': 'public, max-age=60', 'Access-Control-Allow-Origin': '*' } });
  if (url.pathname === '/latest.json') return json(await latestRelease(ctx));
  if (url.pathname === '/download') {
    const r = await latestRelease(ctx);
    return Response.redirect(r.url, 302);
  }
  if (url.pathname === '/sitemap.xml') return new Response('<?xml version="1.0" encoding="UTF-8"?><urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9"><url><loc>https://my.endermost.space/</loc></url></urlset>', { headers: { 'Content-Type': 'application/xml; charset=utf-8' } });
  if (url.pathname === '/robots.txt') return new Response('User-agent: *\nAllow: /\nSitemap: https://my.endermost.space/sitemap.xml\n', { headers: { 'Content-Type': 'text/plain; charset=utf-8' } });
  const key = url.pathname === '/' ? '/index.html' : url.pathname;
  if (key.startsWith('/sites/')) return null;
  // The page and its own files, plus the shared fonts.
  if (key === '/index.html' || key === '/my.css' || key === '/my.js' || key === '/og.png' || key.startsWith('/icons/') || key.startsWith('/fonts/')) {
    return file(key, 'my', request);
  }
  return null;
}
