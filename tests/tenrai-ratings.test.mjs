import test from 'node:test';
import assert from 'node:assert/strict';
import { ratingKey, cleanFilters, getAnime, searchAnime } from '../functions/_lib/providers/tenrai.js';

test('R+ and Rx have distinct keys while R stays separate', () => {
  assert.equal(ratingKey('R+ - Mild Nudity'), 'rplus');
  assert.equal(ratingKey('Rx - Hentai'), 'rx');
  assert.equal(ratingKey('R - 17+'), 'r17');
  assert.equal(ratingKey('RX'), 'rx');
  assert.equal(ratingKey('R+'), 'rplus');
  assert.equal(ratingKey('Unknown'), '');
});

test('restricted classifications remain unavailable in filters and details', async t => {
  for (const rating of ['rplus', 'rx', 'R+', 'Rx']) {
    assert.equal(cleanFilters({ rating }).rating, cleanFilters({}).rating);
  }
  assert.equal(cleanFilters({ rating: 'r17' }).rating, 'r17');
  const urls = [];
  let data = [];
  t.mock.method(globalThis, 'fetch', async url => {
    urls.push(new URL(url));
    return Response.json({ data });
  });
  await searchAnime({ query: 'abc', rating: 'rplus' });
  assert.ok(urls.length);
  assert.equal(urls[0].searchParams.has('rating'), false);
  for (const [id, rating] of [[101, 'R+'], [102, 'Rx']]) {
    data = { mal_id: id, rating };
    await assert.rejects(getAnime(id), { status: 404 });
  }
  for (const url of urls) assert.equal(url.searchParams.get('sfw-strict'), 'true');
});
