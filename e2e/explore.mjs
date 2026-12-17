import assert from 'node:assert/strict';
import { chromium } from 'playwright-core';
import { readFileSync } from 'node:fs';
import { brandShell } from '../functions/_lib/site.js';
const browser = await chromium.launch({
  executablePath: process.env.CHROME_PATH || 'C:/Program Files/Google/Chrome/Application/chrome.exe',
});
try {
  for (const site of ['cinemee', 'animee']) {
    const p = await browser.newPage({ viewport: { width: 390, height: 844 } });
    p.setDefaultTimeout(4000);
    const errors = [];
    p.on('pageerror', (e) => errors.push(e.message));
    const list = Array.from({ length: 12 }, (_, i) => ({
      id: String(i * 10 + 11),
      title: 'Fixture ' + i,
      year: 2020 + i,
      score: 85,
      popularity: i + 1,
      genres: [],
      status: 'FINISHED',
      format: 'MOVIE',
      episodes: 1,
    }));
    await p.route('**/*', (r) => {
      const url = new URL(r.request().url()),
        a = url.pathname;
      if (r.request().isNavigationRequest() && r.request().frame() === p.mainFrame())
        return r.fulfill({
          contentType: 'text/html',
          body: brandShell(readFileSync('public/index.html', 'utf8'), site),
        });
      if (/^\/(css|js|fonts)\//.test(a)) return r.fulfill({ path: 'public' + a });
      const data = {
        '/api/auth/me': { user: { id: 2, name: 'reader' } },
        '/api/me/library': { rows: [], owner: 2, prefs: 1 },
        '/api/home': { recent: list },
        '/api/trending': { today: ['11'], egypt: ['21'] },
        '/api/genres': { genres: ['Comedy'] },
        '/api/batch': { results: list.filter((x) => url.searchParams.get('ids')?.split(',').includes(x.id)) },
        '/api/viewing/profiles': { results: [{ slot: 1, name: 'Second', avatar: 'star', accent: 'mint' }] },
        '/api/viewing/rooms': { results: [] },
        '/api/viewing/votes': { results: [] },
        '/api/requests': { requests: [] },
        '/api/anime/11/seasons': { seasons: list.slice(0, 3) },
        '/api/search': { results: list },
        '/api/editorial': { experiment: 'test' },
      };
      return r.fulfill({ json: data[a] || { results: [], items: [] } });
    });
    const route = async (path, selector) => {
      await p.goto('https://' + site + '.invalid' + path);
      await p.waitForSelector(selector);
      await p.waitForSelector('#mobile-dock');
      assert.ok(await p.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), site + path);
    };
    await route('/', '#discover-trending');
    await p.locator('#discover-trending').scrollIntoViewIfNeeded();
    await p.waitForSelector('#discover-trending [data-card="11"]');
    await p.selectOption('#discover-trending select', 'egypt');
    await p.waitForSelector('#discover-trending [data-card="21"]');
    await p.locator('#discover-gems').scrollIntoViewIfNeeded();
    await p.waitForSelector('#discover-gems .card');
    await route('/pick', '#pick [name=one]');
    await p.check('[name=mood][value=laugh]', { force: true });
    await p.check('[name=one]');
    await p.evaluate(() => document.querySelector('#pick').requestSubmit());
    await p.waitForSelector('#picks .card');
    assert.equal(await p.locator('#picks .card').count(), 1);
    await route('/pick?series=11', '#guide');
    await p.click('[data-order=story]');
    await p.click('[data-i="0"][data-move="1"]');
    assert.match(await p.locator('.guide-line').first().innerText(), /Fixture 1/);
    await route('/account', '[data-viewer="1"]');
    await p.locator('details:has([data-scan]) summary').click();
    await p.locator('details:has([data-scan]) input[type=file]').setInputFiles({
      name: 'films.csv',
      mimeType: 'text/csv',
      buffer: Buffer.from('Name,Year\n"Fixture 0",2020'),
    });
    await p.click('[data-scan]');
    await p.waitForSelector('[data-add]');
    await p.click('[data-add]');
    assert.match(await p.locator('details:has([data-scan]) [role=status]').innerText(), /1 titles added/);
    await route('/requests', '.vote-results >> xpath=..');
    await route('/stats', '.explore-panel progress');
    await route('/settings', '#ui-language');
    await p.check('#spoilers');
    await p.click('.preferences summary');
    await p.uncheck('[data-shelf="discover-gems"]');
    await p.selectOption('#ui-language', 'ar');
    await p.waitForSelector('html[dir=rtl] .preferences');
    assert.match(await p.locator('.preferences h2').innerText(), /تفضيلات/);
    await route('/', '#discover-trending');
    await p.waitForSelector('html.no-spoilers #discover-gems[hidden]', { state: 'attached' });
    assert.equal(await p.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true);
    assert.deepEqual(errors, []);
    console.log(site, 'mobile discovery, picker, franchise, profiles, CSV, requests and milestones passed');
    await p.close();
  }
} finally {
  await browser.close();
}
