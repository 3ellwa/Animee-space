import test from 'node:test';
import assert from 'node:assert/strict';
import { pickRelease, handleMy } from '../functions/_lib/myspace.js';
import { siteOf } from '../functions/_lib/site.js';

test('MySpace selects the native channel and refuses drafts, other hosts and Electron releases', () => {
  const url = 'https://github.com/Endermost/Animee-space/releases/download/app-v2.1.1/MySpaceApp-win-Setup.exe';
  const file = { name: 'MySpaceApp-win-Setup.exe', size: 123, browser_download_url: url };
  const release = { tag_name: 'app-v2.1.1', prerelease: true, assets: [file] };
  const old = { tag_name: 'v1.0.0', assets: [{ name: 'my-space-setup.exe' }] };
  assert.deepEqual(pickRelease([old, release]), { version: '2.1.1', size: 123, url, published: null });
  for (const bad of [old, null, { ...release, draft: true }, { ...release, tag_name: 'app-v2.1.1-beta' },
    { ...release, assets: [{ ...file, browser_download_url: 'https://example.org/a.exe' }] }]) {
    assert.deepEqual(pickRelease(bad), { version: null });
  }
});

test('a GitHub outage still gives Windows users a direct installer', async t => {
  t.mock.method(globalThis, 'fetch', async () => new Response('', { status: 403 }));
  const ask = path => {
    const req = new Request('https://my.animee.space' + path);
    return handleMy(req, new URL(req.url), {}, () => null);
  };
  const info = await (await ask('/latest.json')).json();
  assert.equal(info.version, '2.1.1');
  assert.equal(info.url, 'https://github.com/Endermost/Animee-space/releases/download/app-v2.1.1/MySpaceApp-win-Setup.exe');
  const download = await ask('/download');
  assert.equal(download.status, 302);
  assert.equal(download.headers.get('location'), info.url);
});

test('my.animee.space serves only its own page, never the sites\' private folders', async () => {
  const served = [];
  const file = (key, site) => { served.push([key, site]); return new Response('ok'); };
  const ask = (path) => handleMy(new Request('https://my.animee.space' + path), new URL('https://my.animee.space' + path), { waitUntil() {} }, file);
  assert.ok(await ask('/'));
  assert.ok(await ask('/my.css'));
  assert.equal(await ask('/sites/cinemee/og.png'), null);
  assert.equal(await ask('/js/app.js'), null);
  assert.deepEqual(served, [['/index.html', 'my'], ['/my.css', 'my']]);
  // The other hosts are untouched.
  assert.equal(siteOf('https://my.animee.space/'), 'animee');
});
