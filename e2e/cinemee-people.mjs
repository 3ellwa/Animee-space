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
      if (path.endsWith('/seasons')) json = {
        seasons: path.includes('/551/') ? Array.from({ length: 6 }, (_, i) => ({
          id: String(i + 1) + '1', title: 'Film ' + i, format: 'MOVIE',
        })) : [],
      };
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
    await p.goto('https://cinemee.invalid/watch/551');
    await p.waitForSelector('.season-row');
    for (const size of [{width, height:800}, {width:1536,height:782}, {width:1920,height:1080}]) {
      await p.setViewportSize(size);
      if (size.width === 1920) {
        await p.goto('https://cinemee.invalid/watch/551?tv=1');
        await p.waitForSelector('html.tv .season-row');
        if(await p.evaluate(()=>!!document.fullscreenElement))await p.keyboard.press('Escape');
        await p.waitForFunction(()=>!document.fullscreenElement);
        for (const key of ['ArrowRight','ArrowLeft']) await p.keyboard.press(key);
      }
      // Let the TV focus and responsive layout settle after switching viewport.
      await p.evaluate(()=>new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve))));
      const inside = await p.evaluate(() => {
        const box = document.querySelector('.watch-grid.is-movie').getBoundingClientRect();
        const player = document.querySelector('.player').getBoundingClientRect();
        return player.width > 0 && player.right <= box.right + 1 && player.left >= box.left - 1 &&
          player.right <= innerWidth + 1 && Math.abs(player.height - player.width * 9/16) < 1;
      });
      if(size.width===1920){
        await p.locator('.player').focus();
        await p.keyboard.press('Enter');
        await p.waitForFunction(()=>!!document.fullscreenElement);
        await p.keyboard.press('Escape');
        await p.waitForFunction(()=>!document.fullscreenElement);
      }
      assert.ok(inside, 'Movie player fits at ' + size.width);
    }
    await p.waitForLoadState();
    await p.setViewportSize({width,height:800});
    await p.goto('https://cinemee.invalid/watch/772');
    await p.waitForSelector('#ep-range');
    if(await p.evaluate(()=>!!document.fullscreenElement))await p.keyboard.press('Escape');
    await p.waitForFunction(()=>!document.fullscreenElement);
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
