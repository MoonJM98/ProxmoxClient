# 파일 복원·복제 작업·CT 템플릿·PBS 암호화 키·API 토큰·권한 화면의 검사용 응답. 파일 이름이 맨 뒤라 다른 파일보다 먼저 답한다.
# /__fake/set?이름=값
#   restore_busy=2       백업 속 목록을 이만큼 503 으로 답한다(복원용 가상 머신이 뜨는 중). 답할 때마다 하나씩 준다
#   restore_ms=50        받기에서 64 KiB 마다 쉬는 시간
#   restore_fail=1       받기를 거절한다 · cut 이면 오류 없이 보내다 만다(파일은 절반, zip 은 앞부분, tar.zst 는 빈 묶음)
#   one_node=1           노드가 하나뿐인 서버
#   all_tokens=1         여러 사용자의 API 토큰 — 만료된 것과 곧 만료될 것이 섞여 있다
import base64
import json
import time
import urllib.parse


def flag(name, default=''):
    return STATE.STATE_FLAGS.get(name, default)


# ---- 백업 속 파일: 가상 머신은 디스크·파티션을 거쳐, CT 는 보관 파일 하나를 거쳐 들어간다 ----
@front('GET', r'/nodes/([^/]+)/storage/([^/]+)/file-restore/list')
def restore_list(m, query, body):
    if int(flag('restore_busy', '0')) > 0:
        STATE.STATE_FLAGS['restore_busy'] = str(int(flag('restore_busy')) - 1)
        raise STATE.PveError(503, 'VM is starting up, please try again later\n')
    levels = ['drive-scsi0.img.fidx', 'part', '1'] if '/vm/' in query['volume'] else ['root.pxar.didx']
    path = '/' if query['filepath'] == '/' else base64.b64decode(query['filepath']).decode()
    inside = [part for part in path.split('/') if part]
    if len(inside) < len(levels):
        name = levels[len(inside)]
        return [dict(text=name, filepath=encode(path, name), type='v', leaf=0, **({} if inside else dict(size=34_359_738_368)))]
    folder = '/' + '/'.join(inside[len(levels):])
    rows = answer('GET', m.string, {**query, 'filepath': base64.b64encode(folder.encode()).decode() if folder != '/' else folder}, body)
    return [{**{k: v for k, v in row.items() if v or k != 'size'}, 'filepath': encode(path, row['text'].rstrip('/'))} for row in rows]


def encode(folder, name):
    return base64.b64encode(f"{folder.rstrip('/')}/{name}".encode()).decode()


_get = STATE.H.do_GET


def _download(self):
    url = urllib.parse.urlparse(self.path)
    if not url.path.endswith('/file-restore/download'):
        return _get(self)
    if flag('restore_fail') == '1':
        return self.send_error_json(500, 'proxmox-file-restore failed: Error: error opening file\n')
    query = {k: v[0] for k, v in urllib.parse.parse_qs(url.query).items()}
    is_file = base64.b64decode(query['filepath']).decode().endswith(('hosts', 'hostname', 'resolv.conf'))
    self.send_response(200)
    self.send_header('Content-Type', 'application/octet-stream')
    self.end_headers()
    cut, tar = flag('restore_fail') == 'cut', query.get('tar') == '1'
    if is_file:
        return self.wfile.write(b'127.0.0.1 localhost\n' * (6 if cut else 12))
    if cut:
        return self.wfile.write(bytes.fromhex('28b52ffd0000010000') if tar else b'PK\x03\x04' + bytes(4092))
    for _ in range(48):
        self.wfile.write(bytes(65536))
        time.sleep(int(flag('restore_ms', '0')) / 1000)
    if not tar:
        self.wfile.write(b'PK\x05\x06' + bytes(18))


STATE.H.do_GET = _download


@front('GET', r'/nodes')
def nodes(m, query, body):
    rows = answer('GET', m.string, query, body)
    return rows[:1] if flag('one_node') == '1' else rows


# ---- CT 템플릿: 실서버 목록처럼 세 분류와 다른 CPU 용까지 ----
_TEMPLATES = [
    ('system', 'alpine-3.22-default', '20250617', 'amd64', 'xz', 'LXC default image for alpine 3.22 (20250617)'),
    ('system', 'debian-12-standard', '12.12-1', 'amd64', 'zst', 'Debian 12 Bookworm (standard)'),
    ('system', 'debian-13-standard', '13.1-2', 'amd64', 'zst', 'Debian 13 Trixie (standard)'),
    ('system', 'debian-13-standard', '13.1-2', 'arm64', 'zst', 'Debian 13 Trixie (standard)'),
    ('turnkeylinux', 'debian-12-turnkey-nextcloud', '18.1-1', 'amd64', 'gz', 'TurnKey Nextcloud'),
    ('turnkeylinux', 'debian-12-turnkey-wordpress', '18.2-1', 'amd64', 'gz', 'TurnKey WordPress'),
    ('mail', 'proxmox-mail-gateway-8.2-standard', '8.2-1', 'amd64', 'zst', 'Proxmox Mail Gateway 8.2'),
]


@front('GET', r'/nodes/([^/]+)/aplinfo')
def templates(m, query, body):
    listed = [dict(row, package=row['template'].split('_')[0], architecture='amd64') for row in answer('GET', m.string, query, body)
              if row['section'] == 'system']
    return listed + [dict(section=section, package=package, version=version, architecture=arch, headline=headline, type='lxc', os='linux',
                          template=f'{package}_{version}_{arch}.tar.{kind}') for section, package, version, arch, kind, headline in _TEMPLATES]


# ---- API 토큰: all_tokens=1 이면 만료된 것·곧 만료될 것이 섞인 여러 사용자의 토큰(만들고 고치고 지운 것을 기억한다) ----
def _all_tokens():
    if 'tokens' not in _tokens:
        now = int(time.time())
        _tokens['tokens'] = {
            'root@pam': [dict(tokenid='terraform', privsep=0, expire=now + 9 * 86400, comment='배포 서버'),
                         dict(tokenid='backup-old', privsep=1, expire=now - 10 * 86400, comment='옛 백업 스크립트')],
            'alice@pve': [dict(tokenid='monitor', privsep=1, expire=now + 200 * 86400, comment='감시'), dict(tokenid='ci', privsep=1, expire=0)],
            'bob@pve': [dict(tokenid='report', privsep=1)]}
    return _tokens['tokens']


_tokens = {}


@front('GET', r'/access/users')
def users_with_tokens(m, query, body):
    rows = answer('GET', m.string, query, body)
    if STATE.STATE_FLAGS.get('all_tokens') != '1' or query.get('full') != '1':
        return rows
    # 사용자의 만료·설명은 토큰 것이 아니다
    return [dict(r, expire=int(time.time()) + 86400, comment='사용자 설명', tokens=_all_tokens().get(r['userid'], [])) for r in rows]


def _change_token(method):
    @front(method, r'/access/users/([^/]+)/token/([^/]+)')
    def change(m, query, body):
        tokens = _all_tokens().setdefault(m[1], [])
        old = next((t for t in tokens if t['tokenid'] == m[2]), None)
        if method == 'DELETE':
            return tokens.remove(old) if old else None
        if old is None:
            tokens.append(old := dict(tokenid=m[2]))
        old.update({k: v for k, v in body.items() if k in ('expire', 'comment', 'privsep')})
        return answer(method, m.string, query, body)


for _method in ('POST', 'PUT', 'DELETE'):
    _change_token(_method)


# ---- PBS 저장소의 암호화 키: 키는 만든 답에서 한 번만 주고, 설정에는 지문만 남긴다 ----
_PBS = shared('GET', '/storage/local', 'CONFIG')


def _key_change(method, path):
    @front(method, path)
    def change(m, query, body):
        key = body.get('encryption-key')
        if not key:
            return answer(method, m.string, query, body)
        if key == 'autogen':
            print_ = ':'.join(f'{(len(_made) * 16 + i * 7) % 256:02x}' for i in range(32))
            _made.append(print_)
            key = json.dumps(dict(kdf=None, created='2026-11-05T01:02:03Z', modified='2026-11-05T01:02:03Z',
                                  data=base64.b64encode(f'made-key-{len(_made)}'.encode() * 6).decode(), fingerprint=print_))
        done = answer(method, m.string, query, {k: v for k, v in body.items() if k != 'encryption-key'})
        _PBS[done['storage']]['encryption-key'] = json.loads(key).get('fingerprint') or 1
        return {**done, 'config': {'encryption-key': key}}


_made = []
_key_change('POST', r'/storage')
_key_change('PUT', r'/storage/([^/]+)')


# ---- 게스트의 IP 집합에 든 주소 ----
@front('GET', r'/nodes/[^/]+/qemu/100/firewall/ipset/([^/]+)')
def guest_ipset_entries(m, query, body):
    return answer('GET', '/cluster/firewall/ipset/' + m[1], query, body)
