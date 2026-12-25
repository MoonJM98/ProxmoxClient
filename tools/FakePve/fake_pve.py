import json, ssl, time, sys, re, os, glob, importlib.util, urllib.parse, subprocess, threading, shutil, tempfile
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
# 보안 키(webauthn@pam) 질문의 challenge(base64url)
WEBAUTHN_CHALLENGE='q83vEjRWeJA-_w'
now=int(time.time())
GUESTS=[
 dict(id='qemu/100',type='qemu',vmid=100,name='web-01',node='pve1',status='running',cpu=0.123,maxcpu=4,mem=2_400_000_000,maxmem=4_294_967_296,disk=0,maxdisk=34_359_738_368,netin=12_345_678_900,netout=2_345_678_900,uptime=86400*3+3600*5,template=0,tags='web;prod'),
 dict(id='qemu/101',type='qemu',vmid=101,name='db-01',node='pve1',status='running',cpu=0.47,maxcpu=8,mem=12_000_000_000,maxmem=17_179_869_184,disk=0,maxdisk=107_374_182_400,netin=5_000_000,netout=9_000_000,uptime=7200,template=0),
 dict(id='lxc/200',type='lxc',vmid=200,name='dns',node='pve2',status='running',cpu=0.01,maxcpu=1,mem=60_000_000,maxmem=536_870_912,disk=1_200_000_000,maxdisk=8_589_934_592,netin=100_000,netout=200_000,uptime=3600*30,template=0),
 dict(id='qemu/102',type='qemu',vmid=102,name='win11-test',node='pve2',status='stopped',cpu=0,maxcpu=4,mem=0,maxmem=8_589_934_592,disk=0,maxdisk=68_719_476_736,netin=0,netout=0,uptime=0,template=0),
 dict(id='qemu/9000',type='qemu',vmid=9000,name='debian-12-template',node='pve1',status='stopped',cpu=0,maxcpu=2,mem=0,maxmem=2_147_483_648,disk=0,maxdisk=10_737_418_240,netin=0,netout=0,uptime=0,template=1),
]
NODES=[dict(id='node/pve1',type='node',node='pve1',status='online',cpu=0.18,maxcpu=16,mem=40_000_000_000,maxmem=68_719_476_736,disk=20_000_000_000,maxdisk=100_000_000_000,uptime=86400*12,level=''),
       dict(id='node/pve2',type='node',node='pve2',status='online',cpu=0.05,maxcpu=8,mem=9_000_000_000,maxmem=34_359_738_368,disk=10_000_000_000,maxdisk=100_000_000_000,uptime=86400*40,level='')]
STOR=[dict(id='storage/pve1/local',type='storage',storage='local',node='pve1',plugintype='dir',content='iso,vztmpl,backup',disk=40_000_000_000,maxdisk=100_000_000_000,status='available'),
      dict(id='storage/pve1/local-lvm',type='storage',storage='local-lvm',node='pve1',plugintype='lvmthin',content='images,rootdir',disk=300_000_000_000,maxdisk=400_000_000_000,status='available'),
      dict(id='storage/pve2/nas',type='storage',storage='nas',node='pve2',plugintype='nfs',content='backup,iso',disk=1_500_000_000_000,maxdisk=4_000_000_000_000,status='available')]
TASKS=[]
def upid(node,typ,vid,user='root@pam'):
    t=int(time.time()); return f"UPID:{node}:0000A1B2:0012C3D4:{t:08X}:{typ}:{vid}:{user}:"
for i,(n,t,v,st) in enumerate([('pve1','qmstart','100','OK'),('pve2','vzdump','200','OK'),('pve1','qmshutdown','101','ERROR: VM quit/powerdown failed - got timeout'),('pve2','aptupdate','','OK')]):
    u=upid(n,t,v); TASKS.append(dict(upid=u,node=n,type=t,id=v,user='root@pam',starttime=now-600*(i+1),endtime=now-600*(i+1)+20,status=st))
PENDING={}
ON_POWER=[] # 전원 작업이 성공하면 부른다(vmid, 동작) — 라우트 파일이 넣는다
SNAPS={100:[dict(name='before-upgrade',description='apt full-upgrade 전',snaptime=now-86400*2,vmstate=0,parent=None),dict(name='current',description='You are here!',digest='x')]}
# ---- 확장 경로: routes/*.py 가 route(method, regex)(handler) 로 등록한다. 같은 경로는 목록에서 먼저 맞는 것이 답한다 ----
ROUTES=[]
def route(method, pattern):
    def deco(fn):
        ROUTES.append((method, re.compile(pattern), fn)); return fn
    return deco
def front(method, pattern):
    """route 와 같지만 다른 파일보다 먼저 답한다 — 답을 조금만 바꾸려면 안에서 answer(method, m.string, query, body) 를 부른다."""
    def deco(fn):
        ROUTES.insert(0, (method, re.compile(pattern), fn)); return fn
    return deco
_ANSWERING=threading.local()
def answer(method, path, query=None, body=None, skip=lambda fn: False):
    """그 경로의 답. 처리기가 제 경로를 물으면 이미 답하는 중인 것은 건너뛰어 다음 처리기의 답이 된다."""
    calls=_ANSWERING.__dict__.setdefault('calls',[])
    for name, rx, fn in list(ROUTES):
        call=(fn, method, path)
        m=rx.fullmatch(path) if name==method and call not in calls and not skip(fn) else None
        if m:
            calls.append(call)
            try: return fn(m, {} if query is None else query, {} if body is None else body)
            finally: calls.remove(call)
    raise PveError(501, f"Method '{method} {path}' not implemented")
def shared(method, path, name):
    """그 경로에 답하는 파일의 전역 값 — 다른 파일의 자료를 함께 쓸 때."""
    return next(fn for kind, rx, fn in ROUTES if kind==method and rx.fullmatch(path)).__globals__[name]
def load_routes():
    here=os.path.dirname(os.path.abspath(__file__))
    for path in sorted(glob.glob(os.path.join(here,'routes','*.py'))):
        spec=importlib.util.spec_from_file_location('route_'+os.path.basename(path)[:-3], path)
        mod=importlib.util.module_from_spec(spec); mod.STATE=sys.modules[__name__]
        mod.route, mod.front, mod.answer, mod.shared = route, front, answer, shared
        spec.loader.exec_module(mod)
STATE_FLAGS={}
class Status(tuple):
    """경로 처리기가 오류 상태로 답할 때: return STATE.Status(403, None)"""
    def __new__(cls, code, data=None): return tuple.__new__(cls, (code, data))
class Page(list):
    """목록 일부 — 실서버처럼 응답에 전체 개수(total)를 함께 준다. 더 붙인 값(changes 등)도 응답에 넣는다"""
    def __init__(self, items, total): super().__init__(items); self.total=total
# 경로 처리기가 raise STATE.PveError(500, '...') 하면 실서버처럼 {"data":null,"message":...} 로 거절한다(digest 불일치 등)
class PveError(Exception):
    # errors: 매개변수 검증 실패(400)의 칸별 까닭 {칸 이름: 글}
    def __init__(self, code, message, errors=None): super().__init__(message); self.code=code; self.message=message; self.errors=errors
class H(BaseHTTPRequestHandler):
    def ext(self, method, path, body=None):
        if not any(name==method and rx.fullmatch(path) for name, rx, _ in ROUTES): return False
        q={k:v[0] for k,v in urllib.parse.parse_qs(urllib.parse.urlparse(self.path).query, keep_blank_values=True).items()}
        try: r=answer(method, path, q, body)
        except PveError as e: self.send_error_json(e.code, e.message, e.errors); return True
        if isinstance(r, Status): self.send(r[1], r[0])
        else: self.send(r)
        return True
    def log_message(self, fmt, *a): sys.stderr.write("REQ %.3f %s\n"%(time.time()%1000, fmt%a))
    def send_response(self, code, message=None):
        super().send_response(code, message)
        if code!=101: self.send_header('Connection','close') # 응답마다 닫는다고 알린다 — 모르면 앱이 닫힌 연결을 다시 쓰다 가끔 실패한다
    def send(self, data, code=200):
        beside={k:v for k in ('total','changes') if (v:=getattr(data,k,None)) is not None} # data 옆에 붙는 값
        b=json.dumps({'data':data, **beside}).encode(); self.send_response(code); self.send_header('Content-Type','application/json'); self.send_header('Content-Length',str(len(b))); self.end_headers(); self.wfile.write(b)
    def send_error_json(self, code, message, errors=None):
        b=json.dumps({'data':None,'message':message, **({'errors':errors} if errors else {})}).encode(); self.send_response(code, message.strip()); self.send_header('Content-Type','application/json'); self.send_header('Content-Length',str(len(b))); self.end_headers(); self.wfile.write(b)
    def expired(self, path):
        # /__fake/expire 뒤로는 티켓 갱신까지 모두 거부 — 세션 만료 처리 검사용
        if path=='/__fake/expire':
            STATE_FLAGS['expired']=True; self.send(True); return True
        # /__fake/termdrop?on=1 — 터미널 웹소켓을 인증("OK") 직후 바로 닫는다(연결하자마자 끊기는 경우 검사), on=0 으로 끈다
        if path=='/__fake/termdrop':
            STATE_FLAGS['termdrop']=urllib.parse.parse_qs(urllib.parse.urlparse(self.path).query).get('on',['1'])[0]=='1'
            self.send(STATE_FLAGS['termdrop']); return True
        if STATE_FLAGS.get('expired') and path!='/access/domains': # 인증 영역 목록은 로그인 전에도 답한다
            sys.stderr.write("EXPIRED %s\n"%path); self.send(None,401); return True
        return False
    # 열린 콘솔·터미널을 서버가 끊는 경우 — 게스트가 꺼져 있으면 정상으로 닫고, /__fake/set?console_drop=값 이 바뀌면 그냥 끊는다.
    # real_shell=1 이면 그 뒤로 여는 터미널에 진짜 bash 를 붙인다(파일 올리기 검사).
    # console_fail=1 이면 VNC 를 새로 열 수 없다(vncproxy 500), term_reject=1 이면 터미널이 인증("OK") 전에 닫힌다
    def watch_console(self, path):
        m=re.match(r'/nodes/[^/]+/(?:qemu|lxc)/(\d+)/',path); sock=self.connection; drop=STATE_FLAGS.get('console_drop')
        guest=next((g for g in GUESTS if m and g['vmid']==int(m.group(1))),{})
        def watch():
            while sock.fileno()>=0:
                time.sleep(0.1); off=guest.get('status')=='stopped'
                if not off and STATE_FLAGS.get('console_drop')==drop: continue
                try:
                    if off: sock.sendall(bytes([0x88,0x02,0x03,0xE8]))
                    sock.shutdown(2)
                except OSError: pass
                return
        threading.Thread(target=watch,daemon=True).start()
    def do_GET(self):
        p=urllib.parse.urlparse(self.path); path=urllib.parse.unquote(p.path.replace('/api2/json',''))
        if self.expired(path): return
        # 느린 서버 흉내 — 모든 GET 에 지연(왕복), 저장소 파일 목록은 따로 더 느리게(디스크를 훑는 실서버처럼)
        delay=int(os.environ.get('FAKEPVE_DELAY_MS','0'))
        if '/content' in path: delay+=int(os.environ.get('FAKEPVE_SLOW_CONTENT_MS','0'))
        if delay: time.sleep(delay/1000)
        if path.endswith('/vncwebsocket') and self.headers.get('Upgrade','').lower()=='websocket':
            self.watch_console(path)
            # termproxy 가 준 포트(5901)면 가짜 셸, 아니면 VNC 화면
            if urllib.parse.parse_qs(p.query).get('port',[''])[0]=='5901':
                import term; term.serve(self, drop=STATE_FLAGS.get('termdrop', False), reject=STATE_FLAGS.get('term_reject')=='1', real=STATE_FLAGS.get('real_shell')=='1'); self.close_connection=True; return
            import vnc; vnc.serve(self); self.close_connection=True; return
        m=re.match(r'/nodes/[^/]+/qemu/(\d+)/rdp/([^/]+)$',path)
        if m and self.headers.get('Upgrade','').lower()=='websocket':
            import rdp; rdp.serve(self, int(m.group(1)), m.group(2)); self.close_connection=True; return # RDCleanPath 프록시
        if self.ext('GET', path): return
        if path=='/version': return self.send(dict(version='9.0.10',release='9.0',repoid='abcdef'))
        if path=='/cluster/resources':
            q=urllib.parse.parse_qs(p.query).get('type',[''])[0]
            if q=='vm': return self.send(GUESTS)
            if q=='storage': return self.send(STOR)
            return self.send(GUESTS+NODES+STOR)
        if path=='/cluster/tasks': return self.send(TASKS)
        m=re.match(r'/nodes/(\w+)/status$',path)
        if m: return self.send(dict(cpu=0.18,cpuinfo=dict(cores=8,sockets=2,cpus=16,model='AMD EPYC 7302P 16-Core Processor'),kversion='Linux 6.14.8-2-pve #1 SMP PREEMPT_DYNAMIC',uptime=86400*12,loadavg=['0.52','0.61','0.70'],memory=dict(used=40_000_000_000,total=68_719_476_736,free=1),swap=dict(used=100_000_000,total=8_589_934_592,free=1),rootfs=dict(used=20_000_000_000,total=100_000_000_000,avail=80_000_000_000)))
        m=re.match(r'/nodes/(\w+)/(qemu|lxc)/(\d+)/status/current',path)
        if m:
            node,kind,vmid=m.groups(); g=next((x for x in GUESTS if (x['node'],x['type'],x['vmid'])==(node,kind,int(vmid))),None)
            if not g: return self.send_error_json(500,f"Configuration file 'nodes/{node}/{'qemu-server' if kind=='qemu' else 'lxc'}/{vmid}.conf' does not exist\n") # 지웠거나 다른 노드로 옮긴 게스트
            return self.send(dict(status='stopped' if g['status']=='stopped' else 'running',qmpstatus=g.get('qmp',g['status'])))
        m=re.match(r'/nodes/(\w+)/(qemu|lxc)/(\d+)/snapshot$',path)
        if m: return self.send(SNAPS.get(int(m.group(3)),[dict(name='current',description='You are here!')]))
        m=re.match(r'/nodes/(\w+)/(qemu|lxc)/(\d+)/config',path)
        if m: return self.send(dict(name='web-01',cores=4,sockets=1,memory=4096,ostype='l26',net0='virtio=BC:24:11:AA:BB:CC,bridge=vmbr0,firewall=1',scsi0='local-lvm:vm-100-disk-0,iothread=1,size=32G',boot='order=scsi0;net0',agent='1',digest='abc',description='웹 서버 (프로덕션)'))
        m=re.match(r'/nodes/(\w+)/qemu/(\d+)/agent/network-get-interfaces',path)
        if m: return self.send(dict(result=[{'name':'lo','ip-addresses':[{'ip-address':'127.0.0.1','ip-address-type':'ipv4','prefix':8}]},{'name':'eth0','ip-addresses':[{'ip-address':'192.168.10.21','ip-address-type':'ipv4','prefix':24},{'ip-address':'fe80::1','ip-address-type':'ipv6','prefix':64},{'ip-address':'2001:db8::21','ip-address-type':'ipv6','prefix':64}]}]))
        m=re.match(r'/nodes/(\w+)/lxc/(\d+)/interfaces',path)
        if m: return self.send([dict(name='eth0',inet='192.168.10.53/24',inet6='fe80::2/64',hwaddr='x')])
        m=re.match(r'/nodes/(\w+)/tasks/([^/]+)/status',path)
        if m:
            if STATE_FLAGS.get('task_unreadable')=='1': return self.send(None,403)
            u=urllib.parse.unquote(m.group(2)); t=PENDING.get(u)
            if t and time.time()<t['done']: return self.send(dict(status='running',upid=u,starttime=int(t['start'])))
            if t and not t.get('applied'): t['applied']=True; t['apply']()
            return self.send(dict(status='stopped',exitstatus=t.get('exit','OK') if t else 'OK',upid=u,starttime=int(t['start']) if t else now)) # 끝난 시각은 실서버도 주지 않는다
        m=re.match(r'/nodes/(\w+)/tasks/([^/]+)/log',path)
        if m: return self.send([dict(n=1,t='starting task'),dict(n=2,t='doing things...'),dict(n=3,t='TASK OK')])
        # 모르는 목록 요청은 빈 목록으로 — 화면은 뜨고, 처리 못 한 경로는 로그에 남긴다
        sys.stderr.write("UNHANDLED GET %s\n"%path); self.send([])
    def do_POST(self):
        p=urllib.parse.urlparse(self.path); path=p.path.replace('/api2/json','')
        ln=int(self.headers.get('Content-Length',0)); body=urllib.parse.parse_qs(self.rfile.read(ln).decode(),keep_blank_values=True)
        flat={k:v[0] for k,v in body.items()}
        if self.expired(path): return
        if path.endswith('/termproxy'):
            sys.stderr.write("TERM termproxy %s %s\n"%(path, flat))
            return self.send(dict(port=5901, ticket='PVEVNC:TERM', user='root@pam', upid=upid('pve1','vncshell','')))
        if path.endswith('/vncproxy'):
            if STATE_FLAGS.get('console_fail')=='1': return self.send(None,500)
            return self.send(dict(port=5900, ticket='PVEVNC:FAKE', user='root@pam', cert='', upid=upid('pve1','vncproxy','100')))
        if path!='/access/ticket' and self.ext('POST', urllib.parse.unquote(path), flat): return
        if path=='/access/ticket':
            if STATE_FLAGS.get('ticket_delay_ms'): time.sleep(int(STATE_FLAGS['ticket_delay_ms'])/1000) # 연결 취소 검사
            # 2단계 인증 사용자 tfa@pam / secret — TOTP 123456, 복구 키 1234-5678-9abc-def0(PVE 7.2+ 새 형식)
            pw=flat.get('password','')
            # 보안 키 사용자 webauthn@pam / secret — 질문에 webauthn(+totp). 응답은 서명 검증 없이 모양만 본다:
            # webauthn:{id,type,challenge,rawId,response{authenticatorData,clientDataJSON,signature}},
            # clientDataJSON 의 type·challenge·origin("https://"+Host 헤더)이 맞아야 통과
            if flat.get('username')=='webauthn@pam':
                if 'tfa-challenge' in flat:
                    ok=False
                    if pw.startswith('webauthn:'):
                        try:
                            import base64
                            b64=lambda t: base64.urlsafe_b64decode(t+'='*(-len(t)%4))
                            r=json.loads(pw[len('webauthn:'):]); cd=json.loads(b64(r['response']['clientDataJSON']))
                            ok=(r.get('type')=='public-key' and r.get('challenge')==WEBAUTHN_CHALLENGE and r.get('id')==r.get('rawId')
                                and b64(r['id'])==b'fake-credential' and len(b64(r['response']['authenticatorData']))>=37
                                and len(b64(r['response']['signature']))>0 and cd.get('type')=='webauthn.get'
                                and cd.get('challenge')==WEBAUTHN_CHALLENGE and cd.get('origin')=='https://'+self.headers.get('Host',''))
                            sys.stderr.write("TFA webauthn clientData %s\n"%json.dumps(cd))
                        except Exception as e: sys.stderr.write("TFA webauthn bad %r\n"%e)
                    elif pw=='totp:123456': ok=True
                    sys.stderr.write("TFA answer %s %s\n"%(pw.split(':')[0], 'ok' if ok else 'rejected'))
                    if ok: return self.send(dict(ticket='PVE:webauthn@pam:0000::sig',CSRFPreventionToken='csrf',username='webauthn@pam'))
                    return self.send(None,401)
                if pw.startswith('PVE:webauthn@pam:'): return self.send(dict(ticket='PVE:webauthn@pam:0001::sig',CSRFPreventionToken='csrf',username='webauthn@pam'))
                if pw!='secret': return self.send(None,401)
                chal=json.dumps(dict(totp=True,webauthn=dict(publicKey=dict(challenge=WEBAUTHN_CHALLENGE,timeout=60000,rpId='pve.example',
                    allowCredentials=[dict(type='public-key',id='ZmFrZS1jcmVkZW50aWFs')],userVerification='discouraged'))),separators=(',',':'))
                return self.send(dict(ticket='PVE:!tfa!'+urllib.parse.quote(chal,safe="{}[],\"!'()*")+':%08X::sig'%int(time.time()),username='webauthn@pam',NeedTFA=1,CSRFPreventionToken='csrf'))
            if flat.get('username')=='tfa@pam' or 'tfa-challenge' in flat:
                if 'tfa-challenge' in flat:
                    ok=flat['tfa-challenge'].startswith('PVE:!tfa!') and pw in ('totp:123456','recovery:1234-5678-9abc-def0','yubico:ccccccfakeyubikeyotp')
                    sys.stderr.write("TFA answer %s %s\n"%(pw.split(':')[0], 'ok' if ok else 'rejected'))
                    if ok: return self.send(dict(ticket='PVE:tfa@pam:0000::sig',CSRFPreventionToken='csrf',username='tfa@pam'))
                    return self.send(None,401)
                if pw.startswith('PVE:tfa@pam:'): return self.send(dict(ticket='PVE:tfa@pam:0001::sig',CSRFPreventionToken='csrf',username='tfa@pam'))
                if pw!='secret': return self.send(None,401)
                chal=json.dumps(dict(totp=True,recovery=[0,2,5,7],**(dict(yubico=True) if STATE_FLAGS.get('tfa_yubico')=='1' else {})),separators=(',',':'))
                return self.send(dict(ticket='PVE:!tfa!'+urllib.parse.quote(chal,safe="{}[],\"!'()*")+':%08X::sig'%int(time.time()),username='tfa@pam',NeedTFA=1,CSRFPreventionToken='csrf'))
            if pw.startswith('PVE:!tfa!'): return self.send(None,401) # 반쪽 티켓은 비밀번호로 못 쓴다(incomplete ticket)
            if pw.startswith('PVE:kim@sso:'): return self.send(dict(ticket='PVE:kim@sso:0001::sig',CSRFPreventionToken='csrf',username='kim@sso')) # OpenID(routes/login.py)
            if body.get('password',[''])[0] in ('secret',) or body.get('password',[''])[0].startswith('PVE:'):
                user=STATE_FLAGS.get('login_as','root@pam') # 다른 계정으로 로그인한 것으로 — /__fake/set?login_as=alice@pve
                if user=='sent': # 보낸 계정 그대로 — 없는 영역이면 실서버처럼 거절한다
                    user=flat['username']
                    if user.rpartition('@')[2] not in ('pam','pve','corp-ldap','corp-ad'): return self.send(None,401)
                return self.send(dict(ticket='PVE:%s:0000::sig'%user,CSRFPreventionToken='csrf',username=user))
            return self.send(None,401)
        m=re.match(r'/nodes/(\w+)/(qemu|lxc)/(\d+)/status/(\w+)',path)
        if m:
            vid=int(m.group(3)); act=m.group(4); g=[x for x in GUESTS if x['vmid']==vid][0]
            # power_refuse=VMID 면 power_refuse_ms 뒤에 요청 자체를 거절한다(작업이 시작되지 않는다)
            if str(vid) in STATE_FLAGS.get('power_refuse','').split(','):
                time.sleep(int(STATE_FLAGS.get('power_refuse_ms','0'))/1000); return self.send_error_json(500,'VM is locked (backup)')
            typ=('qm' if m.group(2)=='qemu' else 'vz')+act; u=upid(m.group(1),typ,str(vid))
            def apply():
                if act in('start','resume'): g['status']='running'; g['qmp']='running'; g['uptime']=5; g['cpu']=0.3; g['mem']=g['maxmem']//3
                elif act in('stop','shutdown'): g['status']='stopped'; g['qmp']='stopped'; g['uptime']=0; g['cpu']=0; g['mem']=0
                elif act=='suspend': g['status']='paused'; g['qmp']='paused'
                for done in ON_POWER: done(vid, act)
            td=dict(upid=u,node=m.group(1),type=typ,id=str(vid),user='root@pam',starttime=int(time.time()),status=None)
            # power_fail=VMID 면 그 게스트의 전원 작업이 실패로 끝난다, power_ms 는 걸리는 시간(기본 1500)
            fail=str(vid) in STATE_FLAGS.get('power_fail','').split(',')
            result='ERROR: VM quit/powerdown failed - got timeout' if fail else 'OK'
            def apply2(a=apply,td=td):
                if not fail: a()
                td['status']=result; td['endtime']=int(time.time())
            PENDING[u]=dict(start=time.time(),done=time.time()+int(STATE_FLAGS.get('power_ms','1500'))/1000,apply=apply2,exit=result)
            TASKS.insert(0,td)
            return self.send(u)
        sys.stderr.write("UNHANDLED POST %s %s\n"%(path, flat)); self.send(None)
    def do_PUT(self):
        p=urllib.parse.urlparse(self.path); path=urllib.parse.unquote(p.path.replace('/api2/json',''))
        ln=int(self.headers.get('Content-Length',0)); flat={k:v[0] for k,v in urllib.parse.parse_qs(self.rfile.read(ln).decode(),keep_blank_values=True).items()}
        if self.ext('PUT', path, flat): return
        sys.stderr.write("UNHANDLED PUT %s %s\n"%(path, flat)); self.send(None)
    def do_DELETE(self):
        p=urllib.parse.urlparse(self.path); path=urllib.parse.unquote(p.path.replace('/api2/json',''))
        if self.ext('DELETE', path): return
        sys.stderr.write("UNHANDLED DELETE %s\n"%path); self.send(None)
if __name__=='__main__':
    port=int(sys.argv[1]) if len(sys.argv)>1 else 8006
    here=os.path.dirname(os.path.abspath(__file__)); sys.path.insert(0, here)
    cert=os.path.join(os.environ.get('TMPDIR','/tmp'),'fakepve-cert')
    c,k=os.path.join(cert,'cert.pem'),os.path.join(cert,'key.pem')
    if not os.path.exists(c): # 따로 만들어 폴더째 옮긴다 — 함께 켜진 서버와 같은 파일에 쓰면 인증서와 키가 어긋난다
        mine=tempfile.mkdtemp(dir=os.path.dirname(cert))
        subprocess.run(['openssl','req','-x509','-newkey','rsa:2048','-nodes','-keyout',os.path.join(mine,'key.pem'),'-out',os.path.join(mine,'cert.pem'),'-days','30','-subj','/CN=pve1.local/O=PVE Cluster Manager CA'],check=True,capture_output=True)
        try: os.rename(mine,cert)
        except OSError: shutil.rmtree(mine) # 다른 서버가 먼저 만들었다
    load_routes()
    srv=ThreadingHTTPServer((os.environ.get('FAKEPVE_BIND','127.0.0.1'),port),H)
    ctx=ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER); ctx.load_cert_chain(c,k); srv.socket=ctx.wrap_socket(srv.socket,server_side=True)
    print('listening',port,flush=True); srv.serve_forever()
