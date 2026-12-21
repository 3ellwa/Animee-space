import test from 'node:test';
import assert from 'node:assert/strict';
import { publicTitlePaths } from '../functions/_lib/seo-mangee.js';

test('manga sitemap uses catalogue string IDs, deduplicates and skips invalid titles', () => {
  const items = [{id:'12',title:'One Two'}, {id:12,title:'One Two'}, {id:'bad',title:'Bad'}, {id:'33'}];
  assert.deepEqual(publicTitlePaths(items), ['/manga/12/one-two']);
});
