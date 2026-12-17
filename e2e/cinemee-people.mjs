import assert from 'node:assert/strict';
import { chromium } from 'playwright-core';
import { readFileSync } from 'node:fs';
import { brandShell } from '../functions/_lib/site.js';
import { normalize } from '../functions/_lib/providers/tmdb.js';

const browser = await chromium.launch({
  executablePath: process.env.CHROME_PATH || 'C:/Program Files/Google/Chrome/Application/chrome.exe',
});
try {
  for (const width of [390, 1280]) {
    const p = await browser.newPage({ viewport: { width, height: 800 } });
    p.setDefaultTimeout(3000);
    const errors = [];
    p.on('pageerror', (e) => errors.push(e.message));
    const person = { name: 'Jamie River', id: 17, role: 'Lead' };
    const works = [
      {
        id: '551',
        title: 'After Midnight',
        year: 2022,
        roles: [{ category: 'Directing', label: 'Director' }],
        type: 'movie',
      },
      {
        id: '772',
        title: 'Test Series',
        year: 2019,
        roles: [{ category: 'Acting', label: 'Lead' }],
        type: 'tv',
      },
    ];
    const cast = Array.from({ length: 12 }, (_, i) => ({ ...person, id: i + 17 }));
    await p.route('**/*', async (r) => {
      const u = new URL(r.request().url()),
        path = u.pathname;
      if (r.request().isNavigationRequest() && r.request().frame() === p.mainFrame())
        return r.fulfill({
          contentType: 'text/html',
          body: brandShell(readFileSync('public/index.html', 'utf8'), 'cinemee'),
        });
      if (/^\/(js|css|fonts)\/[a-zA-Z0-9./_-]+$/.test(path) && !path.includes('..'))
        return r.fulfill({ path: 'public' + path });
      let json = {};
      if (path === '/api/anime/772')
        json = normalize(
          {
            id: 77,
            name: 'Test Series',
            number_of_episodes: 12,
            status: 'Ended',
            seasons: [
              { season_number: 1, episode_count: 10, air_date: '2019-01-01' },
              { season_number: 2, episode_count: 2, air_date: '2020-01-01' },
            ],
          },
          'tv',
        );
      if (path === '/api/anime/551')
        json = normalize(
          { id: 55, title: 'After Midnight', status: 'Released', release_date: '2022-01-01' },
          'movie',
        );
      if (path.endsWith('/extras')) json = { characters: cast };
      if (path.endsWith('/seasons')) json = { seasons: [] };
      if (path.endsWith('/credits')) json = { people: [person], page: 1, pages: 1, total: 1 };
      if (path.endsWith('/episodes'))
        json = {
          episodes: Array.from({ length: 12 }, (_, i) => ({
            number: i + 1,
            id: '772:' + (i + 1),
            season: i < 10 ? 1 : 2,
            episode: (i % 10) + 1,
            label: 'S' + (i < 10 ? 1 : 2) + ' · E' + ((i % 10) + 1),
          })),
        };
      if (path.endsWith('/servers')) json = { servers: [] };
      if (path === '/api/person/17') json = { ...person, works, bio: 'A biography. '.repeat(45) };
      return r.fulfill({ json });
    });
    await p.goto('https://cinemee.invalid/tv/772/test-series');
    const face = p.locator('a.face').first();
    await face.evaluate(el => el.scrollIntoView({block:'center',behavior:'instant'}));
    await face.click();
    await p.selectOption('#work-role', 'Directing');
    assert.equal(await p.locator('.work').count(), 1);
    await p.locator('.work').click();
    await p.waitForSelector('#extras-chars .face');
    await p.waitForSelector('#my-rating');
    await p.locator('.title-more summary').click();
    await p.waitForSelector('#share');
    await p.goBack();
    await p.waitForSelector('#work-role');
    assert.equal(await p.inputValue('#work-role'), 'Directing');
    assert.equal(await p.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true);
    await p.goBack();
    await p.waitForSelector('a.face:focus');
    await p.waitForFunction(() => { const r = document.activeElement.getBoundingClientRect(); return r.top > 0 && r.bottom <= innerHeight; });
    await p.getByText('Full cast & crew').click();
    await p.getByRole('link', { name: 'Crew', exact: true }).click();
    await p.waitForSelector('.credits-view .face');
    await p.goto('https://cinemee.invalid/watch/772');
    await p.selectOption('#ep-range', '1');
    await p.fill('#ep-find', '1');
    await p.press('#ep-find', 'Enter');
    await p.waitForURL('**/watch/772?ep=11');
    await p.fill('#ep-find', '99');
    await p.press('#ep-find', 'Enter');
    assert.match(await p.innerText('#jump-error'), /1–2/);
    await p.fill('#ep-find', 'S1E3');
    await p.press('#ep-find', 'Enter');
    await p.waitForURL('**/watch/772?ep=3');
    assert.deepEqual(errors, []);
    console.log(width, 'cast, credits, filtering, Back and episode jumps passed');
    await p.close();
  }
} finally {
  await browser.close();
}
