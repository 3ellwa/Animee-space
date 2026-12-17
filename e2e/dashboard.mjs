import { DatabaseSync } from 'node:sqlite';
import { readFileSync } from 'node:fs';
import assert from 'node:assert/strict';
import { chromium } from 'playwright-core';
import { brandShell } from '../functions/_lib/site.js';
import { collect, dashboard, edit, maintain, settings } from '../functions/_lib/dashboard.js';
const db = new DatabaseSync(':memory:');
for (const f of ['0001_accounts', '0007_dashboard'])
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
      if (path === '/admin')
        return r.fulfill({
          contentType: 'text/html',
          body: brandShell(readFileSync('public/index.html', 'utf8'), site),
        });
      if (/^\/(css|js)\//.test(path)) return r.fulfill({ path: 'public' + path });
      return r.fulfill({
        json: path === '/api/admin/dashboard' ? data : { requests: [], reports: [], errors: [], demoted: [] },
      });
    });
    await p.goto('https://' + site + '.invalid/admin');
    await p.waitForSelector('.dash-tiles');
    for (const width of [390, 1440]) {
      await p.setViewportSize({ width, height: 900 });
      for (const tab of await p.locator('[data-tab]').all()) {
        await tab.click();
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
    assert.deepEqual(errors, []);
    await p.close();
    console.log(site, 'ok');
  }
} finally {
  await browser.close();
}
