import { DatabaseSync } from 'node:sqlite'
import { readdirSync, readFileSync } from 'node:fs'
import assert from 'node:assert/strict'
process.chdir(new URL('..',import.meta.url).pathname)
globalThis.fetch=async()=>{throw Error('External requests disabled')}
const {default:worker}=await import('../worker.js')
function database(){
  const db=new DatabaseSync(':memory:')
  for(const migration of readdirSync('migrations').filter(file=>file.endsWith('.sql')).sort())
    db.exec(readFileSync('migrations/'+migration,'utf8'))
  return {
    prepare(sql){
      const q=db.prepare(sql)
      function bind(...args){
        return {bind,first:async()=>q.get(...args),all:async()=>({results:q.all(...args)}),run:async()=>q.run(...args)}
      }
      return bind()
    },
    batch: statements=>Promise.all(statements.map(s=>s.run()))
  }
}
export const env={SESSION_SECRET:crypto.randomUUID(),DB:database(),CINEMEE_DB:database(),MANGEE_DB:database()}
export const handle=request=>worker.fetch(request,env,{waitUntil:p=>p.catch(console.error)})


// Exercise the transition without contacting any real host.
const transfer=handle
async function api(origin,path,cookie='',body){
  return worker.fetch(new Request(origin+'/api/'+path,{headers:{origin,cookie,'content-type':'application/json'},method:body?'POST':'GET',body:JSON.stringify(body)}),env,{waitUntil:p=>p.catch(()=>{})})
}
const old='https://animee.space',dest='https://animee.endermost.space'
const session=r=>r.headers.get('set-cookie').split(';')[0]
const login=await api(old,'auth/register','',{username:'movetest',password:crypto.randomUUID()})
const original=session(login)
assert.equal((await api(old,'me/sync',original,{rows:[{a:'513',ep:7,w:'AQ==',u:Date.now()}],prefs:3})).status,200)
const step=(url,cookie='')=>transfer(new Request(url,{headers:{cookie}}),env)
const locationOf=r=>r.headers.get('location')
assert.equal((await step(dest+'/move/start?to=//example.com')).status,403)
const begin=await step(dest+'/move/start?to='+encodeURIComponent('/watch/513?ep=7'))
const grant=await step(locationOf(begin),original)
assert.equal((await step(locationOf(begin),original)).status,403)
assert.equal((await step(locationOf(grant))).status,403)
assert.equal((await step(locationOf(grant).replace('animee.','mangee.'),session(begin))).status,403)
const finish=await step(locationOf(grant),session(begin))
assert.equal(locationOf(finish),dest+'/watch/513?ep=7')
assert.equal((await step(locationOf(grant),session(begin))).status,403)
assert(!finish.headers.get('set-cookie').includes('Domain='))
const saved=await (await api(dest,'me/library',session(finish))).json()
assert.equal(saved.rows[0].ep,7)
assert.equal(saved.prefs,3)
console.log('Session handoff, saved progress, preferences, replay and origin checks passed')

for(const site of ['cinemee','mangee']){
  const legacy='https://'+site+'.animee.space'
  const modern='https://'+site+'.endermost.space'
  const path='/watch/513?ep=7&lang=en'
  const redirect=await step(legacy+path)
  assert.equal(redirect.status,301)
  assert.equal(locationOf(redirect),modern+path)
  const signed=await handle(new Request(legacy+path,{headers:{cookie:original,'Sec-Fetch-Dest':'document'}}))
  assert.equal(signed.status,303)
  const start=await step(locationOf(signed))
  const via=await step(locationOf(start),original)
  const done=await step(locationOf(via),session(start))
  assert.equal(locationOf(done),modern+path)
  assert.equal((await(await api(modern,'auth/me',session(done))).json()).user.name,'movetest')
  assert.equal((await step(legacy+'/settings?backup=1')).status,200)
}
