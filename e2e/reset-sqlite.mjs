// Run on Node 22.13+ with node e2e/reset-sqlite.mjs. No external database.
import { DatabaseSync } from 'node:sqlite';
import { readFileSync } from 'node:fs';
import assert from 'node:assert/strict';
import { sessionCookie } from '../functions/_lib/auth.js';
import { handleAccount } from '../functions/_lib/account.js';

const db = new DatabaseSync(':memory:');
const migrate = (name) => db.exec(readFileSync(new URL('../migrations/' + name, import.meta.url), 'utf8'));
migrate('0001_accounts.sql');
db.exec(`INSERT INTO users (id,name,pass,created) VALUES (1,'fixture','',0);
  INSERT INTO library(user_id,anime_id,w,u) VALUES (1,101,'AQ==',10);`);
migrate('0006_progress_reset.sql');
const env = {
  SESSION_SECRET: crypto.randomUUID(),
  DB: {
    prepare(sql) {
      const q = db.prepare(sql);
      return {
        bind: (...args) => ({
          first: async () => q.get(...args),
          all: async () => ({ results: q.all(...args) }),
          run: async () => q.run(...args),
        }),
      };
    },
    batch: (statements) => Promise.all(statements.map((s) => s.run())),
  },
};
const cookie = (await sessionCookie(env, { id: 1, ver: 1 })).split(';')[0];
async function call(body, expected = 200) {
  const action = body ? 'sync' : 'library';
  const request = new Request('https://fixture.invalid/api/me/' + action, {
    headers: { cookie, 'content-type': 'application/json' },
    method: body ? 'POST' : 'GET',
    body: JSON.stringify(body),
  });
  const res = await handleAccount({ request, env }, ['me', action]);
  assert.equal(res.status, expected);
  return res.json();
}
const [old] = (await call()).rows;
assert.equal(old.r, 0);
assert.equal(old.w, 'AQ==');
await call({ owner: 2, rows: [old] }, 401);
const reset = { ...old, w: null, r: 100000, u: 100 };
await call({ owner: 1, rows: [reset] });
await call({ owner: 1, rows: [{ ...old, u: 110 }] });
assert.deepEqual((await call()).rows, [reset]);
await call({ owner: 1, rows: [{ ...reset, w: 'Ag==', u: 111 }] });
assert.equal((await call()).rows[0].w, 'Ag==');
db.close();
console.log('Migration, owner check, reset, stale replay and new watched tick passed.');
