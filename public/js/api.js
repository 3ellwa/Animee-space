// Tiny fetch wrapper for /api with in-memory caching per page session
const memo = new Map();

// Changing this makes browsers skip API copies they saved before (they used to keep some for a day).
// API responses now expire from browsers within 10 minutes, so it rarely needs changing.
const API_VERSION = '15'; // Catalogue checks and stable episode keys

export function api(path, { fresh = false } = {}) {
  const prev=memo.get(path);
  if(!fresh&&prev&&prev.until>Date.now())return prev.p;
  const transient=/^\/(?:random|episode\/[^/]+\/sources|me\/|admin\/|viewing\/)/.test(path);
  const ttl=path.includes('/servers')?30000:300000;
  const url = '/api' + path + (path.includes('?') ? '&' : '?') + 'v=' + API_VERSION;
  const p = fetch(url, { ...(fresh||path.includes('/servers')?{cache:'no-store'}:{}),headers: { Accept: 'application/json' } }).then(async (r) => {
    const data = await r.json().catch(() => ({ error: 'Bad response from server' }));
    if (!r.ok) throw Object.assign(new Error(data.error || `Request failed (${r.status})`), { status: r.status });
    return data;
  });
  if(!transient){
    memo.delete(path);memo.set(path,{p,until:Date.now()+ttl});
    if(memo.size>140)memo.delete(memo.keys().next().value);
    p.then(d=>{if(d?.issues?.length&&memo.get(path)?.p===p)memo.delete(path)},()=>{if(memo.get(path)?.p===p)memo.delete(path)});
  }
  return p;
}
