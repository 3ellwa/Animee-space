// Anonymous counters. No account IDs, full URLs, party codes or playback URLs.
export let config = {};
let enabled = false,
  queue = [],
  timer,
  activeUntil = 0,
  mode = 'browse',
  lastPulse = 0,
  member = false,
  source = 'direct';
const day = () => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Africa/Cairo' }).format(new Date());
function stored(key, initial, storage = localStorage) {
  try {
    const raw = storage.getItem('metrics:' + key);
    if (raw) return JSON.parse(raw);
    storage.setItem('metrics:' + key, JSON.stringify(initial));
  } catch {}
  return initial;
}
let identity, session, cohort;
function renew() {
  const now = Date.now();
  identity = stored('browser', { id: crypto.randomUUID(), until: now + 30 * 86400000 });
  if (identity.until < now) {
    localStorage.removeItem('metrics:browser');
    return renew();
  }
  cohort = stored('first', day());
  const s = stored('session', { id: crypto.randomUUID(), at: now }, sessionStorage);
  session = now - s.at > 1800000 ? crypto.randomUUID() : s.id;
  sessionStorage.setItem('metrics:session', JSON.stringify({ id: session, at: now }));
}
export async function boot() {
  try {
    config = await fetch('/api/editorial', { signal: AbortSignal.timeout(2500) }).then((r) =>
      r.ok ? r.json() : {},
    );
  } catch {}
  if (
    location.pathname === '/admin' ||
    config.metricsOff ||
    navigator.globalPrivacyControl ||
    navigator.doNotTrack === '1'
  )
    return;
  try {
    if (localStorage.getItem('metrics:off')) return;
    renew();
    const host = document.referrer ? new URL(document.referrer).hostname : '';
    source =
      !host || host === location.hostname
        ? 'direct'
        : (host.endsWith('animee.space') || host.endsWith('.endermost.space'))
          ? 'sibling'
          : /google|bing|yahoo|duckduckgo/.test(host)
            ? 'search'
            : /discord/.test(host)
              ? 'discord'
              : /facebook|twitter|reddit|tiktok|instagram|^x\.com/.test(host)
                ? 'social'
                : 'referral';
    enabled = true;
  } catch {
    return;
  }
  window.addEventListener('pagehide', () => flush(true));
  document.addEventListener('visibilitychange', () => {
    if (document.hidden) flush(true);
    else flush();
  });
  setInterval(() => {
    if (!document.hidden && Date.now() - lastPulse > 90000) flush();
  }, 30000);
  document.addEventListener('click', (e) => {
    const a = e.target.closest('a[href]');
    if (!a) return;
    if (a.hostname !== location.hostname) {
      if (a.hostname.endsWith('animee.space') || a.hostname.endsWith('.endermost.space')) event('cross', a.hostname);
      return;
    }
    if (location.pathname === '/' && !e.target.closest('button,[data-save],.x')) {
      const slot =
        a.closest('.shelf')?.id || (a.closest('.slide') ? 'spotlight' : a.matches('.cont') ? 'continue' : '');
      const id =
        a.dataset.card ||
        a.closest('.slide')?.dataset.id ||
        a.pathname.match(/^\/(?:watch|anime|movie|tv)\/(\d+)/)?.[1];
      if (slot && id) {
        event('shelfClick', slot);
        try {
          sessionStorage.setItem('metrics:shelf', JSON.stringify({ slot, id, at: Date.now() }));
        } catch {}
      }
    }
    if (a.closest('.slide')) event('spotlight', 'Spotlight');
    if (a.closest('#picked,#extras-recs,#watch-recs')) event('recommendation', 'Recommendations');
    if (a.matches('.cont')) event('resume', 'Continue');
    if (a.closest('#related')) event('related', 'Related');
  },true);
}
let lastPage,
  lastPageAt = 0;
export function page(route, signed) {
  member = !!signed;
  if (route === 'admin') {
    enabled = false;
    queue = [];
    return;
  }
  if (lastPage === location.href && Date.now() - lastPageAt < 4000) return;
  lastPage = location.href;
  lastPageAt = Date.now();
  event(
    'page',
    !route
      ? 'home'
      : 'watch read browse schedule list settings stats search anime manga movie tv actor person studio character account random creator collection'
            .split(' ')
            .includes(route)
        ? route
        : 'other',
  );
  if (document.documentElement.classList.contains('tv')) event('tv', 'TV mode');
}
export function event(k, label = '', id = '', seg = '', v = 0) {
  if (!enabled || location.pathname === '/admin') return;
  if (k === 'seconds' || k === 'started' || k === 'pages' || k === 'chapter') {
    activeUntil = Date.now() + 90000;
    mode = k === 'chapter' || k === 'pages' ? 'read' : 'watch';
  }
  const e = { k, label: String(label || '').slice(0, 80), id: String(id), seg: String(seg).slice(0, 48), v };
  if (queue.length < 24) queue.push(e);
  if (queue.length >= 20) flush();
  else if (!timer) timer = setTimeout(() => flush(), 4000);
}
function flush(keepalive = false) {
  clearTimeout(timer);
  timer = null;
  if (!enabled || location.pathname === '/admin') return;
  try {
    if (localStorage.getItem('metrics:off')) {
      enabled = false;
      queue = [];
      return;
    }
    renew();
    lastPulse = Date.now();
    const payload = {
      events: queue.splice(0),
      sid: session,
      bid: identity.id,
      cohort,
      source,
      member,
      tv: document.documentElement.classList.contains('tv'),
      activity: activeUntil > Date.now() ? mode : 'browse',
    };
    fetch('/api/metrics', {
      method: 'POST',
      credentials: 'omit',
      keepalive,
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload),
    }).catch(() => {});
  } catch {}
}
let query, queryAt;
export function searched(text, count, approximate) {
  query = String(text || '')
    .trim()
    .toLowerCase()
    .replace(/\s+/g, ' ');
  if (!/^[\p{L}\p{N} .:'!?-]{2,60}$/u.test(query) || /\d{5}|https?|www\.|[.]\w{2,}$/i.test(query)) {
    query = '';
    return;
  }
  queryAt = Date.now();
  event('search', query, '', /[\u0600-\u06ff]/.test(query) ? 'Arabic' : 'Other');
  if (!count) event('empty', query);
  if (approximate) event('typo', query);
}
let test;
export function exposure(name,arm){
 if(enabled){test={arm:name+' · '+arm,at:Date.now()};event('layoutView',test.arm)}
}
export function started(a) {
  if(test&&Date.now()-test.at<1800000){event('layoutPlay',test.arm);test=null}
  if (enabled)
    try {
      const k = 'metrics:shelf',
        s = JSON.parse(sessionStorage.getItem(k) || 'null');
      if (s && String(s.id) === String(a.id) && Date.now() - s.at < 1800000) {
        event('shelfPlay', s.slot);
        sessionStorage.removeItem(k);
      }
    } catch {}
  if (query && Date.now() - queryAt < 600000) {
    event('converted', query);
    query = '';
  }
  if (!enabled) return;
  try {
    const key = 'metrics:titles',
      d = day(),
      data = JSON.parse(localStorage.getItem(key) || '{}');
    const ids = data.day === d ? data.ids : [];
    if (!ids.includes(a.id)) {
      event('viewer', a.title, a.id);
      ids.push(a.id);
      localStorage.setItem(key, JSON.stringify({ day: d, ids }));
    }
  } catch {}
}
export function telemetry(a) {
  let last = 0,
    partial = 0,
    time = 0,
    stamp = 0,
    server = '',
    season = 0,
    episode = 0,
    began = false,
    failed = false,
    milestone = 0,
    minutes = 0;
  const track = (k, v = 0) =>
    event(k, a.title, a.id, server + '|' + (season ? 'S' + season + ' · ' : '') + episode, v);
  return {
    attempt(s, ep, seasonNumber) {
      if (partial >= 1) track('seconds', Math.floor(partial));
      if (stamp && !began && !failed) track('unknown');
      server = s;
      episode = ep;
      season = seasonNumber;
      stamp = Date.now();
      began = false;
      failed = false;
      last = 0;
      partial = 0;
      time = 0;
      milestone = 0;
      minutes = 0;
      track('attempt');
    },
    start(s, lang) {
      if (began) return;
      began = true;
      if (server !== s) {
        track('unknown');
        server = s;
        track('attempt');
      }
      track('started');
      track('startup', Date.now() - stamp);
      event('language', lang);
      started(a);
      for (const g of (a.genres || []).slice(0, 3)) event('genre', g);
    },
    fail() {
      if (!failed && stamp) {
        failed = true;
        track('failed');
      }
    },
    switch() {
      track('switched');
    },
    progress(t, d, ep) {
      if (!began || ep !== episode || !Number.isFinite(t)) return;
      const now = Date.now(),
        delta = t - time;
      if (last && delta > 0 && delta <= Math.max(5, ((now - last) / 1000) * 2 + 2))
        partial += Math.min(delta, (now - last) / 1000);
      last = now;
      time = t;
      if (partial >= 30) {
        track('seconds', Math.floor(partial));
        minutes += partial;
        partial = 0;
        if (minutes >= 600 && minutes < 640) {
          track('tenmin');
          minutes = 700;
        }
      }
      if (d > 0 && Math.floor((t / d) * 4) > milestone) {
        milestone = Math.floor((t / d) * 4);
        event('progression', a.title, a.id, String(milestone * 25));
      }
    },
    end() {
      track('ended');
    },
    close() {
      if (stamp && !began && !failed) track('unknown');
      if (partial >= 1) track('seconds', Math.floor(partial));
      activeUntil = 0;
    },
  };
}
