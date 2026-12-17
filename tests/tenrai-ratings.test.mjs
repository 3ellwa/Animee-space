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

test('search and details allow R+ but exclude Rx and blocked genres', async t => {
  assert.equal(cleanFilters({ rating: 'rx' }).rating, '');
  const rows = [
    { mal_id: 42310, rating: 'R+ - Mild Nudity', title: 'Cyberpunk: Edgerunners' },
    { mal_id: 2, rating: 'RX' },
    { mal_id: 3, rating: 'R+', genres: [{ name: 'Hentai' }] },
    { mal_id: 4, rating: 'R - 17+' }
  ];
  t.mock.method(globalThis, 'fetch', async url => {
    const id = new URL(url).pathname.split('/')[3];
    return Response.json({ data: id ? rows.find(row => row.mal_id === Number(id)) : rows });
  });
  const ids = async rating => (await searchAnime({ query: 'Cyberpunk', rating })).results.map(a => a.id);
  assert.deepEqual(await ids(''), ['42310', '4']);
  assert.deepEqual(await ids('rplus'), ['42310']);
  assert.equal((await getAnime(42310)).id, '42310');
  for (const id of [2, 3]) await assert.rejects(getAnime(id), { status: 404 });
});
