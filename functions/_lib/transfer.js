// One-time handoff. Keep the existing account and host-only session model.
import {currentUser,sessionCookie} from './auth.js'
const issuer='https://animee.space'
const targets=['animee','cinemee','mangee'].map(name=>'https://'+name+'.endermost.space')
const nonce=()=>crypto.randomUUID()+crypto.randomUUID()
const cookie='__Host-move'
const headers={'cache-control':'private, no-store','referrer-policy':'no-referrer','x-robots-tag':'noindex','content-security-policy':"default-src 'none'; frame-ancestors 'none'"}
const move=(location,set)=>new Response(null,{status:303,headers:{...headers,location,...(set?{'set-cookie':set}:{})}})
const deny=()=>new Response(null,{status:403,headers})
export async function transfer(req,env){
  const url=new URL(req.url),origin=url.origin,params=url.searchParams,db=env.DB
  if(req.method!=='GET')return deny()
  if(!targets.includes(origin)&&origin!==issuer)return deny()
  if(req.headers.get('Sec-Fetch-Dest') && req.headers.get('Sec-Fetch-Dest')!=='document')return deny()
  const user=await currentUser(req,env)
  if(targets.includes(origin)&&url.pathname==='/move/start'){
    const to=params.get('to')||'/'
    if(to.length>2048||!to.startsWith('/')||to.startsWith('//'))return deny()
    const next=new URL(to,origin)
    if(next.origin!==origin||next.username||next.password||next.pathname.startsWith('/move/'))return deny()
    if(user||/(?:^|;\s*)__Host-moved=1(?:;|$)/.test(req.headers.get('Cookie')||''))return move(next.href)
    if(env.LOGIN_LIMITER && !(await env.LOGIN_LIMITER.limit({key:'move:'+req.headers.get('CF-Connecting-IP')})).success)return move(next.href)
    const state=nonce(),binding=nonce()
    await db.prepare('DELETE FROM domain_transfers WHERE expires<=?').bind(Date.now()).run()
    await db.prepare('INSERT INTO domain_transfers(state,binding,target,destination,expires) VALUES(?,?,?,?,?)').bind(state,binding,origin,next.href,Date.now()+60000).run()
    return move(issuer+'/move/grant?state='+state,cookie+'='+binding+'; Secure; HttpOnly; Path=/; Max-Age=60; SameSite=Lax')
  }
  if(origin===issuer&&url.pathname==='/move/grant'){
    const ticket=nonce()
    const row=await db.prepare('UPDATE domain_transfers SET ticket=?,uid=?,version=? WHERE state=? AND expires>? AND ticket IS NULL RETURNING target').bind(ticket,user?.id??null,user?.ver??null,params.get('state'),Date.now()).first()
    if(!row||!targets.includes(row.target))return deny()
    return move(row.target+'/move/finish?ticket='+ticket)
  }
  if(targets.includes(origin)&&url.pathname==='/move/finish'){
    const binding=(req.headers.get('cookie')||'').split(/;\s*/).find(s=>s.startsWith(cookie+'='))?.slice(cookie.length+1)
    if(!binding||user)return deny()
    const row=await db.prepare('DELETE FROM domain_transfers WHERE ticket=? AND binding=? AND target=? AND expires>? RETURNING uid,version,destination').bind(params.get('ticket'),binding,origin,Date.now()).first()
    if(!row||new URL(row.destination).origin!==origin)return deny()
    const account=row.uid&&await db.prepare('SELECT id,ver FROM users WHERE id=? AND ver=?').bind(row.uid,row.version).first()
    const response=move(row.destination,account?await sessionCookie(env,account,req.url):undefined)
    response.headers.append('Set-Cookie',cookie+'=; Secure; HttpOnly; Path=/; Max-Age=0; SameSite=Lax')
    response.headers.append('Set-Cookie','__Host-moved=1; Secure; HttpOnly; Path=/; Max-Age=31536000; SameSite=Lax')
    return response
  }
  return deny()
}

export function legacyRedirect(request,url) {
  const site = new Map([['cinemee.animee.space','cinemee'],['mangee.animee.space','mangee']]).get(url.hostname)
  if (!site || !['GET','HEAD'].includes(request.method)) return null
  // Keep installed clients and personal feeds working. Let visitors export local guest lists.
  if (/^\/api(?:\/|$)/.test(url.pathname) || url.pathname==='/sw.js') return null
  if (url.pathname==='/settings' && url.searchParams.get('backup')==='1') return null
  if (/^\/(?:js|css|icons|fonts)\//.test(url.pathname)) return null
  const target = 'https://'+site+'.endermost.space'
  const path = url.pathname+url.search
  if (request.method==='GET' && request.headers.get('Sec-Fetch-Dest')==='document'
      && /(?:^|;\s*)am_session=/.test(request.headers.get('Cookie')||'')
      && !path.startsWith('//') && path.length<=2048 && !url.pathname.startsWith('/move/')) {
    return move(target+'/move/start?to='+encodeURIComponent(path))
  }
  return Response.redirect(target+path,301)
}

