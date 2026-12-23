# 백업·복원·삭제·이전·복제·가져오기 — 실서버처럼 모르는 매개변수를 거절하고, 뺀 매개변수는 서버 기본값으로 동작한다.
# 파일 이름이 앞이라 다른 파일이 모두 올라온 뒤(첫 요청 때) 경로를 맨 앞에 넣는다.
#   bk_prune=keep-last=1     vzdump/defaults 가 알리는 보관 규칙(모든 저장소). 0 이거나 안 넣으면 저장소 설정의 규칙
#   /__fake/storage?node=pve1&storage=pbs-main&type=pbs&content=backup   노드에 저장소를 더한다
#   bk_mailto=admin@example.com   vzdump/defaults 의 받을 주소
#   bk_config_storage=ssd    백업 당시 저장소 이름(안 넣으면 local-lvm) · bk_config_fail=1 백업 안의 설정을 읽지 못한다
#   bk_guest_config_fail=200 그 게스트의 설정을 읽지 못한다
#   bk_hidden_vmid=150       볼 권한이 없는 게스트가 쓰는 번호
#   bk_volume_fail=1         백업 하나의 정보(전체 메모)를 읽지 못한다
#   bk_version=9.3.1         서버 버전 · bk_old_nodes=pve3,pve4 연결 정보를 함께 옮기지 못하는 노드
#   /__fake/migrate?vmid=101&data={JSON}   이전 사전 확인의 답을 덧씌운다 · bk_ha=101 HA 가 관리하는 게스트
#   /__fake/volume?volid=local-lvm:vm-100-disk-9&content=images&vmid=100&size=…   저장소에 볼륨을 더한다
#   bk_guests_fail=1         게스트 목록을 읽지 못한다
#   /__fake/uid?vmid=200&uid=…   게스트의 고유 ID(9.3). uid=fail 이면 읽지 못한다
#   bk_shared_disks=100      그 게스트의 디스크가 모든 노드가 함께 쓰는 저장소에 있다(복제)
import json
import re
import threading

LATE = []
LOCK = threading.Lock()
_ext = STATE.H.ext


def _install_first(self, method, path, body=None):
    with LOCK:
        STATE.ROUTES[:0] = LATE
        LATE.clear()
    return _ext(self, method, path, body)


STATE.H.ext = _install_first


def front(method, pattern):
    def deco(fn):
        LATE.append((method, re.compile(pattern), fn))
        return fn
    return deco


ASKED = threading.local()


def answer(method, m, query, body):
    """다른 파일이 같은 경로에 하는 답 — 조금만 바꿀 때 쓴다. 그 처리기가 다시 이 파일을 부르면(rdp.py) 다음 것에 묻는다."""
    asked = ASKED.__dict__.setdefault('fns', [])
    for name, rx, fn in STATE.ROUTES:
        found = name == method and fn.__globals__ is not globals() and fn not in asked and rx.fullmatch(m.string)
        if found:
            asked.append(fn)
            try:
                return fn(found, query, body)
            finally:
                asked.remove(fn)
    raise STATE.PveError(501, f"Method '{method} {m.string}' not implemented")


def flag(name, default=''):
    return STATE.STATE_FLAGS.get(name, default)


# ---- 저장소 더하기 ----
EXTRA = []
SHARED = ('pbs', 'nfs', 'cifs', 'cephfs', 'rbd')


@front('GET', r'/__fake/storage')
def add_storage(m, query, body):
    if query in EXTRA:
        return True
    EXTRA.append(query)
    STATE.STOR.append(dict(id=f"storage/{query['node']}/{query['storage']}", type='storage', storage=query['storage'], node=query['node'],
                           plugintype=query['type'], content=query['content'], disk=800_000_000_000, maxdisk=2_000_000_000_000,
                           status='available', shared=int(query['type'] in SHARED)))
    return True


@front('GET', r'/nodes/([^/]+)/storage')
def node_storages(m, query, body):
    added = [dict(storage=s['storage'], type=s['type'], content=s['content'], enabled=1, active=1, total=2_000_000_000_000,
                  used=800_000_000_000, avail=1_200_000_000_000) for s in EXTRA if s['node'] == m.group(1)]
    want = query.get('content')
    rows = answer('GET', m, query, body)
    have = {s['storage'] for s in rows}
    rows = rows + [s for s in added if s['storage'] not in have and (not want or want in s['content'].split(','))]
    if query.get('target') in (None, m.group(1)):
        return rows
    there = {s['storage'] for s in STATE.STOR if s['node'] == query['target']}
    return [s for s in rows if s['type'] in SHARED and s['storage'] in there]


@front('GET', r'/cluster/nextid')
def next_id(m, query, body):
    if query.get('vmid') and query['vmid'] == flag('bk_hidden_vmid'):
        raise STATE.PveError(400, 'Parameter verification failed.', {'vmid': f"VM {query['vmid']} already exists"})
    return answer('GET', m, query, body)


VOLUMES = []


@front('GET', r'/__fake/volume')
def add_volume(m, query, body):
    VOLUMES.append({**query, **{k: json.loads(query[k]) for k in ('vmid', 'size', 'ctime', 'protected', 'verification') if k in query}})
    return True


@front('GET', r'/cluster/resources')
def resources(m, query, body):
    if flag('bk_guests_fail') == '1':
        raise STATE.PveError(500, 'unable to open file /etc/pve/.vmlist')
    return answer('GET', m, query, body)


@front('GET', r'/nodes/([^/]+)/storage/([^/]+)/content')
def storage_content(m, query, body):
    rows = answer('GET', m, query, body) + [v for v in VOLUMES if v['volid'].startswith(m.group(2) + ':') and v['content'] == query.get('content')
                                            and query.get('vmid') in (None, str(v.get('vmid')))]
    rows = [_with_edits(r) for r in rows if r['volid'] not in DELETED]
    return [{**r, 'notes': r['notes'].split('\n')[0]} if 'notes' in r else r for r in rows]


# ---- 메모·보호·삭제 — 목록에는 메모의 첫 줄만, 하나를 읽으면 전체 ----
EDITS = {'local:backup/vzdump-qemu-100-2026_11_03-02_00_00.vma.zst': {'notes': 'web-01 주간\n디스크를 바꾸기 전에 만든 백업\n\n12월까지 지우지 말 것'}}
DELETED = set()


def _with_edits(row):
    row = {**row, **EDITS.get(row['volid'], {})}
    return {k: v for k, v in row.items() if k not in ('notes', 'protected') or v} # 없는 메모·보호는 칸도 없다


def _volume(m):
    node, storage, volid = m.groups()
    rows = answer('GET', re.fullmatch(r'.*', f'/nodes/{node}/storage/{storage}/content'), {'content': volid.split(':')[1].split('/')[0]}, {}) + VOLUMES
    row = next((r for r in rows if r['volid'] == volid and volid not in DELETED), None)
    if row is None:
        raise STATE.PveError(500, f"volume_size_info on '{volid}' failed - no format")
    return _with_edits(row)


@front('GET', r'/nodes/([^/]+)/storage/([^/]+)/content/(.+)')
def volume(m, query, body):
    if flag('bk_volume_fail') == '1':
        raise STATE.PveError(500, 'proxmox-backup-client failed: Error: connection refused')
    row = _volume(m)
    return {k: row[k] for k in ('size', 'format', 'notes', 'protected') if k in row}


@front('PUT', r'/nodes/([^/]+)/storage/([^/]+)/content/(.+)')
def edit_volume(m, query, body):
    volid = _volume(m)['volid']
    EDITS[volid] = {**EDITS.get(volid, {}), **{k: v if k == 'notes' else int(v) for k, v in body.items()}}


@front('DELETE', r'/nodes/([^/]+)/storage/([^/]+)/content/(.+)')
def delete_volume(m, query, body):
    if _volume(m).get('protected'):
        raise STATE.PveError(500, f"cannot remove protected volume '{m.group(3).split(':')[1]}' on '{m.group(2)}'")
    DELETED.add(m.group(3))
    return answer('DELETE', m, query, body)


# ---- 지금 백업 ----
def _rules(storage):
    if flag('bk_prune', '0') != '0':
        return flag('bk_prune')
    config = answer('GET', re.fullmatch(r'.*', '/storage/' + storage), {}, {}).get('prune-backups', {})
    return ','.join(f'{k}={v}' for k, v in config.items()) or 'keep-all=1'


@front('GET', r'/nodes/([^/]+)/vzdump/defaults')
def defaults(m, query, body):
    values = answer('GET', m, query, body)
    storage = query.get('storage', values['storage'])
    mail = {'mailto': flag('bk_mailto')} if flag('bk_mailto') else {}
    return {**values, **mail, 'storage': storage, 'remove': 1, 'prune-backups': _rules(storage)}


# ---- 백업 안의 설정 — 게스트 종류에 맞는 모양 ----
@front('GET', r'/nodes/([^/]+)/vzdump/extractconfig')
def backup_config(m, query, body):
    if flag('bk_config_fail') == '1':
        raise STATE.PveError(403, 'Permission check failed (/storage/local, Datastore.AllocateSpace)')
    volume = query['volume']
    storage = flag('bk_config_storage') or 'local-lvm'
    if 'lxc' in volume or '/ct/' in volume:
        return ('#내부 DNS\narch: amd64\ncores: 1\nhostname: dns\nmemory: 512\nmeta: uid=9b3c0f3e-5f0a-4d2b-8a3e-2f6f8d1c7a11\n'
                f'mp0: nas:200/vm-200-disk-1.raw,mp=/mnt/data,backup=1,size=8G\nostype: debian\nrootfs: {storage}:vm-200-disk-0,size=8G\n'
                'swap: 512\nunprivileged: 1\n')
    return ('#name: 설명 안의 줄\nagent: 1\ncores: 4\nmemory: 4096\nmeta: creation-qemu=9.2.0,ctime=1700000000\nname: web-01\n'
            'net0: virtio=BC:24:11:AA:BB:CC,bridge=vmbr0\nostype: l26\n'
            f'scsi0: {storage}:vm-100-disk-0,iothread=1,size=32G\nsockets: 1\n#qmdump#map:scsi0:drive-scsi0:{storage}:raw:\n')


@front('GET', r'/nodes/([^/]+)/(qemu|lxc)/(\d+)/config')
def guest_config(m, query, body):
    if flag('bk_guest_config_fail') == m.group(3):
        raise STATE.PveError(403, f'Permission check failed (/vms/{m.group(3)}, VM.Audit)')
    return answer('GET', m, query, body)


# ---- 가져오기 — 디스크는 {volid, size}, 옮길 수 없는 EFI 디스크는 1 로 온다(설명서와 다르다) ----
@front('GET', r'/nodes/([^/]+)/storage/([^/]+)/import-metadata')
def import_metadata(m, query, body):
    volume = query['volume']
    ova = volume.endswith('.ova')
    disk = f'{volume}/legacy-disk1.vmdk' if ova else volume.replace('.vmx', '.vmdk')
    warnings = [{'type': 'ova-needs-extracting'}] if ova else [
        {'type': 'efi-state-lost', 'key': 'bios', 'value': 'ovmf'}, {'type': 'cdrom-image-ignored', 'key': 'ide0', 'value': 'esxi:tools.iso'},
        {'type': 'guest-is-running'}, {'type': 'tpm-state-lost', 'key': 'tpmstate0', 'value': 'v2.0'}]
    return {
        'type': 'vm', 'source': 'esxi',
        'create-args': {'name': 'esxi-web-01', 'memory': '4096', 'cores': 2, 'ostype': 'l26', 'scsihw': 'virtio-scsi-single', 'boot': 'order=scsi0',
                        **({} if ova else {'bios': 'ovmf', 'ide0': 'none,media=cdrom'})},
        'disks': {'scsi0': {'volid': disk, 'size': 34_359_738_368}, **({} if ova else {'efidisk0': 1})},
        'net': {'net0': {'model': 'vmxnet3', 'macaddr': '00:50:56:AA:BB:CC'}},
        'warnings': warnings,
    }


def _check_import(node, body):
    """실서버처럼 import-from 의 볼륨을 보고, OVA 를 풀 저장소는 디스크 이미지를 담는 파일 저장소여야 한다."""
    for key, value in body.items():
        if 'import-from=' not in value:
            continue
        found = re.fullmatch(r'[\w-]+:0,import-from=(([\w-]+):[^,{}]+)', value)
        if not found:
            raise STATE.PveError(400, 'Parameter verification failed.', {key: 'invalid format - format error'})
        if '.ova/' not in found.group(1):
            continue
        place = body.get('import-working-storage', found.group(2))
        info = next((s for s in node_storages(re.fullmatch(r'/nodes/([^/]+)/storage', f'/nodes/{node}/storage'), {}, {}) if s['storage'] == place), {})
        if 'images' not in info.get('content', '') or info.get('type') not in ('dir', 'nfs', 'cifs'):
            field = 'import-working-storage' if 'import-working-storage' in body else key
            raise STATE.PveError(400, 'Parameter verification failed.',
                                 {field: f"import working storage '{place}' does not support 'images' content type or is not file based."})


@front('GET', r'/__fake/uid')
def fake_uid(m, query, body):
    """게스트의 고유 ID — uid=fail 이면 상태를 읽지 못한다."""
    def status(found, q, b):
        if query['uid'] == 'fail':
            raise STATE.PveError(403, f"Permission check failed (/vms/{query['vmid']}, VM.Audit)")
        guest = next(g for g in STATE.GUESTS if str(g['vmid']) == query['vmid'])
        return {'status': guest['status'], 'qmpstatus': guest.get('qmp', guest['status']), 'uid': query['uid']}
    STATE.ROUTES.insert(0, ('GET', re.compile(rf"/nodes/[^/]+/(qemu|lxc)/{query['vmid']}/status/current"), status))
    return True


RESTORE = {'vmid', 'storage', 'force', 'unique', 'start', 'bwlimit', 'cores', 'memory', 'ha-managed'}
RESTORE_ONLY = {'qemu': {'archive', 'name', 'sockets', 'live-restore'}, 'lxc': {'ostemplate', 'restore', 'hostname', 'unprivileged'}}


@front('POST', r'/nodes/([^/]+)/(qemu|lxc)')
def create(m, query, body):
    kind = m.group(2)
    _check_import(m.group(1), body)
    if 'archive' in body or body.get('restore') == '1':
        unknown = set(body) - RESTORE - RESTORE_ONLY[kind] - ({'allow-identity-mismatch'} if flag('bk_version').startswith('9.3') else set())
        if unknown:
            raise STATE.PveError(400, 'Parameter verification failed.', {k: 'property is not defined in schema' for k in unknown})
        if kind == 'lxc' and body.get('storage', 'local') == 'local':
            raise STATE.PveError(500, "storage 'local' does not support container directories")
    return answer('POST', m, query, body)


VZDUMP = {'vmid', 'storage', 'mode', 'compress', 'remove', 'protected', 'notes-template', 'notification-mode', 'mailto',
          'pbs-change-detection-mode'}


@front('POST', r'/nodes/([^/]+)/vzdump')
def backup(m, query, body):
    unknown = set(body) - VZDUMP
    if unknown:
        raise STATE.PveError(400, 'Parameter verification failed.', {k: 'property is not defined in schema' for k in unknown})
    if body.get('notification-mode') == 'none' and not flag('bk_version').startswith('9.3'):
        raise STATE.PveError(400, 'Parameter verification failed.', {'notification-mode': "value 'none' does not have a value in the enumeration"})
    return answer('POST', m, query, body)


# ---- 복제 ----
@front('GET', r'/nodes/([^/]+)/lxc/(\d+)/snapshot')
def ct_snapshots(m, query, body):
    creating = next(fn for name, rx, fn in STATE.ROUTES if name == 'POST' and rx.fullmatch(m.string))
    return creating.__globals__['SNAPSHOTS'].get(int(m.group(2)), [dict(name='current', description='You are here!')])


def _clone_nodes(guest, snapshot):
    """디스크를 볼 수 있는 노드. 없는 스냅숏이면 거절한다."""
    path = f"/nodes/{guest['node']}/{guest['type']}/{guest['vmid']}/snapshot"
    rows = ct_snapshots(re.fullmatch(r'/nodes/([^/]+)/lxc/(\d+)/snapshot', path), {}, {}) if guest['type'] == 'lxc' else answer('GET', re.fullmatch('.*', path), {}, {})
    if snapshot and snapshot not in {s['name'] for s in rows} - {'current'}:
        raise STATE.PveError(500, f"snapshot '{snapshot}' does not exist")
    return _node_names() if flag('bk_shared_disks') == str(guest['vmid']) else [guest['node']]


@front('GET', r'/nodes/([^/]+)/(qemu|lxc)/(\d+)/feature')
def feature(m, query, body):
    guest, _ = _config(m.group(3))
    nodes = _clone_nodes(guest, query.get('snapname'))
    if guest['type'] == 'lxc':  # CT 는 저장소를 보지 않는다. 9.3 전에는 노드도 알리지 않는다
        return {'hasFeature': 1, **({'nodes': _node_names()} if flag('bk_version').startswith('9.3') else {})}
    return {'hasFeature': 1, 'nodes': nodes}


CLONE = {'newid', 'full', 'target', 'storage', 'snapname', 'pool', 'description', 'bwlimit'}


@front('POST', r'/nodes/([^/]+)/(qemu|lxc)/(\d+)/clone')
def clone(m, query, body):
    node, kind, vmid = m.groups()
    unknown = set(body) - CLONE - ({'name', 'format'} if kind == 'qemu' else {'hostname'})
    if unknown:
        raise STATE.PveError(400, 'Parameter verification failed.', {k: 'property is not defined in schema' for k in unknown})
    guest, _ = _config(vmid)
    full = body.get('full') == '1'
    nodes = _clone_nodes(guest, body.get('snapname'))
    for key in ('storage', 'format'):
        if key in body and not full:
            raise STATE.PveError(500, f"parameter '{key}' not allowed for linked clones")
    target, storage = body.get('target', node), body.get('storage')
    if target != node:
        together = node_storages(re.fullmatch(r'/nodes/([^/]+)/storage', f'/nodes/{node}/storage'), {'target': target}, {})
        if storage and storage not in {s['storage'] for s in together}:
            raise STATE.PveError(500, f"can't clone to non-shared storage '{storage}'")
        if target not in nodes and not (kind == 'lxc' and storage):
            name = 'VM' if kind == 'qemu' else 'CT'
            raise STATE.PveError(500, f"can't clone {name} to node '{target}' ({name} uses local storage)")
    if kind == 'lxc' and guest['status'] == 'running' and full and 'snapname' not in body:
        raise STATE.PveError(500, 'Full clone of a running container is only possible from a snapshot')
    return answer('POST', m, query, body)


# ---- 이전 — 사전 확인의 이름이 VM 은 밑줄, CT 는 하이픈이다 ----
@front('GET', r'/version')
def version(m, query, body):
    return {**answer('GET', m, query, body), **({'version': flag('bk_version')} if flag('bk_version') else {})}


def _config(vmid):
    guest = next(g for g in STATE.GUESTS if str(g['vmid']) == str(vmid))
    path = f"/nodes/{guest['node']}/{guest['type']}/{vmid}/config"
    return guest, answer('GET', re.fullmatch(r'/nodes/([^/]+)/(qemu|lxc)/(\d+)/config', path), {}, {})


CHECKS = {}  # vmid → /__fake/migrate 가 덧씌우는 답


@front('GET', r'/__fake/migrate')
def fake_migrate(m, query, body):
    CHECKS.setdefault(query['vmid'], {}).update(json.loads(query['data']))
    return True


def _migration_check(vmid):
    guest, config = _config(vmid)
    others = [n for n in _node_names() if n != guest['node']]
    if guest['type'] == 'lxc':
        check = {'running': int(guest['status'] == 'running'), 'not-allowed-nodes': {n: {} for n in others}}
    else:
        disks = [{'volid': v.split(',')[0], 'size': 34_359_738_368, 'cdrom': int('media=cdrom' in v), 'is_unused': int(k.startswith('unused'))}
                 for k, v in config.items() if re.fullmatch(r'(scsi|virtio|sata|ide|unused|efidisk|tpmstate)\d+', k) and ':' in v]
        check = {'running': int(guest['status'] == 'running'), 'not_allowed_nodes': {n: {} for n in others},
                 'local_disks': [d for d in disks if not d['volid'].startswith('nas:')], 'local_resources': [], 'mapped-resources': [],
                 'mapped-resource-info': {}, 'has-dbus-vmstate': 1}
    check.update(CHECKS.get(str(vmid), {}))
    name = 'not-allowed-nodes' if guest['type'] == 'lxc' else 'not_allowed_nodes'
    check[name.replace('not', '', 1).lstrip('-_')] = [n for n in others if not check[name].get(n)]
    return check


def _node_names():
    return [n['node'] for n in answer('GET', re.fullmatch('/nodes', '/nodes'), {}, {})]


@front('GET', r'/nodes/([^/]+)/(qemu|lxc)/(\d+)/migrate')
def migrate_check(m, query, body):
    return _migration_check(m.group(3))


@front('GET', r'/nodes/([^/]+)/capabilities/qemu/migration')
def migration_capabilities(m, query, body):
    if m.group(1) in flag('bk_old_nodes').split(','):
        raise STATE.PveError(501, f"Method 'GET {m.string}' not implemented")
    return {'has-dbus-vmstate': 1}


MIGRATE = {'qemu': {'target', 'online', 'force', 'with-local-disks', 'targetstorage', 'with-conntrack-state', 'bwlimit', 'migration_type',
                    'migration_network'},
           'lxc': {'target', 'online', 'restart', 'target-storage', 'timeout', 'bwlimit'}}


@front('POST', r'/nodes/([^/]+)/(qemu|lxc)/(\d+)/migrate')
def migrate(m, query, body):
    node, kind, vmid = m.groups()
    known = MIGRATE[kind] | ({'skip-config-check'} if flag('bk_version', '9.0').startswith('9.3') else set())
    if set(body) - known:
        raise STATE.PveError(400, 'Parameter verification failed.', {k: 'property is not defined in schema' for k in set(body) - known})
    check = _migration_check(vmid)
    if check['running'] and body.get('online' if kind == 'qemu' else 'restart') != '1':
        raise STATE.PveError(500, "can't migrate running VM without --online" if kind == 'qemu' else "can't migrate running container without --online or --restart")
    missing = check.get('not_allowed_nodes', {}).get(body['target'], {}).get('unavailable_storages')
    if missing and 'targetstorage' not in body:
        raise STATE.PveError(500, f"storage '{missing[0]}' is not available on node '{body['target']}'")
    if flag('bk_ha') == vmid:  # HA 가 관리하면 부탁만 하고 끝난다
        guests = next(fn for name, rx, fn in STATE.ROUTES if name == 'POST' and fn is not migrate and rx.fullmatch(m.string)).__globals__
        return guests['start_task'](node, 'hamigrate', vmid)
    return answer('POST', m, query, body)
