import test from 'node:test';
import assert from 'node:assert/strict';
import { onRequest } from '../functions/api/[[path]].js';
import { normalize } from '../functions/_lib/providers/mangadex.js';

async function get(site, path) {
  const url = new URL('https://example.invalid/api/' + path);
  const response = await onRequest({
    request: new Request(url),
    env: { SITE: site, TMDB_TOKEN: 'fixture' },
    params: { path: url.pathname.slice(5).split('/') },
  });
  return { status: response.status, ...(await response.json()) };
}
test('profiles preserve voice languages and IDs without disclosing character plot summaries', async (t) => {
  t.mock.method(globalThis, 'fetch', async (url) => {
    const path = new URL(url).pathname;
    const character = { mal_id: 2, name: 'Alex', about: 'plot spoiler' };
    const voices = ['Japanese', 'English'].map((language, i) => ({
      language,
      person: { mal_id: 10 + i, name: language + ' actor' },
    }));
    if (path.endsWith('/characters/2/full'))
      return Response.json({
        data: { ...character, voices, anime: [{ anime: { mal_id: 5, title: 'Test' }, role: 'Lead' }] },
      });
    if (path.endsWith('/anime/5/characters'))
      return Response.json({ data: [{ character, voice_actors: voices }] });
    if (path.endsWith('/search/person'))
      return Response.json({
        results: [
          { id: 5, name: 'Alex' },
          { id: 6, name: 'Hidden', adult: true },
        ],
      });
    return Response.json({ data: [] });
  });
  const c = await get('animee', 'directory/character/2');
  assert.equal(c.works[0].id, '5');
  assert.deepEqual(
    c.voices.map((v) => v.id),
    ['10', '11'],
  );
  assert.equal(c.about, undefined);
  const cast = await get('animee', 'anime/5/extras');
  assert.equal(cast.characters[0].voices[1].language, 'English');
  assert.equal(cast.characters[0].va.name, 'Japanese actor');
  assert.equal((await get('cinemee', 'directory/person?q=Alex')).items.length, 1);
  assert.equal((await get('mangee', 'directory/creator/bad')).status, 404);
});
test('one person can write and draw the same manga', () => {
  const relationships = ['artist', 'author'].map((type) => ({
    type,
    id: 'shared',
    attributes: { name: 'Alex' },
  }));
  const a = normalize(
    { id: 'abc', attributes: { contentRating: 'safe', title: { en: 'Test' } }, relationships },
    3,
  );
  assert.equal(a.creators.length, 1);
  assert.match(a.creators[0].subtitle, /Artist & Writer/);
});
