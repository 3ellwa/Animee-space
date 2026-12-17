import test from 'node:test';
import assert from 'node:assert/strict';
import { inspectEpisodes, normalizeQuery } from '../functions/_lib/quality.js';
test('Missing seasons and duplicate rows preserve episode links', () => {
  const raw = { seasons: [1, 2].map((season_number) => ({ season_number, episode_count: 3 })) };
  const episodes = [3, 1, 1].map((episode_number) => ({
    episode_number,
    season_number: 2,
    air_date: '2020-01-01',
  }));
  const out = inspectEpisodes(raw, [null, { episodes }], '2021-01-01', 552);
  assert.deepEqual(
    out.episodes.map((x) => x.number),
    [4, 6],
  );
  assert.deepEqual(out.issues.sort(), ['Episode gap', 'Missing season', 'Wrong episode']);
});
test('Arabic aliases, accents and digits', () => {
  assert.equal(normalizeQuery(' وَن بيس '), 'One Piece');
  assert.equal(normalizeQuery('أحداث ٢٠٢٦'), 'احداث 2026');
});
