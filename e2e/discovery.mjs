import { chromium } from 'playwright-core';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { brandShell } from '../functions/_lib/site.js';
const browser = await chromium.launch({
  executablePath: process.env.CHROME_PATH || 'C:/Program Files/Google/Chrome/Application/chrome.exe',
});
try {
  for (const [site, kind] of [
    ['animee', 'character'],
    ['mangee', 'creator'],
    ['cinemee', 'collection'],
  ]) {
    const p = await browser.newPage({ viewport: { width: 390, height: 844 } });
    p.setDefaultTimeout(4000);
    const errors = [];
    p.on('pageerror', (e) => errors.push(e.message));
    const person = { name: 'Test Artist', id: '123', kind };
    const voice = { name: 'Actor', id: 42, kind: 'voice', language: 'Japanese' };
    const work = {
      id: '552',
      title: 'Example',
      studios: ['Studio'],
      genres: ['Drama'],
      relations: [],
      synonyms: [],
      streamingLinks: [],
      roles: [],
      availableEpisodes: 2,
    };
    let added = false;
    await p.route('**/*', (r) => {
      const path = new URL(r.request().url()).pathname;
      if (r.request().isNavigationRequest())
        return r.fulfill({
          contentType: 'text/html',
          body: brandShell(readFileSync('public/index.html', 'utf8'), site),
        });
      if (/^\/(js|css|fonts)\//.test(path) && !path.includes('..'))
        return r.fulfill({ path: 'public' + path });
      let json = {};
      if (path === '/api/genres') json = { genres: ['Drama', 'Action'] };
      if (path === '/api/search') json = { results: [work] };
      if (path.startsWith('/api/directory/'))
        json = path.endsWith('/123')
          ? { ...person, works: added ? [work, { ...work, id: '562', title: 'Second credit' }] : [work] }
          : { items: [person] };
      if (path === '/api/anime/552') json = work;
      if (path.endsWith('/extras'))
        json = {
          characters: [
            { ...person, voices: [voice, { ...voice, language: 'English', name: 'English actor' }] },
          ],
        };
      if (path.endsWith('/seasons')) json = { seasons: [] };
      return r.fulfill({ json });
    });
    await p.goto('https://' + site + '.invalid/search?q=test');
    await p.click('[data-news-open]');
    assert.match(await p.innerText('.news-dlg'), /Dec 17/);
    assert.match(await p.innerText('.news-dlg'), /Saved/);
    await p.click('.news-dlg [data-news-ok]');
    await p.reload();
    await p.waitForSelector('#save-find');
    assert.equal(await p.locator('#news-bar').count(),0);
    await p.click('#save-find');
    await p
      .locator('.discovery a')
      .nth(1 + (site === 'cinemee' ? 1 : 0))
      .click();
    await p.click('#directory-results .face');
    await p.click('#creator-follow');
    await p.click('.discovery a:last-child');
    added = true;
    await p.click('#check-credits');
    await p.waitForSelector('#credit-feed a');
    assert.equal(await p.innerText('#credit-feed a'), 'Second credit');
    await p.getByText('test', { exact: true }).first().click();
    await p.waitForSelector('#save-find');
    assert.equal(await p.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true);
    if (site === 'animee') {
      await p.goto('https://animee.invalid/anime/552/example');
      await p.click('[data-voice=English]');
      assert.match(await p.innerText('.voice-grid'), /English actor/);
    }
    assert.deepEqual(errors, []);
    console.log(site, 'discovery passed');
    await p.close();
  }
} finally {
  await browser.close();
}
