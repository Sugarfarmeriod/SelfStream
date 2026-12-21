import asyncio,ssl,time,secrets,json,re,contextlib,hashlib,hmac,base64
from pathlib import Path
from collections import deque
from aiohttp import web,ClientError,DummyCookieJar,ClientSession,ClientTimeout,WSMsgType


import os
primary=os.getenv('PUBLIC_ORIGIN','https://localhost:8443')
allowed_origins={primary,os.getenv('RELAY_ORIGIN') or primary}
if any(not re.fullmatch(r'https://[A-Za-z0-9.-]+(?::[0-9]{1,5})?',origin) for origin in allowed_origins):
    raise ValueError('Invalid HTTPS origin')
ws_sources=' '.join('wss://'+x[8:] for x in sorted(allowed_origins))
cert=Path('cert')
tls=ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
def refresh():
    tls.load_cert_chain(cert/'fullchain.pem',cert/'privkey.pem')
refresh()
invite=Path('invite').read_text()
if not re.fullmatch(r'[A-Za-z0-9_-]{32}',invite):
    raise RuntimeError('Invalid viewer invite')
clients={}
host_key=Path('host.key').read_bytes()
if len(host_key)<32 or secrets.compare_digest(host_key, invite.encode()):
    raise RuntimeError("Invalid host secret")
# One friend's profile per invitation. Keep only the latest 120 messages.
state_path=Path('state/sealed.json')
room_id=hmac.new(host_key,invite.encode(),hashlib.sha256).hexdigest()
room=json.loads(state_path.read_text()) if state_path.exists() else {}
if room.get('room')!=room_id:
    room=dict(room=room_id,nickname='',history=[])
def save_room():
    tmp=state_path.with_suffix('.tmp')
    tmp.write_text(json.dumps(room,ensure_ascii=False))
    tmp.chmod(0o600)
    tmp.replace(state_path)
save_room()
used_tickets={}
sessions={}

def host_login(token):
    now=time.time()
    for store in (used_tickets,sessions):
        for k in list(store):
            if store[k]<now:
                del store[k]
    if token in sessions:
        return token
    if not re.fullmatch(r'host\.[0-9]{10}\.[a-f0-9]{32}\.[a-f0-9]{64}', token):
        return None
    payload,signature=token.rsplit('.',1)
    issued=int(payload.split('.')[1])
    expected=hmac.new(host_key,payload.encode(),hashlib.sha256).hexdigest()
    if not secrets.compare_digest(signature,expected) or not 0<=now-issued<90 or signature in used_tickets:
        return None
    used_tickets[signature]=issued+90
    session='session.'+secrets.token_urlsafe(32)
    sessions[session]=now+12*3600
    return session

def audience():
    peers=[dict(id=k[:8],profile=c.get('profile','')) for k,c in clients.items() if not c['host']]
    live_tiers=[t for t in ('high','mid','low') if tracks[t]['publisher'] is not None]
    return dict(count=len(peers),
                hostOnline=any(c['host'] for c in clients.values()),
                peers=peers,
                tiers=live_tiers)

pool=web.AppKey('pool',ClientSession)
routes=web.RouteTableDef()

@web.middleware
async def protect(req,handler):
    res=await handler(req)
    if res.prepared:
        return res
    res.headers.update({'Cache-Control':'no-store','Referrer-Policy':'no-referrer','X-Content-Type-Options':'nosniff','X-Frame-Options':'DENY'})
    return res

@routes.get('/private')
@routes.get('/')
async def index(req):
    html=Path('index.html').read_bytes()
    script=html.split(b'<script>',1)[1].split(b'</script>',1)[0].replace(b'\r\n',b'\n')
    digest=base64.b64encode(hashlib.sha256(script).digest()).decode()
    policy=(f"default-src 'none'; script-src 'self' 'sha256-{digest}'; "
            f"connect-src 'self' {ws_sources}; style-src 'self' 'unsafe-inline'; "
            "img-src 'self' data:; media-src 'self' blob:; worker-src 'self' blob:; "
            "object-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'")
    response=web.Response(body=html,content_type='text/html',charset='utf-8',
        headers={'Content-Security-Policy':policy,'Permissions-Policy':'camera=(), microphone=(), geolocation=()'})
    response.enable_compression()
    return response

tracks={t:dict(publisher=None,init=None,watchers={},recent=deque(),size=0) for t in ('high','mid','low')}
watchers={}
async def send_packet(ws,data):
    try:
        await asyncio.wait_for(ws.send_bytes(data) if isinstance(data,bytes) else ws.send_str(data),6)
    except Exception:
        await ws.close()
async def fanout(tier,data):
    for ws,queue in tuple(tracks[tier]['watchers'].values()):
        try: queue.put_nowait(data)
        except asyncio.QueueFull:
            asyncio.create_task(ws.close())
@routes.get('/cast')
async def cast(req):
    if req.headers.get('Origin')!=primary:
        raise web.HTTPForbidden()
    tier=req.query.get('tier','high')
    if tier not in tracks:
        raise web.HTTPBadRequest()
    tr=tracks[tier]
    ws=web.WebSocketResponse(max_msg_size=8200000,compress=False)
    await ws.prepare(req)
    try:
        ticket=await ws.receive_str(timeout=6)
        if tr['publisher'] is not None or not ticket.startswith('host.') or not host_login(ticket):
            await ws.close(code=4003)
            return ws
        tr['publisher']=ws
        await ws.send_str('OK')
        seq=0
        while True:
            packet=await ws.receive_bytes(timeout=15)
            if len(packet)<69 or not re.fullmatch(b'[0-9A-F]{40}',packet[:40]) or int(packet[32:40],16)!=seq:break
            if seq==0:
                tr['init']=packet
                await broadcast(audience())
            elif packet[:32]!=tr['init'][:32]:break
            if seq:
                tr['recent'].append(packet)
                tr['size']+=len(packet)
                while tr['size']>14000000 or len(tr['recent'])>260:
                    tr['size']-=len(tr['recent'].popleft())
            seq+=1
            await fanout(tier,packet)
    except (TypeError,ValueError,asyncio.TimeoutError,ConnectionError):pass
    finally:
        if tr['publisher'] is ws:
            tr['recent'].clear()
            tr['size']=0
            tr['init']=None
            tr['publisher']=None
            await fanout(tier,'end')
            await broadcast(audience())
        await ws.close()
    return ws

# Each viewer owns a short-lived capability for up to two extra delivery
# lanes. Only the original /watch handler can create it. Ciphertext stays intact.
bundles={}

def transport_buf(ws):
    w=getattr(ws,'_writer',None)
    t=getattr(w,'transport',None) if w else None
    return t.get_write_buffer_size() if t else 0

class Lane:
    __slots__=('ws','pending','inflight','send_q','queued_bytes','writer','penalties','last_penalty','last_ack','srtt','closed')
    def __init__(self,ws):
        self.ws=ws
        self.pending={}
        self.inflight=0
        self.send_q=asyncio.Queue()
        self.queued_bytes=0
        self.writer=None
        self.penalties=0.0
        self.last_penalty=0.0
        self.last_ack=time.monotonic()
        self.srtt=0.08
        self.closed=False

class Bundle:
    def __init__(self,primary,repair):
        self.repair=repair
        self.recent={}
        self.last_request=0
        self.recent_size=0
        self.repairs=set()
        self.key=secrets.token_hex(24)
        self.primary=primary
        self.lanes={}
        self.changed=asyncio.Event()
        self.number=0
        self.recycled=0
        bundles[self.key]=self

    def _eff_pen(self,lane,now):
        if lane.penalties<=0:return 0.0
        decay=max(0.0,1.0-(now-lane.last_penalty)/10.0)
        return lane.penalties*decay

    def _score(self,lane,now):
        pen=self._eff_pen(lane,now)
        load=lane.inflight+lane.queued_bytes+transport_buf(lane.ws)
        stall_bias=180000 if (lane.pending and now-lane.last_ack>1.2) else 0
        return load*(1.0+0.9*pen)+stall_bias

    def _enqueue(self,lane,payload):
        if lane.closed or lane.ws.closed:return False
        if isinstance(payload,bytes):lane.queued_bytes+=len(payload)
        lane.send_q.put_nowait(payload)
        return True

    async def _lane_writer(self,lane):
        try:
            while not lane.closed and not lane.ws.closed:
                payload=await lane.send_q.get()
                if payload is None:break
                if isinstance(payload,bytes):
                    lane.queued_bytes=max(0,lane.queued_bytes-len(payload))
                    self.changed.set()
                    await asyncio.wait_for(lane.ws.send_bytes(payload),5)
                else:
                    await asyncio.wait_for(lane.ws.send_str(payload),5)
        except (TimeoutError,ConnectionError,RuntimeError,asyncio.CancelledError):
            pass
        finally:
            lane.closed=True
            self.changed.set()
            if not lane.ws.closed:
                asyncio.create_task(lane.ws.close())

    async def recover(self,tokens):
        # Preserve order within the failed lane, without waiting a full RTT per loss.
        sent=0
        now=time.monotonic()
        for token in tokens:
            if self.primary.closed or self.key not in bundles:return
            payload=self.recent.get(token)
            if payload is None:continue
            choices=[l for l in self.lanes.values() if not l.closed and not l.ws.closed and l.send_q.qsize()<36]
            if not choices:return
            target=min(choices,key=lambda l:self._score(l,now))
            self.repairs.add(token)
            if not self._enqueue(target,bytes([token[0]|128])+token[1:]+payload):return
            sent+=len(payload)
            if sent>=1048576:break

    async def read(self,ws):
        lane=Lane(ws)
        lane.writer=asyncio.create_task(self._lane_writer(lane))
        self.lanes[ws]=lane
        self.changed.set()
        try:
            async for msg in ws:
                if msg.type!=WSMsgType.BINARY:break
                if self.repair and len(msg.data)>=5 and len(msg.data)<=33 and (len(msg.data)-1)%4==0 and msg.data[0]==1:
                    now=time.monotonic()
                    if now-self.last_request<0.015:continue
                    self.last_request=now
                    choices=[l for l in self.lanes.values() if not l.closed and not l.ws.closed and l.send_q.qsize()<40]
                    if not choices:continue
                    for off in range(1,len(msg.data),4):
                        token=msg.data[off:off+4]
                        payload=self.recent.get(token)
                        if payload is None:continue
                        target=lane if (not lane.closed and transport_buf(ws)<262144 and lane.send_q.qsize()<20) else min(choices,key=lambda l:self._score(l,now))
                        self.repairs.add(token)
                        self._enqueue(target,bytes([token[0]|128])+token[1:]+payload)
                    continue
                if len(msg.data)!=4:break
                now=time.monotonic()
                token=msg.data
                if self.repair and token[0]&128:
                    token=bytes([token[0]&127])+token[1:]
                    if token not in self.repairs:continue
                    for other in self.lanes.values():
                        entry=other.pending.pop(token,None)
                        if entry is not None:
                            other.inflight=max(0,other.inflight-entry[0])
                            other.penalties=min(10.0,self._eff_pen(other,now)+1.2)
                            other.last_penalty=now
                else:
                    entry=lane.pending.pop(token,None)
                    if entry is None:
                        if not self.repair:break
                    else:
                        lane.inflight=max(0,lane.inflight-entry[0])
                        lane.last_ack=now
                        sample=max(0.005,min(2.0,now-entry[1]))
                        lane.srtt=0.8*lane.srtt+0.2*sample
                        if lane.penalties>0:lane.penalties=max(0.0,lane.penalties-0.15)
                self.changed.set()
        finally:
            lane.closed=True
            if lane.writer:
                try:lane.send_q.put_nowait(None)
                except Exception:pass
                lane.writer.cancel()
            self.lanes.pop(ws,None)
            self.changed.set()
            stranded=tuple(lane.pending)
            if self.repair and ws is not self.primary and stranded and not self.primary.closed:
                asyncio.create_task(self.recover(stranded))
            if not self.repair and ws is not self.primary and stranded and not self.primary.closed:
                asyncio.create_task(self.primary.close())

    async def write(self,queue):
        try:
            while not self.primary.closed:
                data=await queue.get()
                if not isinstance(data,bytes):
                    pl=self.lanes.get(self.primary)
                    if pl and not pl.closed:self._enqueue(pl,data)
                    else:await send_packet(self.primary,data)
                    continue
                while True:
                    self.changed.clear()
                    now=time.monotonic()
                    all_open=[l for l in self.lanes.values() if not l.closed and not l.ws.closed]
                    if not all_open:
                        await asyncio.wait_for(self.changed.wait(),9)
                        continue
                    # Recycle poisoned secondary lanes that repeatedly cause repairs or stall >2.2s while another lane is healthy.
                    if self.repair and len(all_open)>1:
                        healthy=[l for l in all_open if l.inflight<524288 and self._eff_pen(l,now)<2.0 and (not l.pending or now-l.last_ack<1.5)]
                        if healthy:
                            for l in list(all_open):
                                if l.ws is self.primary:continue
                                oldest=next(iter(l.pending.values()))[1] if l.pending else now
                                if self._eff_pen(l,now)>=4.0 or (l.pending and now-oldest>2.2 and now-l.last_ack>1.8):
                                    l.closed=True
                                    self.recycled+=1
                                    asyncio.create_task(l.ws.close())
                    lanes=[l for l in all_open if not l.closed and len(l.pending)<72 and l.send_q.qsize()<28 and (l.inflight+l.queued_bytes)<1048576 and transport_buf(l.ws)<524288]
                    if lanes:break
                    await asyncio.wait_for(self.changed.wait(),9)
                target=min(lanes,key=lambda l:self._score(l,now))
                token=self.number.to_bytes(4,'big')
                self.number+=1
                size=len(data)
                target.pending[token]=(size,now)
                target.inflight+=size
                if self.repair:
                    self.recent[token]=data
                    self.recent_size+=size
                    while len(self.recent)>260 or self.recent_size>14000000:
                        old=next(iter(self.recent))
                        self.repairs.discard(old)
                        self.recent_size-=len(self.recent.pop(old))
                if not self._enqueue(target,token+data):
                    if target.ws is self.primary or not self.repair:raise ConnectionError()
                    asyncio.create_task(target.ws.close())
        except (TimeoutError,ConnectionError,RuntimeError):
            await self.primary.close()

    def close(self):
        bundles.pop(self.key,None)
        for s,l in tuple(self.lanes.items()):
            l.closed=True
            if l.writer:l.writer.cancel()
            if s is not self.primary:asyncio.create_task(s.close())

@routes.get('/lane')
async def lane(req):
    if req.headers.get('Origin') not in allowed_origins:
        raise web.HTTPForbidden()
    ws=web.WebSocketResponse(max_msg_size=128,compress=False,heartbeat=20)
    await ws.prepare(req)
    try:
        key=await ws.receive_str(timeout=6)
        b=bundles.get(key)
        if b and not b.primary.closed and len(b.lanes)<3:
            await b.read(ws)
    except (TypeError,TimeoutError,ConnectionError):pass
    finally:await ws.close()
    return ws

@routes.get('/watch')
async def watch(req):
    if req.headers.get('Origin') not in allowed_origins:
        raise web.HTTPForbidden()
    ws=web.WebSocketResponse(max_msg_size=256,compress=False,heartbeat=20)
    await ws.prepare(req)
    writer=None
    bundle=None
    sid=None
    tier='high'
    try:
        raw=await ws.receive_str(timeout=6)
        sid,_,req_tier=raw.partition(':')
        req_tier,_,resume=req_tier.partition(':')
        if sid not in clients or clients[sid]['host']:
            await ws.close(code=4003)
            return ws
        tier=req_tier if req_tier in tracks else 'high'
        if tracks[tier]['publisher'] is None and tracks['high']['publisher'] is not None:
            tier='high'
        old=watchers.pop(sid,None)
        if old is not None:
            old_ws,old_tier=old
            tracks[old_tier]['watchers'].pop(sid,None)
            asyncio.create_task(old_ws.close())
        queue=asyncio.Queue(maxsize=240)
        watchers[sid]=(ws,tier)
        tracks[tier]['watchers'][sid]=(ws,queue)
        tr=tracks[tier]
        init=tr['init']
        queue.put_nowait(init or 'end')
        if init and re.fullmatch('[A-F0-9]{40}',resume) and resume[:32].encode()==init[:32]:
            after=int(resume[32:],16)
            tail=[p for p in tr['recent'] if int(p[32:40],16)>after]
            if tail and len(tail)<=queue.maxsize-4 and int(tail[0][32:40],16)==after+1:
                for packet in tail:queue.put_nowait(packet)
        async def write():
            while not ws.closed: await send_packet(ws,await queue.get())
        if req.query.get('parallel')=='1':
            bundle=Bundle(ws,req.query.get('repair')=='1')
            await ws.send_str('lanes:'+bundle.key)
            writer=asyncio.create_task(bundle.write(queue))
            await bundle.read(ws)
        else:
            writer=asyncio.create_task(write())
            async for frame in ws:break
    except (TypeError,asyncio.TimeoutError):pass
    finally:
        if bundle:bundle.close()
        if writer:
            cur=watchers.get(sid)
            if cur is not None and cur[0] is ws:
                watchers.pop(sid,None)
            cur_t=tracks[tier]['watchers'].get(sid)
            if cur_t is not None and cur_t[0] is ws:
                tracks[tier]['watchers'].pop(sid,None)
            writer.cancel()
        await ws.close()
    return ws

report_file=Path('state/playback.json')
reports=json.loads(report_file.read_text()) if report_file.exists() else []

def record_report(box):
    # One friend per invite. Reserve and commit without yielding to another socket.
    now=int(time.time()*1000)
    if not isinstance(box,str) or not re.fullmatch(r'[A-Za-z0-9+/]{64,4096}={0,2}',box):
        return 'invalid'
    if reports and reports[-1]['room']==room_id:
        last=reports[-1]
        if last['box']==box:return 'saved'
        if now-last['ts']<300000:return 'limited'
    rows=[r for r in reports if r['room']==room_id][-19:]
    rows.append(dict(room=room_id,ts=now,box=box))
    tmp=report_file.with_suffix('.tmp')
    try:
        tmp.write_text(json.dumps(rows))
        tmp.chmod(0o600)
        tmp.replace(report_file)
    except OSError:
        return 'failed'
    reports[:]=rows
    return 'saved'

@routes.get('/secure')
async def socket(req):
    if req.headers.get('Origin') not in allowed_origins:
        raise web.HTTPForbidden()
    ws=web.WebSocketResponse(heartbeat=25,max_msg_size=8192,compress=False)
    await ws.prepare(req)
    sid=secrets.token_hex(16)
    try:
        token=await ws.receive_str(timeout=6)
        session=host_login(token)
        if not session and not secrets.compare_digest(token.encode(),invite.encode()):
            await ws.close(code=4003)
            return ws
        ws['host']=bool(session)
        ws['profile']=''
        clients[sid]=ws
        default_name='好友'+sid[:4].upper()
        await ws.send_json(dict(sid=sid,resume=True,lanes=True,repair=True,batchRepair=True,tiers=audience()['tiers'],host=bool(session),session=session,alias=default_name))
        for line in tuple(room['history']):
            await ws.send_json(dict(line,replay=True))
        await broadcast(audience())
        last=last_name=last_probe=0
        async for msg in ws:
            if msg.type!=WSMsgType.TEXT:
                continue
            data=json.loads(msg.data)
            if not isinstance(data,dict): continue
            if 'probe' in data:
                now=time.monotonic()
                if type(data['probe']) is int and 0<data['probe']<2**31 and now-last_probe>=1:
                    last_probe=now
                    await ws.send_json(dict(echo=data['probe']))
                continue
            if 'playbackReport' in data:
                if not session:
                    await ws.send_json(dict(reportStatus=record_report(data['playbackReport'])))
                continue
            if not session and 'profile' in data:
                if time.monotonic()-last_name>=0.15:
                    last_name=time.monotonic()
                    value=data['profile']
                    if not isinstance(value,str) or not re.fullmatch(r'[A-Za-z0-9+/]{38,600}={0,2}',value):continue
                    if value!=ws['profile']:
                        ws['profile']=value
                        await broadcast(audience())
                continue
            if not session and 'nickname' in data:
                continue
            if 'ping' in data:
                value=data['ping']
                if isinstance(value,str) and re.fullmatch(r'[A-Za-z0-9+/]{38,600}={0,2}',value):
                    await broadcast(dict(ping=value,host=bool(session),ts=int(time.time()*1000)))
                continue
            if time.monotonic()-last<0.45:
                await ws.send_json(dict(notice="发送太快，请稍后再试"))
                continue
            last=time.monotonic()
            box=data.get('box')
            if isinstance(box,str) and re.fullmatch(r'[A-Za-z0-9+/]{38,3500}={0,2}',box):
                line=dict(box=box,host=bool(session),ts=int(time.time()*1000))
                room['history'].append(line)
                del room['history'][:-120]
                save_room()
                await broadcast(line)
    except (ValueError,TypeError,AttributeError,asyncio.TimeoutError): pass
    finally:
        cur=watchers.get(sid)
        if cur is not None:await cur[0].close()
        if clients.pop(sid,None) is not None:
            await broadcast(audience())
    return ws

async def broadcast(data):
    await asyncio.gather(*(asyncio.wait_for(ws.send_json(data),3) for ws in list(clients.values())),return_exceptions=True)

async def maintain():
    while True:
        try:
            refresh()


        except Exception as exc: print('Maintenance:',exc)
        await asyncio.sleep(300)

async def lifecycle(app):
    app[pool]=ClientSession(cookie_jar=DummyCookieJar(),timeout=ClientTimeout(total=18))
    task=asyncio.create_task(maintain())
    yield
    task.cancel()
    await app[pool].close()
    with contextlib.suppress(asyncio.CancelledError): await task

app=web.Application(middlewares=[protect])
app.cleanup_ctx.append(lifecycle)
app.add_routes(routes)
web.run_app(app,host=os.getenv('BIND','127.0.0.1'),port=int(os.getenv('PORT','8443')),ssl_context=tls,access_log=None,handler_cancellation=True)
