import { chromium } from 'playwright-core';
import assert from 'node:assert/strict';
import { mkdirSync } from 'node:fs';

const browser = await chromium.launch({ executablePath: process.env.CHROME_PATH || '/usr/bin/google-chrome' });
try {
  mkdirSync('previews', { recursive: true });
  for (const width of [1440, 1024, 390, 320]) {
    const page = await browser.newPage({ viewport: { width, height: 900 } });
    const errors = [];
    page.on('pageerror', e => errors.push(e.message));
    await page.route('**/*', async route => {
      const path = new URL(route.request().url()).pathname;
      if (path === '/latest.json') return route.fulfill({ json: { version: '2.1.0', size: 125000000 } });
      const root = path.startsWith('/fonts/') ? 'public' : 'public/sites/my';
      return route.fulfill({ path: root + (path === '/' ? '/index.html' : path) });
    });
    await page.goto('https://my.animee.space/');
    await page.evaluate(() => document.fonts.ready);
    assert.equal(await page.getAttribute('#dl', 'href'), '/download');
    assert.match(await page.innerText('#dl-meta'), /2\.1\.0/);
    assert.ok(await page.evaluate(() => Array.from(document.images).every(i => i.naturalWidth > 0)));
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
    await page.screenshot({ path: 'previews/' + width + '.png', fullPage: true });
    await page.click('.help');
    assert.ok(await page.locator('#updates').evaluate(el => el.open));
    await page.reload();
    await page.waitForSelector('#updates[open]');
    assert.deepEqual(errors, []);
    await page.close();
  }
} finally { await browser.close(); }
