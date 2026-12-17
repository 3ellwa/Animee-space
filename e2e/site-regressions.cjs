const assert = require('node:assert/strict');
const root = process.argv[2] || require('node:path').resolve(__dirname, '..');
const { chromium } = require(root + '/node_modules/playwright-core');
(async () => {
  const browser = await chromium.launch({
    executablePath: 'C:/Program Files/Google/Chrome/Application/chrome.exe',
    headless: true,
  });
  try {
    for (const site of ['animee', 'cinemee', 'mangee']) {
      const p = await browser.newPage();
      await p.route('**/*', (r) => {
        const path = new URL(r.request().url()).pathname;
        if (/^\/js\/[a-z]+\.js$/.test(path))
          return r.fulfill({ path: root + '/public' + path, contentType: 'text/javascript' });
        return r.fulfill({ contentType: 'text/html', body: '<html data-site="' + site + '"></html>' });
      });
      await p.goto('https://' + site + '.invalid/');
      const actual = await p.evaluate(async () => {
        const s = await import('/js/store.js'),
          out = {},
          calls = [];
        let block,
          fail = false;
        window.fetch = async (url, o = {}) => {
          if (url.includes('logout') && fail) throw Error('offline');
          if (url.endsWith('/sync')) {
            calls.push(JSON.parse(o.body));
            if (block) await block;
          }
          return Response.json({
            user: JSON.parse(o.body || '{}').username === 'A' ? { id: 1, name: 'a' } : { id: 2, name: 'b' },
            rows: [],
            prefs: 0,
          });
        };
        await s.login('A', 'fixture');
        const item = { animeId: '101', ep: 3, title: 'Fixture', time: 10, duration: 50 };
        s.addHistory(item);
        s.saveProgress(item);
        await s.logout({ clearLocal: true });
        out.historyAfterClear = JSON.parse(localStorage.getItem('animee-space:account:1:a:history')).length;
        await s.login('A', 'fixture');
        s.saveProgress(item);
        await s.logout();
        calls.length = 0;
        await s.login('B', 'fixture');
        out.uploadedToB = calls.flatMap((x) => x.rows.map((y) => y.a));
        s.addHistory(item);
        const b = s.exportBackup();
        s.restoreBackup(b);
        s.restoreBackup(b);
        out.historyAfterTwoImports = s.getHistory().length;
        s.markWatched('101', 3);
        s.restoreBackup({ ...b, library: [], history: [] }, 'replace');
        out.watchedAfterReplace = [...s.watchedSet('101')];
        let release;
        block = new Promise((r) => (release = r));
        calls.length = 0;
        s.setSetting('autoplay', true);
        const pending = s.sync.push();
        s.setSetting('autoplay', false);
        release();
        await pending;
        await s.sync.push();
        out.prefsSent = calls.map((x) => x.prefs);
        out.localAutoplay = s.getSettings().autoplay;
        out.dirty = localStorage.getItem('animee-space:account:2:b:settingsDirty');
        fail = true;
        try {
          await s.logout({ everywhere: true });
        } catch {
          out.rejected = true;
        }
        out.failedLogoutReportedSignedOut = !s.currentUser();
        let rev = 0;
        window.fetch = async () => Response.json({ rev: ++rev });
        const { api } = await import('/js/api.js');
        out.cache = [
          (await api('/fixture')).rev,
          (await api('/fixture', { fresh: true })).rev,
          (await api('/fixture')).rev,
        ];
        return out;
      });
      assert.deepEqual(actual, {
        historyAfterClear: 0,
        uploadedToB: [],
        historyAfterTwoImports: 1,
        watchedAfterReplace: [],
        prefsSent: [1, 0],
        localAutoplay: false,
        dirty: 'false',
        rejected: true,
        failedLogoutReportedSignedOut: false,
        cache: [1, 2, 2],
      });
      console.log(site, 'account and cache OK');
      await p.close();
    }
    const p = await browser.newPage({ viewport: { width: 390, height: 844 } });
    p.on('pageerror', (e) => console.log(e.message));
    let resume;
    const hold = new Promise((r) => (resume = r));
    await p.route('**/*', async (r) => {
      const path = decodeURIComponent(new URL(r.request().url()).pathname);
      if (path === '/watch/101')
        return r.fulfill({
          contentType: 'text/html',
          body: require('fs')
            .readFileSync(root + '/public/index.html', 'utf8')
            .replace('<html ', '<html data-site="mangee" '),
        });
      if (/^\/(js|css)\/[a-z0-9./-]+\.(js|css)$/.test(path) && !path.includes('..'))
        return r.fulfill({ path: root + '/public' + path });
      if (path.includes('/pages')) {
        const ch = path.split(':')[1][0];
        if (ch === '2') await hold;
        return r.fulfill({ json: { pages: [1, 2, 3].map((i) => '/fixture/' + ch + '/' + i) } });
      }
      if (path.startsWith('/fixture/'))
        return r.fulfill({
          contentType: 'image/svg+xml',
          body: '<svg xmlns="http://www.w3.org/2000/svg" width="300" height="500"/>',
        });
      return r.fulfill({
        json: path.includes('episodes')
          ? { episodes: [1, 2, 3].map((number) => ({ number, label: 'Chapter ' + number })) }
          : path === '/api/anime/101'
            ? { id: '101', title: 'Test' }
            : {},
      });
    });
    await p.addInitScript(() =>
      localStorage.setItem('animee-space:settings', JSON.stringify({ readerMode: 'pages' })),
    );
    await p.goto('https://mangee.invalid/watch/101');
    p.setDefaultTimeout(3000);
    await p.waitForSelector('#rd-img', { state: 'attached' });
    const click = (sel) => p.evaluate((sel) => document.querySelector(sel).click(), sel);
    await click('.rd-tap-r');
    await click('.rd-tap-r');
    await click('#rd-next');
    await p.waitForTimeout(800);
    assert.deepEqual(
      await p.evaluate(async () => {
        const s = await import('/js/store.js');
        return [s.getProgress('101').ep, [...s.watchedSet('101')]];
      }),
      [1, [1]],
    );
    await click('#rd-next');
    await p.waitForSelector('#rd-img', { state: 'attached' });
    resume();
    await p.waitForTimeout(300);
    await click('.rd-tap-r');
    assert.deepEqual(
      await p.evaluate(() => [
        document.querySelector('#rd-ch').textContent,
        document.querySelector('#rd-img').getAttribute('src'),
      ]),
      ['Chapter 3', '/fixture/3/2'],
    );
    await p.waitForTimeout(700);
    assert.deepEqual(
      await p.evaluate(async () => {
        const s = await import('/js/store.js'),
          a = await import('/js/app.js');
        const before = s.getProgress('101').time;
        document.querySelector('.rd-tap-r').click();
        const display = document.querySelector('#rd-count').textContent;
        a.go('/account');
        return [before, display, s.getProgress('101').time];
      }),
      [1, '3 / 3', 2],
    );
    assert.equal(
      await p.evaluate(async () => {
        const a = await import('/js/app.js');
        history.pushState(null, '', '/manga/%');
        try {
          await a.route();
          return !!document.querySelector('.lost');
        } catch (e) {
          return e.message;
        }
      }),
      true,
    );
    console.log('reader and routing OK');
    for (const site of ['animee', 'cinemee']) {
      const p = await browser.newPage({ viewport: { width: 390, height: 844 } });
      p.on('pageerror', (e) => console.log(e.message));
      let resume;
      const hold = new Promise((r) => (resume = r));
      await p.route('**/*', async (r) => {
        const path = decodeURIComponent(new URL(r.request().url()).pathname);
        if (path === '/watch/101')
          return r.fulfill({
            contentType: 'text/html',
            body: require('fs')
              .readFileSync(root + '/public/index.html', 'utf8')
              .replace('<html ', '<html data-site="' + site + '" '),
          });
        if (/^\/(js|css)\/[a-z0-9./-]+\.(js|css)$/.test(path) && !path.includes('..'))
          return r.fulfill({ path: root + '/public' + path });

        if (path.endsWith('/servers'))
          return r.fulfill({
            json: { servers: ['first', 'second'].map((id) => ({ id, category: 'sub', name: id })) },
          });
        if (path.endsWith('/sources')) {
          const id = new URL(r.request().url()).searchParams.get('preferred');
          if (id === 'first') await hold;
          return r.fulfill({ json: { provider: id, embedUrl: 'https://fixture.invalid/' + id } });
        }
        return r.fulfill({
          json: path.endsWith('episodes')
            ? { episodes: [{ number: 1, id: '101:1', title: 'Test' }] }
            : path === '/api/anime/101'
              ? { id: '101', title: 'Test', genres: [], studios: [] }
              : {},
        });
      });
      p.setDefaultTimeout(4500);
      await p.goto('https://' + site + '.invalid/watch/101', { waitUntil: 'domcontentloaded' });
      await p.waitForSelector('[data-id="second"]', { state: 'attached' });
      await p.evaluate(() => document.querySelector('[data-id="second"]').click());
      await p.waitForSelector('iframe[src*="second"]', { state: 'attached' });
      resume();
      await p.waitForTimeout(500);
      assert.equal(await p.locator('iframe').first().getAttribute('src'), 'https://fixture.invalid/second');
      console.log(site, 'server choice OK');
      await p.close();
    }
  } finally {
    await browser.close();
  }
})();
