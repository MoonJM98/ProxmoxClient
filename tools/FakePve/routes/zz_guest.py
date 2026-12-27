# 게스트 관리(만들기·복원·삭제·백업·복제·이전) — 실서버처럼 번호를 검사하고, 끝나면 게스트 목록까지 바꾼다.
# 파일 이름이 맨 뒤라 front() 로 넣은 경로가 다른 파일보다 먼저 답한다.
#   /__fake/requests?clear=1   받은 쓰기 요청(메서드·경로·보낸 값). 되돌릴 수 없는 작업의 내용을 검사한다
#   guest_task_ms              이 파일의 작업이 걸리는 시간(ms, 기본 600)
#   guest_task_fail=유형       그 유형(qmrestore 등)의 작업을 실패로 끝낸다
#   guest_task_warn=유형       그 유형의 작업을 경고 하나와 함께 끝낸다(할 일은 한다)
#   guest_storage_down=이름    그 저장소의 파일 목록을 읽을 수 없다
#   guest_content_ms=1500     저장소의 파일 목록이 늦게 온다
#   guest_pools_down=1        풀 목록을 읽을 수 없다
#   guest_snapshots_ms=3000   VM 의 스냅숏 목록이 늦게 온다. guest_nextid_ms=1500 이면 다음 빈 번호가 늦게 온다
#   fw_datacenter=0           데이터센터 방화벽이 꺼진 상태로 답한다
#   tag_ordering=alphabetical  태그의 순서를 정한 데이터센터(config 면 적은 순서대로)
#   guest_no_files=1          ISO·CT 템플릿이 아직 없는 노드(여기서 받은 파일만 보인다)
#   /__fake/config?vmid=100&키=값   게스트 설정을 서버 쪽에서 바꾼다(다른 사람이 고친 것처럼)
#   /__fake/node?node=pve2&키=값    노드 목록(GET /nodes)의 값을 바꾼다. 없는 이름이면 노드를 더한다
import time
import urllib.parse

NOW = int(time.time())
REQUESTS = []

_ext = STATE.H.ext


def _record(self, method, path, body=None):
    if method != 'GET':
        query = urllib.parse.parse_qs(urllib.parse.urlparse(self.path).query, keep_blank_values=True)
        REQUESTS.append({'method': method, 'path': path, **{k: v[0] for k, v in query.items()}, **(body or {})})
    return _ext(self, method, path, body)


STATE.H.ext = _record


@front('GET', r'/__fake/requests')
def requests(m, query, body):
    rows = list(REQUESTS)
    if query.get('clear'):
        REQUESTS.clear()
    return rows


def _guest(vmid):
    return next((g for g in STATE.GUESTS if g['vmid'] == int(vmid)), None)


def start_task(node, kind, vmid, apply=lambda: None):
    upid = STATE.upid(node, kind, str(vmid))
    row = dict(upid=upid, node=node, type=kind, id=str(vmid), user='root@pam', starttime=int(time.time()), status=None)
    failed = STATE.STATE_FLAGS.get('guest_task_fail') == kind
    warned = STATE.STATE_FLAGS.get('guest_task_warn') == kind
    result = 'ERROR: unexpected status' if failed else 'WARNINGS: 1' if warned else 'OK'

    def finish():
        if not failed:
            apply()
        row.update(status=result, endtime=int(time.time()))

    seconds = int(STATE.STATE_FLAGS.get('guest_task_ms', '600')) / 1000
    STATE.PENDING[upid] = dict(start=time.time(), done=time.time() + seconds, apply=finish, exit=result)
    STATE.TASKS.insert(0, row)
    return upid


def _add_guest(node, kind, vmid, name, running):
    STATE.GUESTS.append(dict(id=f'{kind}/{vmid}', type=kind, vmid=vmid, name=name, node=node,
                             status='running' if running else 'stopped', cpu=0, maxcpu=2, mem=0, maxmem=2_147_483_648,
                             disk=0, maxdisk=34_359_738_368, netin=0, netout=0, uptime=5 if running else 0, template=0))


@front('GET', r'/cluster/nextid')
def next_id(m, query, body):
    if 'vmid' in query:
        if _guest(query['vmid']):
            raise STATE.PveError(400, 'Parameter verification failed.')
        return int(query['vmid'])
    time.sleep(int(STATE.STATE_FLAGS.get('guest_nextid_ms', '0')) / 1000)
    vmid = 105
    while _guest(vmid):
        vmid += 1
    return vmid


@front('GET', r'/pools')
def pools(m, query, body):
    if STATE.STATE_FLAGS.get('guest_pools_down') == '1':
        raise STATE.PveError(500, 'cluster not ready - no quorum?')
    return answer('GET', m.string, query, body)


@front('GET', r'/nodes/[^/]+/qemu/\d+/snapshot')
def snapshots(m, query, body):
    time.sleep(int(STATE.STATE_FLAGS.get('guest_snapshots_ms', '0')) / 1000)
    return answer('GET', m.string, query, body)


@front('POST', r'/nodes/([^/]+)/(qemu|lxc)')
def create_guest(m, query, body):
    node, kind = m.groups()
    vmid = int(body['vmid'])
    restore = 'archive' in body or body.get('restore') == '1'
    existing = _guest(vmid)
    if existing:
        if body.get('force') != '1':
            raise STATE.PveError(500, f"unable to create VM {vmid} - VM {vmid} already exists on node '{existing['node']}'")
        if existing['node'] != node:
            raise STATE.PveError(500, f'unable to restore VM {vmid} - VM {vmid} not on this node')
        if existing['status'] != 'stopped':
            raise STATE.PveError(500, f'unable to restore VM {vmid} - vm is running')
    prefix = 'qm' if kind == 'qemu' else 'vz'
    name = body.get('name') or body.get('hostname') or f'restored-{vmid}'

    def apply():
        if not existing:
            _add_guest(node, kind, vmid, name, body.get('start') == '1')
        elif body.get('start') == '1':
            existing.update(status='running', uptime=5)

    return start_task(node, prefix + ('restore' if restore else 'create'), vmid, apply)


@front('DELETE', r'/nodes/([^/]+)/(qemu|lxc)/(\d+)')
def destroy_guest(m, query, body):
    node, kind, vmid = m.groups()
    guest = _guest(vmid)
    if guest['status'] != 'stopped':
        raise STATE.PveError(500, f'VM {vmid} is running - destroy failed')
    return start_task(node, ('qm' if kind == 'qemu' else 'vz') + 'destroy', vmid, lambda: STATE.GUESTS.remove(guest))


# ---- 백업 목록: storage.py 의 목록에 지워진 게스트(150 old-mail)의 백업을 더하고, vmid 로 거른다 ----
shared('GET', '/nodes/pve1/storage/local/content', 'CONTENT')[('iscsi', 'images')] = [
    dict(volid=f'iscsi:0.0.{lun}.scsi-36001405a7b3c4d5e6f7081920a1b2c3d', content='images', format='raw', size=lun * 200 * 2**30)
    for lun in (1, 2)]
DELETED_BACKUP = dict(volid='local:backup/vzdump-qemu-150-2026_10_12-02_00_00.vma.zst', content='backup', vmid=150,
                      format='vma.zst', size=5_120_000_000, ctime=NOW - 40 * 86400, protected=0, notes='old-mail 지우기 전')


MADE_BACKUPS = []


@front('GET', r'/nodes/([^/]+)/storage/([^/]+)/content')
def content(m, query, body):
    storage = m.group(2)
    time.sleep(int(STATE.STATE_FLAGS.get('guest_content_ms', '0')) / 1000)
    if STATE.STATE_FLAGS.get('guest_storage_down') == storage:
        raise STATE.PveError(500, f"storage '{storage}' is not online")
    rows = answer('GET', m.string, query, body)
    if query.get('content') in ('iso', 'vztmpl'):
        rows = [] if STATE.STATE_FLAGS.get('guest_no_files') == '1' else rows
        rows += [f for f in GOT_FILES if f['volid'].startswith(f"{storage}:{query['content']}/")]
    if query.get('content') == 'backup':
        rows += [b for b in [DELETED_BACKUP, *MADE_BACKUPS] if b['volid'].startswith(storage + ':')]
    return [r for r in rows if 'vmid' not in query or str(r.get('vmid')) == query['vmid']]


# ---- ISO·CT 템플릿 받기: 끝나면 그 저장소의 파일 목록에 나타난다 ----
GOT_FILES = []


def _get_file(node, storage, kind, name):
    volid = f'{storage}:{kind}/{name}'
    return start_task(node, 'download', name, lambda: GOT_FILES.append(
        dict(volid=volid, content=kind, format=name.rsplit('.', 1)[-1], size=700_000_000, ctime=int(time.time()))))


@front('POST', r'/nodes/([^/]+)/storage/([^/]+)/download-url')
def download_url(m, query, body):
    return _get_file(m.group(1), m.group(2), body['content'], body['filename'])


@front('POST', r'/nodes/([^/]+)/aplinfo')
def download_template(m, query, body):
    return _get_file(m.group(1), body['storage'], 'vztmpl', body['template'])


# ---- 노드·저장소 목록: 실서버처럼 메모리 사용량·남은 공간도 준다 ----
STORAGE_STATUS = shared('GET', '/nodes/pve1/storage/local/status', 'STATUS')


@front('GET', r'/nodes/([^/]+)/storage')
def node_storages(m, query, body):
    return [{**{k: v for k, v in STORAGE_STATUS.get(s['storage'], {}).items() if k in ('total', 'used', 'avail')}, **s}
            for s in answer('GET', m.string, query, body)]


NODE_VALUES = {}  # /__fake/node 로 바꾼 값


@front('GET', r'/nodes')
def nodes(m, query, body):
    status = {n['node']: n for n in STATE.NODES}
    rows = {n['node']: {**status.get(n['node'], {}), **n} for n in answer('GET', m.string, query, body)}
    for name, values in NODE_VALUES.items():
        rows[name] = {**rows.get(name, {}), **values}
    return list(rows.values())


@front('GET', r'/__fake/node')
def fake_node(m, query, body):
    NODE_VALUES.setdefault(query['node'], {}).update({k: int(v) if v.isdigit() else v for k, v in query.items()})
    return True


# ---- 백업·복제·이전: 끝나면 백업 목록·게스트 목록이 바뀐다 ----
@front('POST', r'/nodes/([^/]+)/vzdump')
def backup_now(m, query, body):
    answer('POST', m.string, query, body)
    vmid = body.get('vmid', '')

    def apply():
        name = time.strftime(f'vzdump-qemu-{vmid}-%Y_%m_%d-%H_%M_%S.vma.zst')
        MADE_BACKUPS.append(dict(volid=f"{body['storage']}:backup/{name}", content='backup', vmid=vmid, format='vma.zst',
                                 size=3_500_000_000, ctime=int(time.time()), protected=0, notes=''))

    return start_task(m.group(1), 'vzdump', vmid, apply)


@front('POST', r'/nodes/([^/]+)/(qemu|lxc)/(\d+)/clone')
def clone(m, query, body):
    answer('POST', m.string, query, body)
    node, kind, vmid = m.groups()
    new = int(body['newid'])
    if _guest(new):
        raise STATE.PveError(500, f'unable to create VM {new}: config file already exists')
    name = body.get('name') or body.get('hostname') or 'Copy-of-' + _guest(vmid)['name']
    return start_task(node, ('qm' if kind == 'qemu' else 'vz') + 'clone', vmid,
                      lambda: _add_guest(body.get('target', node), kind, new, name, False))


@front('POST', r'/nodes/([^/]+)/(qemu|lxc)/(\d+)/template')
def to_template(m, query, body):
    """VM 은 작업으로 바꾸고, CT 는 바로 바꾼 뒤 아무것도 돌려주지 않는다."""
    node, kind, vmid = m.groups()

    def apply():
        _guest(vmid)['template'] = 1
    return start_task(node, 'qmtemplate', vmid, apply) if kind == 'qemu' else apply()


@front('POST', r'/nodes/([^/]+)/(qemu|lxc)/(\d+)/migrate')
def migrate(m, query, body):
    node, kind, vmid = m.groups()
    return start_task(node, 'qmigrate' if kind == 'qemu' else 'vzmigrate', vmid,
                      lambda: _guest(vmid).update(node=body['target']))


# ---- 스냅숏: 만들기·되돌리기·삭제가 이어진 순서를 바꾼다. "current" 의 부모가 지금 상태가 이어진 스냅숏이다 ----
SNAPSHOTS = shared('POST', '/nodes/pve1/qemu/100/snapshot', '_SNAPSHOTS')
SNAPSHOTS[102] = [dict(name='snap-orphan', description='부모 스냅숏이 목록에 없음', snaptime=NOW - 86400, parent='gone'),
                  dict(name='current', description='You are here!', parent='snap-orphan')]


@front('POST', r'/nodes/([^/]+)/(qemu|lxc)/(\d+)/snapshot')
def create_snapshot(m, query, body):
    answer('POST', m.string, query, body)
    node, kind, vmid = m.groups()
    rows = SNAPSHOTS.setdefault(int(vmid), [dict(name='current', description='You are here!')])

    def apply():
        now = next(s for s in rows if s['name'] == 'current')
        rows.insert(0, dict(name=body['snapname'], description=body.get('description', ''), snaptime=int(time.time()),
                            vmstate=int(body.get('vmstate', '0')), parent=now.get('parent')))
        now['parent'] = body['snapname']

    return start_task(node, 'qmsnapshot' if kind == 'qemu' else 'vzsnapshot', vmid, apply)


@front('POST', r'/nodes/([^/]+)/qemu/(\d+)/snapshot/([^/]+)/rollback')
def rollback_snapshot(m, query, body):
    node, vmid, name = m.groups()
    return start_task(node, 'qmrollback', vmid,
                      lambda: next(s for s in SNAPSHOTS[int(vmid)] if s['name'] == 'current').update(parent=name))


@front('DELETE', r'/nodes/([^/]+)/qemu/(\d+)/snapshot/([^/]+)')
def delete_snapshot(m, query, body):
    node, vmid, name = m.groups()
    rows = SNAPSHOTS[int(vmid)]

    def apply():
        gone = next(s for s in rows if s['name'] == name)
        rows.remove(gone)
        for snapshot in rows:
            if snapshot.get('parent') == name:
                snapshot['parent'] = gone['parent']

    return start_task(node, 'qmdelsnapshot', vmid, apply)


# ---- 설정: 켜진 게스트의 CPU·메모리·네트워크 변경은 재부팅할 때까지 대기한다 ----
CONFIGS = {vmid: tuple(shared('GET', '/nodes/pve1/qemu/100/pending', f'{kind}_{name}') for name in ('CONFIG', 'PENDING')) for vmid, kind in ((100, 'VM'), (200, 'CT'))}
CONFIGS[100][0]['tags'] = 'web;prod'
WAITS_FOR_REBOOT = ('cores', 'sockets', 'cpulimit', 'memory', 'balloon', 'net0', 'vga')
NOT_BLANK = ('cores', 'sockets', 'cpulimit', 'memory', 'balloon', 'swap', 'onboot')  # 비우려면 delete 로 보내야 한다


@front('PUT', r'/nodes/([^/]+)/(qemu|lxc)/(\d+)/config')
def set_config(m, query, body):
    blank = {key: "type check failed - got ''" for key in NOT_BLANK if body.get(key) == ''}
    if blank:
        raise STATE.PveError(400, 'Parameter verification failed.', blank)
    answer('PUT', m.string, query, body)
    vmid = int(m.group(3))
    if vmid not in CONFIGS:
        return None
    config, pending = CONFIGS[vmid]
    for key in body.pop('revert', '').split(','):
        pending.pop(key, None)
    for key in body.pop('delete', '').split(','):
        config.pop(key, None)
    body.pop('digest', None)
    if 'cipassword' in body:
        body['cipassword'] = '*' * 10  # 서버는 비밀번호를 가려서 돌려준다
    waits = _guest(vmid)['status'] == 'running'
    for key, value in body.items():
        (pending if waits and key in WAITS_FOR_REBOOT else config)[key] = value
    _guest(vmid)['tags'] = config.get('tags', '')
    return None


def apply_pending(vmid, action):
    if action == 'reboot' and vmid in CONFIGS:
        config, pending = CONFIGS[vmid]
        for key, value in pending.items():
            if value is None:
                config.pop(key, None)
            else:
                config[key] = value
        pending.clear()


STATE.ON_POWER.append(apply_pending)


@front('GET', r'/__fake/config')
def fake_config(m, query, body):
    CONFIGS[int(query.pop('vmid'))][0].update(query)
    return True


# ---- 태그: 붙일 수 있는 태그(등록·허용 목록 + 게스트가 쓰는 것)와 데이터센터가 정한 색 ----
@front('GET', r'/cluster/options')
def cluster_options(m, query, body):
    options = answer('GET', m.string, query, body)
    used = {tag for g in STATE.GUESTS for tag in g.get('tags', '').split(';') if tag}
    listed = options.get('user-tag-access', {}).get('user-allow-list', '')
    allowed = used | set(options.get('registered-tags', [])) | set(filter(None, listed.split(';')))
    style = dict(options.get('tag-style') or {'color-map': 'prod:6A1B9A:FFFFFF;dev:FFEB3B'})
    if 'tag_ordering' in STATE.STATE_FLAGS:
        style['ordering'] = STATE.STATE_FLAGS['tag_ordering']
    return {**options, 'allowed-tags': sorted(allowed), 'tag-style': style}


@front('GET', r'/cluster/firewall/options')
def cluster_firewall(m, query, body):
    return {**answer('GET', m.string, query, body), 'enable': int(STATE.STATE_FLAGS.get('fw_datacenter', '1'))}
