import test from 'node:test';
import assert from 'node:assert/strict';
import { onRequest } from '../functions/api/[[path]].js';
import { describe } from '../functions/_lib/seo-cinemee.js';
import { findJump, episodeLabel } from '../public/js/episodes.js';

const env = { SITE: 'cinemee', TMDB_TOKEN: 'fixture' };
async function api(path) {
  const url = new URL('https://cinemee.invalid/api/' + path);
  return onRequest({ request: new Request(url), env, params: { path: url.pathname.slice(5).split('/') } });
}
test('Cinemee person routes preserve identity, merge roles and filter adult works', async (t) => {
  const cast = Array.from({ length: 37 }, (_, i) => ({ name: 'Same Name', id: i + 1, character: 'Guest' }));
  cast.push({ name: 'Same Name', id: 1, character: 'Host' }, { name: 'No ID' });
  const actor = {
    id: 1,
    name: 'Same Name',
    combined_credits: {
      cast: [
        { id: 1, media_type: 'movie', title: 'Example', character: 'Hero' },
        { id: 2, media_type: 'movie', adult: true },
      ],
      crew: [
        { id: 1, media_type: 'movie', title: 'Example', job: 'Director', department: 'Directing' },
        { id: 1, media_type: 'tv', name: 'Series', job: 'Writer', department: 'Writing' },
      ],
    },
  };
  t.mock.method(globalThis, 'fetch', async (url) => {
    const path = new URL(url).pathname;
    if (path.endsWith('/person/1')) return Response.json(actor);
    if (path.endsWith('/movie/99'))
      return Response.json({
        id: 99,
        title: 'Fixture',
        credits: { cast, crew: [{ name: 'Director', id: 1, job: 'Director' }] },
      });
    return Response.json({}, { status: 404 });
  });
  const extras = await (await api('anime/991/extras')).json();
  assert.equal(extras.characters.length, 12);
  assert.equal(extras.characters[0].role, 'Guest · Host');
  assert.equal(extras.characters[1].id, 2);
  const page = await (await api('anime/991/credits?page=2')).json();
  assert.equal(page.total, 38);
  assert.equal(page.people.at(-1).id, null);
  assert.equal((await (await api('anime/991/credits?group=crew')).json()).people[0].role, 'Director');
  const profile = await (await api('person/1')).json();
  assert.deepEqual(
    profile.works.map((w) => w.id),
    ['11', '12'],
  );
  assert.equal(profile.works[0].roles.length, 2);
  assert.equal((await api('person/invalid')).status, 404);
  const link = 'https://cinemee.endermost.space/person/tmdb/1/same-name';
  assert.equal((await describe(new URL(link), env)).canonical, link);
  assert.equal((await describe(new URL(link.replace('same-name', 'old')), env)).redirect, link);
});
test('episode jumps honor season, gaps, and global numbering for non-TV episodes', () => {
  const rows = [
    { season: 1, episode: 1, number: 1 },
    { season: 2, episode: 1, number: 11 },
    { season: 2, episode: 3, number: 12 },
  ];
  assert.equal(findJump(rows, '1', 2).target.number, 11);
  assert.equal(findJump(rows, 'S1 E1', 2).target.number, 1);
  assert.match(findJump(rows, '2', 2).error, /Try/);
  assert.equal(findJump(rows, '11').target.number, 11);
  assert.equal(episodeLabel('772', 11, [{ season: 2, startEp: 11, episodes: 4 }]), 'S2 · E1');
});
