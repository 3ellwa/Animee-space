import { DatabaseSync } from 'node:sqlite';
import { readFileSync } from 'node:fs';
import assert from 'node:assert/strict';
import { chromium } from 'playwright-core';
import { brandShell } from '../functions/_lib/site.js';
import { collect, dashboard, edit, maintain, settings } from '../functions/_lib/dashboard.js';
const db = new DatabaseSync(':memory:');
for (const f of [
  '0001_accounts',
  '0006_progress_reset',
  '0007_dashboard',
  '0008_community',
  '0009_viewing',
  '0010_quality',
])
  db.exec(readFileSync('migrations/' + f + '.sql', 'utf8'));
db.exec('CREATE TABLE plays(anime_id,day,n)');
const DB = {
  prepare(sql) {
    const q = db.prepare(sql);
    function bind(...a) {
      return {
        all: async () => ({ results: q.all(...a) }),
        run: async () => q.run(...a),
        first: async () => q.get(...a),
      };
    }
    return { ...bind(), bind };
  },
  batch: (arr) => Promise.all(arr.map((st) => st.all())),
};
import { handleRequests } from '../functions/_lib/requests.js';
const env = { DB, ADMIN_KEY: crypto.randomUUID(), SITE: 'cinemee', VERSION: { id: 'test' } };
const origin = 'https://cinemee.invalid';
import { community, moderate } from '../functions/_lib/community.js';
import { sessionCookie } from '../functions/_lib/auth.js';
import { trending } from '../functions/_lib/dashboard.js';
import { getServers } from '../functions/_lib/providers/registry.js';
env.SESSION_SECRET = crypto.randomUUID();
db.exec("INSERT INTO users (id,name,pass,created) VALUES (1,'alice','test',0),(2,'bob','test',0)");
import { viewing } from '../functions/_lib/viewing.js';
import { handleAccount } from '../functions/_lib/account.js';
import { PartyRoom } from '../functions/_lib/party.js';
import { quality } from '../functions/_lib/quality.js';
async function signed(path, b, id = 1) {
  const cookie = (await sessionCookie(env, { id, ver: 1 }, origin)).split(';')[0];
  const ctx = {
    env,
    request: new Request(origin + '/api/' + path, {
      headers: { origin, cookie, 'content-type': 'application/json' },
      ...(b ? { method: 'POST', body: JSON.stringify({ owner: id, ...b }) } : {}),
    }),
  };
  if (/^viewing\/(recent|correction)/.test(path)) return quality(ctx, path.split('?')[0].split('/')[1]);
  return path.startsWith('viewing') ? viewing(ctx) : handleAccount(ctx, path.split('?')[0].split('/'));
}
assert.equal(
  (await signed('viewing/profiles', { slot: 1, name: 'Secondary', avatar: 'star', accent: 'mint' })).status,
  200,
);
assert.equal(
  (
    await signed('me/sync?viewer=1', {
      prefs: 2,
      options: { titles: 'japanese' },
      rows: [{ a: '551', s: 2, u: 123 }],
    })
  ).status,
  200,
);
const lib = await (await signed('me/library?viewer=1')).json();
assert.equal(lib.rows.length, 1);
assert.equal(lib.viewer.options.titles, 'japanese');
assert.equal((await (await signed('me/library?viewer=0')).json()).rows.length, 0);
assert.equal((await signed('me/library?viewer=1', null, 2)).status, 404);
assert.equal((await signed('me/library?viewer=-1')).status, 400);
const recent = 'viewing/recent?viewer=1&owner=1';
for (let id = 101; id < 113; id++) assert.equal((await signed(recent, { id })).status, 200);
assert.equal((await (await signed(recent)).json()).ids.length, 10);
assert.equal((await signed(recent, null, 2)).status, 403);
assert.deepEqual((await (await signed('viewing/recent?owner=1')).json()).ids, []);
await signed(recent, { clear: true });
assert.deepEqual((await (await signed(recent)).json()).ids, []);
assert.equal((await signed('viewing/correction?owner=1', { id: 551, kind: 'Wrong poster' })).status, 200);
for (const id of [1, 1, 2]) await signed('viewing/votes', { id: 551 }, id);
assert.equal((await (await signed('viewing/votes')).json()).results[0].votes, 2);
const roomData = new Map([['controls', { code: 'ABCDEF', site: 'cinemee' }]]);
const socket = (id) => ({
  send() {},
  close(c) {
    this.closed = c;
  },
  deserializeAttachment() {
    return { id, resume: id.repeat(32) };
  },
});
const host = socket('a'),
  guest = socket('b');
const room = new PartyRoom(
  {
    storage: { get: (k) => roomData.get(k), put: (k, v) => roomData.set(k, v) },
    getWebSockets: () => [host, guest],
    getTags: (s) => (s === host ? ['host'] : []),
  },
  { DB },
);
const sendRoom = (s, m) => room.webSocketMessage(s, JSON.stringify(m));
await sendRoom(guest, { type: 'lock' });
assert.ok(!roomData.get('controls').locked);
await sendRoom(host, { type: 'state', show: '551', ep: 1, t: 12 });
await sendRoom(host, { type: 'public' });
assert.equal((await (await signed('viewing/rooms')).json()).results.length, 1);
await sendRoom(host, { type: 'poll', choices: ['One', 'Two'] });
await sendRoom(guest, { type: 'vote', i: 0 });
await sendRoom(guest, { type: 'vote', i: 1 });
assert.deepEqual(Object.values(roomData.get('controls').votes), [1]);
await sendRoom(host, { type: 'kick', id: 'b' });
assert.equal(guest.closed, 4003);
assert.equal((await (await signed('viewing/rooms')).json()).results.length, 0);
assert.equal((await room.fetch(new Request(origin + '/api/party/ABCDEF/ws'))).status, 403);
console.log('Viewer isolation, nested preferences, vote counts and room permissions passed');
async function club(owner, payload, path = '', site = 'cinemee') {
  const cookie = owner ? (await sessionCookie(env, { id: owner, ver: 1 }, origin)).split(';')[0] : '';
  return community({
    env: { ...env, SITE: site },
    request: new Request(origin + '/api/community' + path, {
      headers: { origin, cookie, 'content-type': 'application/json' },
      ...(payload ? { method: 'POST', body: JSON.stringify({ owner, ...payload }) } : {}),
    }),
  });
}
assert.equal((await club(0, { action: 'publish' })).status, 401);
for (const i of [1, 2]) assert.equal((await club(i, { action: 'publish', banner: 'ocean' })).status, 200);
const alice = (await (await club(1)).json()).me,
  bob = (await (await club(2)).json()).me;
assert.ok(alice && bob);
assert.equal((await (await club(1, null, '', 'animee')).json()).me, '');
assert.equal((await club(1, { action: 'follow', target: bob })).status, 200);
const pick = { action: 'pick', title: 12, target: alice };
assert.equal((await club(2, pick)).status, 403);
await club(2, { action: 'follow', target: alice });
assert.equal((await club(2, pick)).status, 200);
assert.equal((await (await club(0, null, '?profile=' + alice)).json()).posts.length, 1);
await club(1, { action: 'review', body: 'A review', title: 12, spoiler: true });
await club(1, { action: 'discussion', title: 12, episode: 2, body: 'Episode two' });
const feed = await (await club(0, null, '?title=12')).json();
assert.equal(feed.posts.length, 1);
assert.equal(feed.posts[0].spoiler, 1);
assert.equal((await (await club(0, null, '?title=12&episode=2')).json()).posts[0].body, 'Episode two');
await club(2, { action: 'remove', id: feed.posts[0].id });
assert.equal((await (await club(0, null, '?title=12')).json()).posts.length, 1);
await club(2, { action: 'report', id: feed.posts[0].id });
assert.equal((await (await moderate(env)).json()).results.length, 1);
await moderate(env, { action: 'restore', id: feed.posts[0].id });
await club(1, { action: 'erase' });
assert.equal((await (await club(0, null, '?profile=' + alice)).json()).posts.length, 0);
const body = {
  bid: 'aaaaaaaaaaaaa',
  sid: 'bbbbbbbbbbbbb',
  events: [
    { k: 'page', label: 'watch' },
    { k: 'started', id: '12', label: 'Example', seg: 'atlas' },
    { k: 'search', label: 'private' },
  ],
};
const send = (headers = {}) =>
  collect({
    env,
    request: new Request(origin + '/api/metrics', {
      headers: { origin, 'content-type': 'application/json', ...headers },
      method: 'POST',
      body: JSON.stringify(body),
    }),
  });
await send({ dnt: '1' });
assert.equal((await send()).status, 200);
await maintain(env);
const data = await (await dashboard(env, new URL(origin + '/?site=all'))).json();
assert.equal(data.current.views, 1);
assert.equal(data.current.visitors, 1);
assert.equal(data.peak, 1);
assert.equal(data.heat.length, 1);
assert.equal(data.active.weekly, 1);
for (const valid of [false, true]) {
  const request = new Request(origin + '/api/admin/dashboard', {
    headers: valid ? { 'X-Admin-Key': env.ADMIN_KEY } : {},
  });
  assert.equal((await handleRequests({ request, env }, ['admin', 'dashboard'])).status, valid ? 200 : 401);
}
assert(!JSON.stringify(data).includes('private'));
assert.equal((await edit(env, { maintenance: true })).status, 400);
await edit(env, { pins: '12,abc' });
assert.deepEqual((await settings(env)).pins, ['12']);
const day = data.today;
db.prepare("INSERT INTO rollups VALUES ('cinemee',?,'viewer','123','Test','',6,0)").run(day);
assert.deepEqual((await (await trending(env)).json()).week, ['123']);
for (const [k, n] of [
  ['health-try', 20],
  ['health-fail', 13],
])
  db.prepare("INSERT INTO rollups VALUES ('cinemee',?,?,'vidnext','vidnext',?,?,0)").run(
    day,
    k,
    String(Math.floor(Date.now() / 600000)),
    n,
  );
await maintain(env);
const score = db.prepare("SELECT score FROM provider_health WHERE provider='vidnext'").get().score;
const list = await getServers('1231', 1, { SITE: 'cinemee', playConfig: { health: { vidnext: score } } });
assert.equal(list[0].id, 'vidcore');
assert.ok(list.find((s) => s.id === 'vidnext').struggling);
console.log('Community, privacy, moderation, discovery and server health passed');
const browser = await chromium.launch({
  executablePath: process.env.CHROME_PATH || 'C:/Program Files/Google/Chrome/Application/chrome.exe',
});
try {
  for (const site of ['cinemee', 'animee', 'mangee']) {
    const p = await browser.newPage({ viewport: { width: 390, height: 844 } });
    p.setDefaultTimeout(4000);
    const errors = [];
    p.on('pageerror', (e) => {
      errors.push(e.message);
      console.log(e.message);
    });
    await p.addInitScript(() => sessionStorage.setItem('animee-space:admin-key', 'fixture'));
    await p.route('**/*', (r) => {
      const path = new URL(r.request().url()).pathname;
      if (path === '/admin' || path === '/stats')
        return r.fulfill({
          contentType: 'text/html',
          body: brandShell(readFileSync('public/index.html', 'utf8'), site),
        });
      if (/^\/(css|js)\//.test(path)) return r.fulfill({ path: 'public' + path });
      return r.fulfill({
        json:
          path === '/api/community'
            ? { me: '', people: [], posts: feed.posts }
            : path === '/api/admin/dashboard'
              ? data
              : { requests: [], reports: [], errors: [], demoted: [] },
      });
    });
    await p.goto('https://' + site + '.invalid/admin');
    await p.waitForSelector('.dash-tiles');
    for (const width of [390, 1440]) {
      await p.setViewportSize({ width, height: 900 });
      for (const tab of await p.locator('[data-tab]').all()) {
        await tab.click();
        if ((await tab.innerText()) === 'Audience') await p.waitForSelector('#world-map path');
        if ((await tab.innerText()) === 'Content') {
          await p.click('[data-title]');
          await p.click('[data-tip]');
          assert.match(await p.innerText('#tip'), /· 1/);
          await p.click('#dash-back');
        }
        assert.equal(
          await p.evaluate(() => document.documentElement.scrollWidth <= innerWidth),
          true,
          site + (await tab.innerText()),
        );
      }
    }
    if (site !== 'mangee') {
      await p.goto('https://' + site + '.invalid/stats?community=1&title=12');
      await p.click('.club-post summary');
      assert.match(await p.innerText('.club-post'), /A review/);
      await p.goto('https://' + site + '.invalid/stats?year=now');
      await p.waitForSelector('.club-banner');
      const native = await p.evaluate(async () => {
        const { Player } = await import('/js/player.js');
        const host = document.createElement('div');
        document.body.append(host);
        const player = new Player(host, {}),
          video = player.video;
        Object.defineProperty(video, 'duration', { value: 300 });
        player.assist.start({ intro: { start: 0, end: 60 } });
        player.assist.tick();
        const skip = host.querySelector('.scene-skip');
        const shown = !skip.hidden;
        skip.click();
        const time = video.currentTime;
        player.upNext({ title: 'Fixture', seconds: 10, onGo: () => {} });
        const label = host.querySelector('.un-go').textContent;
        host.querySelector('.un-cancel').click();
        player.destroy();
        host.remove();
        return { shown, time, label };
      });
      assert.ok(native.shown);
      assert.equal(native.time, 60);
      assert.match(native.label, /10/);
    }
    assert.deepEqual(errors, []);
    await p.close();
    console.log(site, 'ok');
  }
} finally {
  await browser.close();
}
