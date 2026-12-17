// Watch party: friends open the same link and follow the host's episode, position and server.
// No account needed: anyone with the link joins under a display name.
//
//   GET /api/party/<CODE>/ws?host=<key>&name=<display name>   WebSocket into the room
//
// One room (a Durable Object) per site and code. The first connection that brings a host key
// becomes the host; only the host's state counts. The room keeps the host key and the last
// state ({ show, ep, t, playing, server, cat, at }) in storage; who is connected (display name,
// host or not) lives only on the open connections. Chat lines are passed on, never stored.
// Everything is deleted 12 hours after the room goes quiet. At most 20 people per room.
// Uses the WebSocket Hibernation API, so an idle room costs nothing between messages.
//
// Messages to the browser: hello { role, state, people, you }, roster { people },
// state { state }, chat { name, text, host }, react { emoji }.
// people: [{ id, name, host }] (id is per connection, so the page can tell "you" apart).

const CODE = /^[A-Z0-9]{6}$/;
const KEY = /^[A-Za-z0-9_-]{16,64}$/;
const REACTIONS = ['😂', '😮', '❤️', '🔥', '😭', '👏'];
const MAX_PEOPLE = 20;
const QUIET_MS = 12 * 3600e3;

/** Route a party request to its room (one per site and code). */
export async function handleParty(request, env, code, site) {
  if (!CODE.test(code || '')) return new Response('Bad party code', { status: 400 });
  if (!env.PARTY) return new Response('Watch parties are not set up here', { status: 503 });
  if (request.headers.get('Upgrade') !== 'websocket') return new Response('Expected a WebSocket', { status: 426 });
  const origin = request.headers.get('Origin');
  if (origin && new URL(origin).host !== new URL(request.url).host) return new Response('Bad origin', { status: 403 });
  const stub = env.PARTY.get(env.PARTY.idFromName(`${site}:${code}`));
  return stub.fetch(request);
}

/** A display name: letters, numbers, spaces, _ and -, up to 20 characters. */
export function cleanName(raw) {
  return String(raw ?? '').replace(/[^\p{L}\p{N}_ -]/gu, '').replace(/\s+/g, ' ').trim().slice(0, 20) || 'Guest';
}

/** A chat line: plain text up to 200 characters; null when empty. */
export function cleanChat(d) {
  const text = String(d?.text ?? '').replace(/[\u0000-\u001f\u007f]/g, ' ').replace(/\s+/g, ' ').trim().slice(0, 200);
  if (!text) return null;
  return { name: cleanName(d?.name), text };
}

/**
 * Cleans the host's state message; null when it's not usable. t is null when the host's player
 * doesn't share its position (guests then stay on the same episode but aren't moved).
 */
export function cleanState(d) {
  const show = String(d?.show ?? '');
  const ep = Number(d?.ep);
  const known = d?.t !== null && d?.t !== undefined;
  const t = Number(d?.t);
  if (!/^\d{1,12}$/.test(show) || !Number.isInteger(ep) || ep < 1 || ep > 2000) return null;
  if (known && (!Number.isFinite(t) || t < 0 || t > 86400)) return null;
  const server = /^[a-z0-9_-]{1,40}$/.test(String(d?.server || '')) ? String(d.server) : null;
  const cat = d?.cat === 'dub' ? 'dub' : 'sub';
  return { show, ep, t: known ? Math.round(t * 10) / 10 : null, playing: Boolean(d.playing), server, cat, at: Date.now() };
}

export class PartyRoom {
  constructor(state,env) {
    this.db=env?.DB;
    this.state = state;
  }

  sockets(except) { return this.state.getWebSockets().filter((ws) => ws !== except); }
  infoOf(ws) {
    const a = (ws.deserializeAttachment?.() || {});
    return { id: a.id || '', name: a.name || 'Guest', host: this.state.getTags(ws).includes('host'), lastChat: a.lastChat || 0 };
  }
  roster(except) { return this.sockets(except).map((ws) => { const { id, name, host } = this.infoOf(ws); return { id, name, host }; }); }
  broadcast(message, except) {
    const text = JSON.stringify(message);
    for (const ws of this.sockets(except)) {
      try { ws.send(text); } catch { /* gone */ }
    }
  }

  async directory(room,state,force=false){
    if(!this.db||!room.code)return;
    if(!room.public||room.locked||!state){
      if(force)await this.db.prepare('DELETE FROM open_rooms WHERE site=? AND code=?').bind(room.site,room.code).run();
      return;
    }
    if(!force&&Date.now()-(this.listed||0)<60000)return;
    this.listed=Date.now();
    await this.db.prepare('INSERT OR REPLACE INTO open_rooms VALUES(?,?,?,?,?,?)').bind(room.site,room.code,state.show,state.ep,this.sockets().length,Date.now()+120000).run()
  }
  async fetch(request) {
    if (this.sockets().length >= MAX_PEOPLE) return new Response('This party is full', { status: 429 });
    const url = new URL(request.url);
    const given = url.searchParams.get('host') || '';
    let hostKey = await this.state.storage.get('hostKey');
    let role = 'guest';
    if (KEY.test(given)) {
      if (!hostKey) { hostKey = given; await this.state.storage.put('hostKey', given); }
      if (given === hostKey) role = 'host';
    }
    const room=await this.state.storage.get('controls')||{};
    const token=url.searchParams.get('resume')||'';
    const resume=/^[a-f0-9]{32}$/.test(token)?token:crypto.randomUUID().replaceAll('-','');
    if(role!=='host'&&room.locked&&!room.allowed?.includes(resume))return new Response('Locked',{status:403});
    if(role==='host'&&!room.code){
      room.site=url.hostname.startsWith('cinemee.')?'cinemee':'animee';
      room.code=url.pathname.split('/')[3];
      await this.state.storage.put('controls',room)
    }
    const pair = new WebSocketPair();
    const [client, server] = Object.values(pair);
    this.state.acceptWebSocket(server, [role]);
    const id = crypto.randomUUID().slice(0, 8);
    server.serializeAttachment?.({ id, resume, name: cleanName(url.searchParams.get('name')), lastChat: 0 });
    const last = (await this.state.storage.get('state')) || null;
    const people = this.roster();
    server.send(JSON.stringify({ type: 'hello', role, you: id, state: last, people, now: Date.now() }));
    server.send(JSON.stringify({type:'options',locked:!!room.locked,public:!!room.public,choices:room.choices||[],counts:(room.choices||[]).map((_,i)=>Object.values(room.votes||{}).filter(v=>v===i).length)}));
    this.broadcast({ type: 'roster', people }, server);
    await this.state.storage.setAlarm(Date.now() + QUIET_MS);
    return new Response(null, { status: 101, webSocket: client });
  }

  async webSocketMessage(ws, message) {
    if (typeof message !== 'string' || message.length > 500) return;
    let d;
    try { d = JSON.parse(message); } catch { return; }
    if(!d||typeof d!=='object')return;
    if(['vote','react','rename'].includes(d.type)){
      const attachment=ws.deserializeAttachment?.()||{};
      const actionKey='last_'+d.type;
      if(Date.now()-(attachment[actionKey]||0)<400)return;
      ws.serializeAttachment?.({...attachment,[actionKey]:Date.now()});
    }
    const me = this.infoOf(ws);
    if(['lock','kick','public','poll','vote'].includes(d.type)){
      if(!me.host&&d.type!=='vote')return;
      const room=await this.state.storage.get('controls')||{};
      if(d.type==='kick'||d.type==='lock'){
        const victim=d.type==='kick'?this.sockets().find(s=>this.infoOf(s).id===d.id&&!this.infoOf(s).host):null;
        if(d.type==='kick'&&!victim)return;
        room.locked=!!victim||!room.locked;
        if(room.locked)room.public=false;
        room.allowed=this.sockets(victim).map(s=>s.deserializeAttachment?.()?.resume).filter(Boolean);
        victim?.close(4003,'Removed by host');
      }
      if(d.type==='public'){room.public=!room.public;if(room.public)room.locked=false}
      if(d.type==='poll'){
        if(!Array.isArray(d.choices))return;
        room.choices=[...new Set(d.choices.slice(0,5).map(x=>String(x).trim().slice(0,48)).filter(Boolean))];
        room.votes={};
      }
      if(d.type==='vote'){
        const token=ws.deserializeAttachment?.()?.resume;
        if(!token||!Number.isInteger(d.i)||!room.choices?.[d.i]||room.votes[token]===d.i)return;
        if(!(token in room.votes)&&Object.keys(room.votes).length>=100)return;
        room.votes[token]=d.i;
      }
      await this.state.storage.put('controls',room);
      this.broadcast({type:'options',locked:!!room.locked,public:!!room.public,choices:room.choices||[],counts:(room.choices||[]).map((_,i)=>Object.values(room.votes||{}).filter(v=>v===i).length)});
      if(!['poll','vote'].includes(d.type))await this.directory(room,await this.state.storage.get('state'),true);
      return;
    }
    if (d.type === 'state' && me.host) {
      const state = cleanState(d);
      if (!state) return;
      await this.state.storage.put('state', state);
      this.broadcast({ type: 'state', state, now: Date.now() }, ws);
      await this.directory(await this.state.storage.get('controls')||{},state);
    } else if (d.type === 'react' && REACTIONS.includes(d.emoji)) {
      this.broadcast({ type: 'react', emoji: d.emoji, name: me.name }, ws);
    } else if (d.type === 'chat') {
      // At most one line a second per person; the name comes from the connection, not the message.
      if (Date.now() - me.lastChat < 1000) return;
      ws.serializeAttachment?.({ ...ws.deserializeAttachment?.(),id: me.id, name: me.name, lastChat: Date.now() });
      const line = cleanChat({ text: d.text, name: me.name });
      if (line) this.broadcast({ type: 'chat', ...line, host: me.host }, ws);
    } else if (d.type === 'rename') {
      ws.serializeAttachment?.({ ...ws.deserializeAttachment?.(),id: me.id, name: cleanName(d.name), lastChat: me.lastChat });
      this.broadcast({ type: 'roster', people: this.roster() });
    } else if (d.type === 'ping') {
      ws.send(JSON.stringify({ type: 'pong', now: Date.now() }));
    }
  }

  async webSocketClose(ws) {
    if(this.infoOf(ws).host)await this.directory(await this.state.storage.get('controls')||{},null,true);
    try { ws.close(); } catch { /* already closed */ }
    this.broadcast({ type: 'roster', people: this.roster(ws) }, ws);
  }
  async webSocketError(ws) { await this.webSocketClose(ws); }

  // 12 hours after the last person joined: forget the room if nobody is left.
  async alarm() {
    if (this.sockets().length > 0) await this.state.storage.setAlarm(Date.now() + QUIET_MS);
    else await this.state.storage.deleteAll();
  }
}
