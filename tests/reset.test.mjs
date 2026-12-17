import assert from 'node:assert/strict';
import { test } from 'node:test';
import { merge } from '../functions/_lib/account.js';

test('a reset wins over a stale device even with a later edit', () => {
  const old = { a: '1', s: 1, ep: 8, t: 40, d: 100, w: 'AQ==', u: 20, r: 0 };
  const reset = { ...old, ep: 0, t: 0, d: 0, w: null, u: 10, r: 10000 };
  assert.deepEqual(merge(old, reset), reset);
  assert.deepEqual(merge(reset, old), reset);
  const next = { ...reset, w: 'Ag==', u: 21 };
  assert.equal(merge(next, { ...next, w: 'BA==' }).w, 'Bg==');
});
