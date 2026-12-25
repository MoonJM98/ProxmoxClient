# 노드 관리 — 쓰기까지 실서버처럼 받아 두는 네트워크 설정(node.py 의 예시 응답보다 먼저 답한다).
#   net_apply_fail=1   네트워크 [적용] 작업을 실패로 끝낸다
#   net_simple=1       본드·VLAN 이 없는 노드
#   net_pending=pve2   그 노드에 고쳐 두고 적용하지 않은 네트워크 설정이 있다
#   digest=stale       다른 사람이 그사이 바꾼 것처럼, digest 를 함께 보낸 쓰기를 거절한다
#   hosts_error=1      hosts 파일을 읽지 못한다
#   acme_staging=1     ACME 계정이 둘이다
#   no_subscription=1  구독이 없다
#   report_fail=1      시스템 보고서를 만들지 못한다
import copy
import difflib
import hashlib
import json
import re
import time


def flag(key):
    return STATE.STATE_FLAGS.get(key) == '1'


def start_task(node, kind, worker_id, apply=lambda: None, error=None, ms=600):
    """작업 하나 — 끝나면 apply 를 부르고, error 를 주면 그 글로 실패한다."""
    upid = STATE.upid(node, kind, worker_id)
    row = dict(upid=upid, node=node, type=kind, id=worker_id, user='root@pam', starttime=int(time.time()), status=None)

    def finish():
        if not error:
            apply()
        row.update(status=error or 'OK', endtime=int(time.time()))

    STATE.PENDING[upid] = dict(start=time.time(), done=time.time() + ms / 1000, apply=finish, exit=error or 'OK')
    STATE.TASKS.insert(0, row)
    return upid


def refuse_unknown(body, known):
    unknown = {k: 'property is not defined in schema and the schema does not allow additional properties'
               for k in body if k not in known}
    if unknown:
        raise STATE.PveError(400, 'Parameter verification failed.', unknown)


# ---- 네트워크: 고친 것은 [적용]할 때까지 interfaces.new 에만 있고, 목록은 고친 값과 차이(changes)를 함께 준다 ----
def _static(cidr, gateway=None):
    address, netmask = cidr.split('/')
    return dict(method='static', method6='manual', families=['inet'], cidr=cidr, address=address, netmask=netmask,
                **({'gateway': gateway} if gateway else {}))


_MANUAL = dict(method='manual', method6='manual', families=['inet'])
_INTERFACES = {
    'eno1': dict(type='eth', active=1, exists=1, priority=3, **_MANUAL),
    'eno2': dict(type='eth', active=1, exists=1, priority=4, **_MANUAL),
    'eno3': dict(type='eth', active=1, exists=1, priority=5, **_MANUAL),
    'eno4': dict(type='eth', exists=1, priority=6, **_MANUAL),
    'bond0': dict(type='bond', active=1, autostart=1, priority=7, slaves='eno2 eno3', bond_mode='802.3ad',
                  bond_miimon='100', bond_xmit_hash_policy='layer3+4', **_MANUAL),
    'vmbr0': dict(type='bridge', active=1, autostart=1, priority=8, bridge_ports='eno1', bridge_stp='off',
                  bridge_fd='0', comments='관리망\n', cidr6='fd00:10::11/64', address6='fd00:10::11', netmask6='64',
                  gateway6='fd00:10::1', **(_static('192.168.10.11/24', '192.168.10.1') | dict(method6='static', families=['inet', 'inet6']))),
    'vmbr1': dict(type='bridge', autostart=1, priority=9, bridge_ports='bond0', bridge_stp='off',
                  bridge_fd='0', bridge_vlan_aware=1, bridge_vids='2-4094', mtu='9000', **_MANUAL),
    'vmbr2': dict(type='bridge', active=1, autostart=1, priority=11, bridge_ports='', bridge_stp='off', bridge_fd='0',
                  bridge_vlan_aware=1, bridge_vids='10 20 30', method='manual', method6='static', families=['inet6'],
                  cidr6='fd00:20::11/64', address6='fd00:20::11', netmask6='64', comments='저장소망 — IPv6 만\n'),
    'vmbr0.40': dict(type='vlan', active=1, autostart=1, priority=10, comments='백업망\n',
                     **{'vlan-id': '40', 'vlan-raw-device': 'vmbr0'}, **_static('10.40.0.11/24')),
}
CURRENT, EDITED = {}, {}  # 노드 → 지금 설정, 적용 전 설정
_NETWORK_KEYS = set('type comments comments6 autostart bridge_vlan_aware bridge_vids bridge_ports ovs_ports ovs_tag ovs_options '
                    'ovs_bridge slaves ovs_bonds bond_mode bond-primary bond_xmit_hash_policy vlan-raw-device vlan-id gateway '
                    'netmask address cidr mtu gateway6 netmask6 address6 cidr6'.split())


def _interfaces(node):
    return EDITED.get(node) or CURRENT.setdefault(node, copy.deepcopy(_INTERFACES))


def _file(interfaces):
    lines = ['auto lo', 'iface lo inet loopback', '']
    for name, v in sorted(interfaces.items(), key=lambda pair: pair[1].get('priority', 99)):
        lines += [f'auto {name}'] if v.get('autostart') else []
        lines.append(f"iface {name} inet {v['method']}")
        lines += [f'\t{label} {v[key]}' for key, label in (
            ('cidr', 'address'), ('gateway', 'gateway'), ('bridge_ports', 'bridge-ports'), ('bridge_stp', 'bridge-stp'),
            ('bridge_fd', 'bridge-fd'), ('slaves', 'bond-slaves'), ('bond_mode', 'bond-mode'), ('bond-primary', 'bond-primary'),
            ('bond_xmit_hash_policy', 'bond-xmit-hash-policy'), ('mtu', 'mtu')) if v.get(key)]
        if 'bridge_vlan_aware' in v:
            lines += ['\tbridge-vlan-aware yes', f"\tbridge-vids {v.get('bridge_vids', '2-4094')}"]
        if v.get('cidr6'):
            lines += [f'iface {name} inet6 static', f"\taddress {v['cidr6']}"]
            lines += [f"\tgateway {v['gateway6']}"] if v.get('gateway6') else []
        lines += [f'#{line}' for line in v.get('comments', '').splitlines()] + ['']
    return [line + '\n' for line in lines]


def _edit(node, change):
    edited = copy.deepcopy(_interfaces(node))
    change(edited)
    EDITED[node] = edited


def _store(name, interface, body):
    """보낸 값을 합친다. 실서버처럼 bridge_vlan_aware 는 0 이어도 값이 있기만 하면 켜지고, VLAN 은 이름에서 정한 것이 이긴다."""
    refuse_unknown(body, _NETWORK_KEYS)
    if 'type' not in body:
        raise STATE.PveError(400, 'Parameter verification failed.', {'type': 'property is missing and it is not optional'})
    interface.update({k: int(v) if k == 'autostart' else v for k, v in body.items()})
    if 'cidr' in body:
        interface.update(_static(body['cidr'], interface.get('gateway')))
    if 'comments' in body:
        interface['comments'] = body['comments'].rstrip('\n') + '\n'
    if 'bridge_vlan_aware' in interface:
        interface['bridge_vlan_aware'] = 1
    if not interface.get('autostart'):
        interface.pop('autostart', None)
    if interface['type'] == 'vlan':
        if named := re.fullmatch(r'(\S+)\.(\d+)|vlan(\d+)', name):
            interface['vlan-id'] = named[2] or named[3]
            interface['vlan-raw-device'] = named[1] or interface.get('vlan-raw-device')
        for key in ('vlan-raw-device', 'vlan-id'):
            if not interface.get(key):
                raise STATE.PveError(500, f'missing {key} option')


@front('GET', r'/nodes/([^/]+)/network')
def network(m, query, body):
    node, interfaces = m[1], _interfaces(m[1])
    rows = [dict(iface=name, **v) for name, v in interfaces.items() if not flag('net_simple') or name in ('eno1', 'vmbr0')]
    if query.get('type') == 'any_bridge':
        rows = [row for row in rows if row['type'] == 'bridge']
    page = STATE.Page(rows, None)
    if STATE.STATE_FLAGS.get('net_pending') == node:
        page.changes = '--- /etc/network/interfaces\n+++ /etc/network/interfaces.new\n@@ -1 +1 @@\n-iface eno1 inet dhcp\n+iface eno1 inet manual\n'
    elif node in EDITED:
        page.changes = ''.join(difflib.unified_diff(_file(CURRENT[node]), _file(EDITED[node]),
                                                    '/etc/network/interfaces', '/etc/network/interfaces.new'))
    return page


@front('POST', r'/nodes/([^/]+)/network')
def create_interface(m, query, body):
    name = body.pop('iface')
    if name in _interfaces(m[1]):
        raise STATE.PveError(400, 'Parameter verification failed.', {'iface': 'interface already exists'})

    def add(interfaces):
        interfaces[name] = dict(priority=99, **_MANUAL)
        _store(name, interfaces[name], body)

    _edit(m[1], add)


@front('GET', r'/nodes/([^/]+)/network/([^/]+)')
def interface(m, query, body):
    """이름(iface)은 답에 없다."""
    if m[2] not in _interfaces(m[1]):
        raise STATE.PveError(400, 'Parameter verification failed.', {'iface': 'interface does not exist'})
    return dict(_interfaces(m[1])[m[2]])


@front('GET', r'/__fake/network/([^/]+)/([^/]+)')
def fake_interface(m, query, body):
    """다른 관리자가 고친 것처럼 — ?cidr=… 처럼 준 값을 바꾼다."""
    _edit(m[1], lambda interfaces: _store(m[2], interfaces[m[2]], {'type': interfaces[m[2]]['type'], **query}))
    return True


@front('PUT', r'/nodes/([^/]+)/network/([^/]+)')
def update_interface(m, query, body):
    if m[2] not in _interfaces(m[1]):
        raise STATE.PveError(400, 'Parameter verification failed.', {'iface': 'interface does not exist'})

    def change(interfaces):
        interface = interfaces[m[2]]
        for key in filter(None, body.pop('delete', '').split(',')):
            interface.pop(key, None)
            if key == 'cidr':
                interface.pop('address', None)
                interface.pop('netmask', None)
                interface['method'] = 'manual'
        _store(m[2], interface, body)

    _edit(m[1], change)


@front('DELETE', r'/nodes/([^/]+)/network/([^/]+)')
def delete_interface(m, query, body):
    _edit(m[1], lambda interfaces: interfaces.pop(m[2]))


@front('PUT', r'/nodes/([^/]+)/network')
def apply_network(m, query, body):
    node = m[1]
    error = "command 'ifreload -a' failed: exit code 1" if flag('net_apply_fail') else None
    return start_task(node, 'srvreload', 'networking', lambda: CURRENT.update({node: EDITED.pop(node, CURRENT[node])}), error)


@front('DELETE', r'/nodes/([^/]+)/network')
def revert_network(m, query, body):
    EDITED.pop(m[1], None)


@front('GET', r'/nodes/([^/]+)/report')
def report(m, query, body):
    if flag('report_fail'):
        raise STATE.PveError(500, "command 'pvereport' failed: got timeout")
    return answer('GET', m.string, query, body)


# ---- DNS: 받은 값만으로 다시 쓴다(보내지 않은 서버는 사라진다). digest 도 delete 도 받지 않는다 ----
DNS = dict(search='example.local', dns1='192.168.10.1', dns2='1.1.1.1')


@front('GET', r'/nodes/([^/]+)/dns')
def dns(m, query, body):
    return dict(DNS)


@front('PUT', r'/nodes/([^/]+)/dns')
def set_dns(m, query, body):
    refuse_unknown(body, ('search', 'dns1', 'dns2', 'dns3'))
    if 'search' not in body:
        raise STATE.PveError(400, 'Parameter verification failed.', {'search': 'property is missing and it is not optional'})
    DNS.clear()
    DNS['search'] = body['search']
    DNS.update({f'dns{i + 1}': server for i, server in enumerate(body[k] for k in ('dns1', 'dns2', 'dns3') if k in body)})


@front('GET', r'/__fake/dns')
def fake_dns(m, query, body):
    DNS.update(query)
    return True


# ---- 노드 설정: 보낸 키를 통째로 바꾼다. digest 가 다르면(그사이 바뀌었으면) 거절한다 ----
NODE_CONFIGS = {}
_NODE_CONFIG = {
    'description': '랩 노드 — 웹 서버 검증용', 'startall-onboot-delay': '10', 'wakeonlan': 'AA:BB:CC:DD:EE:01',
    'acme': 'account=default,domains=a.example.com;b.example.com',
    'acmedomain0': 'domain=pve1.example.com,plugin=cf-dns,alias=val.example.net', 'acmedomain3': 'www.example.org',
}


def digest_of(value):
    return hashlib.sha1(json.dumps(value, sort_keys=True).encode()).hexdigest()


def check_digest(body, value):
    sent = body.pop('digest', None)
    if sent and (sent != digest_of(value) or STATE.STATE_FLAGS.get('digest') == 'stale'):
        raise STATE.PveError(500, 'detected modified configuration - file changed by other user? Try again.')


@front('GET', r'/nodes/([^/]+)/config')
def node_config(m, query, body):
    config = NODE_CONFIGS.setdefault(m[1], dict(_NODE_CONFIG))
    return dict(config, digest=digest_of(config))


def _check_node_options(body):
    """실서버처럼 형식이 틀린 값을 거절한다 — 위치는 9.2 부터 안다."""
    known = ['description', 'startall-onboot-delay', 'ballooning-target', 'wakeonlan', 'acme', *(f'acmedomain{i}' for i in range(6)), 'delete', 'digest']
    version = STATE.STATE_FLAGS.get('pve_version') or '9.0.10'
    refuse_unknown(body, known + (['location'] if [int(n) for n in version.split('.')[:2]] >= [9, 2] else []))

    def parts(key, first):
        return dict(part.split('=', 1) if '=' in part else (first, part) for part in body[key].split(','))

    errors = {}
    for key, most in (('startall-onboot-delay', 300), ('ballooning-target', 100)):
        if key in body and not (body[key].isdigit() and int(body[key]) <= most):
            errors[key] = f'value must have a maximum value of {most}'
    if 'wakeonlan' in body and not re.fullmatch(r'[0-9a-f][02468ace](:[0-9a-f]{2}){5}', parts('wakeonlan', 'mac').get('mac', ''), re.I):
        errors['wakeonlan'] = "invalid format - format error\nmac: value does not look like a valid unicast MAC address"
    if 'location' in body:
        at = parts('location', '')
        if not all(re.fullmatch(r'-?\d+(\.\d+)?', at.get(key, '')) and abs(float(at[key])) <= most for key, most in (('latitude', 90), ('longitude', 180))):
            errors['location'] = 'invalid format - format error'
    if errors:
        raise STATE.PveError(400, 'Parameter verification failed.', errors)


@front('PUT', r'/nodes/([^/]+)/config')
def set_node_config(m, query, body):
    _check_node_options(body)
    config = NODE_CONFIGS.setdefault(m[1], dict(_NODE_CONFIG))
    check_digest(body, config)
    cleared = body.pop('delete', '')
    config.update(body)
    for key in re.split(r'[,;\s]+', cleared):
        config.pop(key, None)


@front('GET', r'/__fake/node-config/([^/]+)')
def fake_node_config(m, query, body):
    """다른 관리자가 고친 것처럼 — ?acme=… 처럼 준 키를 바꾸고, 지금 설정을 돌려준다."""
    config = NODE_CONFIGS.setdefault(m[1], dict(_NODE_CONFIG))
    config.update(query)
    return config


@front('GET', r'/cluster/acme/account')
def acme_accounts(m, query, body):
    return [dict(name=name) for name in ('default', *(['staging'] if flag('acme_staging') else []))]


# ---- 디스크: 쓰지 않는 디스크에는 used 가 없고, wearout 은 남은 수명(모르면 N/A) ----
_TB = 1000 ** 4


def _disk(devpath, kind, size, model, serial, wearout, **extra):
    return dict(devpath=devpath, type=kind, size=size, gpt=1, model=model, serial=serial, health='PASSED', wearout=wearout, **extra)


DISKS = [
    _disk('/dev/nvme0n1', 'nvme', _TB, 'Samsung 980 PRO', 'S6B1NX0T000002', 97, used='ZFS'),
    _disk('/dev/sda', 'ssd', 960 * 1000 ** 3, 'Samsung SSD 870', 'S5Y1NX0R000001', 98, used='LVM'),
    _disk('/dev/sdb', 'hdd', 4 * _TB, 'WDC WD40EFRX', 'WD-WCC7K0000001', 'N/A') | dict(gpt=0),
    _disk('/dev/sdc', 'ssd', 500 * 1000 ** 3, 'CT500MX500SSD1', '1839E1D9E5F7', 4, used='partitions'),
    _disk('/dev/sdd', 'hdd', 4 * _TB, 'WDC WD40EFRX', 'WD-WCC7K0000002', 'N/A') | dict(gpt=0),
    _disk('/dev/sde', 'hdd', 2 * _TB, 'unknown', 'unknown', 'N/A') | dict(gpt=0),
]


@front('GET', r'/nodes/([^/]+)/disks/list')
def disks(m, query, body):
    return [d for d in DISKS if query.get('type') != 'unused' or 'used' not in d]


_GIB = 1024 ** 3
VOLUME_GROUPS = [
    dict(name='pve', size=900 * _GIB, free=16 * _GIB, lvcount=14, leaf=0, children=[
        dict(name='/dev/sda3', size=893 * _GIB, free=16 * _GIB, leaf=1), dict(name='/dev/sdf1', size=7 * _GIB, free=0, leaf=1)]),
    dict(name='backup', size=0, free=0, lvcount=0, leaf=0, children=[]),
]


@front('GET', r'/nodes/([^/]+)/disks/lvm')
def volume_groups(m, query, body):
    """no_lvcount=1 이면 볼륨 수를 주지 않는 서버(API 명세에는 없는 값이다)."""
    return dict(leaf=0, children=[{k: v for k, v in group.items() if k != 'lvcount' or not flag('no_lvcount')} for group in VOLUME_GROUPS])


@front('GET', r'/nodes/([^/]+)/disks/lvmthin')
def thin_pools(m, query, body):
    return [
        dict(lv='data', vg='pve', lv_size=800 * _GIB, used=310 * _GIB, metadata_size=8 * _GIB, metadata_used=343 * 1024 ** 2),
        dict(lv='fast', vg='nvme', lv_size=400 * _GIB, used=90 * _GIB, metadata_size=100 * 1024 ** 2, metadata_used=91 * 1024 ** 2),
        dict(lv='old', vg='pve', lv_size=100 * _GIB, used=85 * _GIB, metadata_size=0, metadata_used=0),
    ]


@front('POST', r'/nodes/([^/]+)/disks/(lvm|lvmthin|directory|zfs|initgpt)')
@front('PUT', r'/nodes/([^/]+)/disks/(wipedisk)')
def disk_task(m, query, body):
    refuse_unknown(body, {
        'lvm': ['name', 'device', 'add_storage'], 'lvmthin': ['name', 'device', 'add_storage'],
        'directory': ['name', 'device', 'add_storage', 'filesystem'],
        'zfs': ['name', 'devices', 'add_storage', 'raidlevel', 'compression', 'ashift', 'draid-config'],
        'initgpt': ['disk', 'uuid'], 'wipedisk': ['disk'],
    }[m[2]])
    target = body.get('disk', body.get('name', '')).split('/')[-1]  # 작업 이름에는 /dev/ 를 뺀다
    return start_task(m[1], {'initgpt': 'diskinit', 'wipedisk': 'wipedisk'}.get(m[2], m[2] + 'create'), target)


# ---- 복제 작업: 목록에는 digest 가 없고 하나를 읽을 때만 있다. 꺼 둔 작업에도 다음 실행 시각을 준다 ----
def _job(guest, number, target, last_sync, next_sync, duration, **extra):
    config = dict(id=f'{guest}-{number}', type='local', guest=guest, jobnum=number, source='pve1', target=target, **extra)
    state = dict(vmtype='qemu', last_sync=int(time.time()) + last_sync, last_try=int(time.time()) + last_sync,
                 next_sync=int(time.time()) + next_sync, duration=duration, fail_count=0)
    return config, state


_JOBS = [
    _job(100, 0, 'pve2', -900, 900, 12.4, schedule='*/15', comment='web-01 대기용'),
    _job(100, 1, 'pve3', -90000, 1800, 48.2, schedule='22:00', disable=1),
    _job(101, 0, 'pve2', -7200, 1800, 35.1, rate=50),
]
JOBS = {config['id']: config for config, _ in _JOBS}
JOB_STATES = {config['id']: state for config, state in _JOBS}
JOB_STATES['101-0'].update(fail_count=2, error='no route to host')


def _replication_job(id):
    if id not in JOBS:
        raise STATE.PveError(500, f"no such replication job '{id}'")
    return JOBS[id]


@front('GET', r'/cluster/replication')
def replication_jobs(m, query, body):
    return list(JOBS.values())


@front('POST', r'/cluster/replication')
def add_replication(m, query, body):
    refuse_unknown(body, ('id', 'type', 'target', 'schedule', 'rate', 'comment', 'disable', 'source'))
    guest, number = map(int, body['id'].split('-'))
    config, state = _job(guest, number, body['target'], 0, 60, 0)
    JOBS[body['id']], JOB_STATES[body['id']] = config | body, state | dict(last_sync=0)


@front('GET', r'/cluster/replication/([^/]+)')
def replication_job(m, query, body):
    return dict(_replication_job(m[1]), digest=digest_of(JOBS))


@front('PUT', r'/cluster/replication/([^/]+)')
def edit_replication(m, query, body):
    refuse_unknown(body, ('schedule', 'rate', 'comment', 'disable', 'source', 'remove_job', 'delete', 'digest'))
    job = _replication_job(m[1])
    check_digest(body, JOBS)
    cleared = body.pop('delete', '')
    job.update(body)
    for key in re.split(r'[,;\s]+', cleared):
        job.pop(key, None)


@front('DELETE', r'/cluster/replication/([^/]+)')
def delete_replication(m, query, body):
    _replication_job(m[1])['remove_job'] = 'full'  # 대상의 복사본까지 지운 뒤 다음 차례에 사라진다


@front('GET', r'/__fake/replication/([^/]+)')
def fake_replication(m, query, body):
    """다른 관리자가 고친 것처럼 — ?comment=… 처럼 준 키를 바꾼다."""
    _replication_job(m[1]).update(query)
    return True


@front('GET', r'/nodes/([^/]+)/replication')
def replication_states(m, query, body):
    here = [g['vmid'] for g in STATE.GUESTS if g['node'] == m[1]]  # 지금 이 노드에 있는 게스트의 것만
    return [config | JOB_STATES[id] for id, config in JOBS.items()
            if int(config['guest']) in here and query.get('guest') in (None, str(config['guest']))]


# ---------------------------------------------------------------- 서버 버전

@front('GET', r'/version')
def version(m, query, body):
    """/__fake/set?pve_version=9.3.1 뒤에 버전을 다시 읽으면 그 버전 서버처럼 답한다."""
    chosen = STATE.STATE_FLAGS.get('pve_version')
    return dict(version=chosen, release=chosen.rsplit('.', 1)[0], repoid='abcdef') if chosen else answer('GET', m.string, query, body)


# ---------------------------------------------------------------- 노드 상태

@front('GET', r'/nodes/([^/]+)/status')
def node_status(m, query, body):
    old = flag('old_node_status')  # PVE 7 처럼 IO 지연·버전·부팅 방식이 없는 응답
    status = dict(
        cpu=0.18, cpuinfo=dict(cores=8, sockets=2, cpus=16, model='AMD EPYC 7302P 16-Core Processor'),
        kversion='Linux 6.14.8-2-pve #1 SMP PREEMPT_DYNAMIC PMX 6.14.8-2 (2025-07-22T10:04Z)', uptime=86400 * 12 + 7200,
        loadavg=['0.52', '0.61', '0.70'], memory=dict(used=40_000_000_000, total=68_719_476_736, free=1),
        swap=dict(used=100_000_000, total=8_589_934_592, free=1),
        rootfs=dict(used=20_000_000_000, total=100_000_000_000, avail=80_000_000_000))
    if not old:
        status |= {
            'wait': 0.034, 'pveversion': 'pve-manager/9.0.10/abcdef', 'ksm': dict(shared=2_147_483_648 if m[1] == 'pve1' else 0),
            'boot-info': dict(mode='efi', secureboot=1) if m[1] == 'pve1' else dict(mode='legacy-bios'),
            'current-kernel': dict(sysname='Linux', release='6.14.8-2-pve', version='#1 SMP PREEMPT_DYNAMIC', machine='x86_64')}
    return status


# ---- APT 저장소: 켜고 끄기·추가를 받아 두고, 표준 저장소의 상태는 적힌 저장소를 보고 정한다 ----
_STANDARD = {  # 이름 → 표시 이름, 추가하면 적는 파일, 주소, 구성 요소
    'enterprise': ('Enterprise', 'pve-enterprise', 'https://enterprise.proxmox.com/debian/pve', 'pve-enterprise'),
    'no-subscription': ('No-Subscription', 'proxmox', 'http://download.proxmox.com/debian/pve', 'pve-no-subscription'),
    'test': ('Test', 'pve-test', 'http://download.proxmox.com/debian/pve', 'pve-test'),
    'ceph-squid-enterprise': ('Ceph Squid Enterprise', 'ceph', 'https://enterprise.proxmox.com/debian/ceph-squid', 'enterprise'),
    'ceph-squid-no-subscription': ('Ceph Squid No-Subscription', 'ceph', 'http://download.proxmox.com/debian/ceph-squid', 'no-subscription'),
    'ceph-squid-test': ('Ceph Squid Test', 'ceph', 'http://download.proxmox.com/debian/ceph-squid', 'test'),
}


def _repo(uri, suites, components):
    return dict(Enabled=1, FileType='sources', Types=['deb'], URIs=[uri], Suites=suites.split(), Components=components.split())


def _sources(name):
    return f'/etc/apt/sources.list.d/{name}.sources'


_FILES = {
    _sources('pve-enterprise'): [_repo('https://enterprise.proxmox.com/debian/pve', 'trixie', 'pve-enterprise')],
    _sources('debian'): [_repo('http://deb.debian.org/debian', 'trixie trixie-updates', 'main contrib'),
                         _repo('http://security.debian.org/debian-security', 'trixie-security', 'main contrib')],
}
REPOSITORIES = {}  # 노드 → {파일: 저장소들}


def _repositories(node):
    return REPOSITORIES.setdefault(node, copy.deepcopy(_FILES))


def _configured(files, handle):
    _, _, uri, component = _STANDARD[handle]
    return next((r for repos in files.values() for r in repos if r['URIs'] == [uri] and r['Components'] == [component]), None)


@front('GET', r'/nodes/([^/]+)/apt/update')
def updates(m, query, body):
    """새 커널은 새 패키지로 온다 — 지금 버전이 없다."""
    return answer('GET', m.string, query, body) + [dict(
        Package='proxmox-kernel-6.17.4-1-pve-signed', Version='6.17.4-1', Title='Proxmox Kernel Image (signed)',
        Origin='Proxmox', Priority='optional')]


@front('GET', r'/nodes/([^/]+)/apt/repositories')
def repositories(m, query, body):
    """apt_error=1 읽지 못한 파일, apt_old_suite=1 옛 배포판을 적은 저장소."""
    files = _repositories(m[1])
    infos = [dict(path=path, index=str(i), property='Origin', kind='origin', message='Proxmox' if 'proxmox' in r['URIs'][0] else 'Debian')
             for path, repos in files.items() for i, r in enumerate(repos)]
    if flag('apt_old_suite'):
        infos.append(dict(path=_sources('debian'), index='1', property='Suites', kind='warning', message="old suite 'bookworm' configured!"))
    errors = [dict(path='/etc/apt/sources.list.d/extra.list', error='line 3: malformed entry')] if flag('apt_error') else []
    return {
        'files': [{'path': path, 'file-type': 'sources', 'repositories': repos} for path, repos in files.items()],
        'errors': errors, 'infos': infos, 'digest': digest_of(files),
        'standard-repos': [dict(handle=handle, name=name, description=f'{name} repository',
                                **({'status': repo['Enabled']} if (repo := _configured(files, handle)) else {}))
                           for handle, (name, *_) in _STANDARD.items()]}


@front('POST', r'/nodes/([^/]+)/apt/repositories')
def change_repository(m, query, body):
    refuse_unknown(body, ('path', 'index', 'enabled', 'digest'))
    files = _repositories(m[1])
    check_digest(body, files)
    files[body['path']][int(body['index'])]['Enabled'] = int(body.get('enabled', 1))


@front('PUT', r'/nodes/([^/]+)/apt/repositories')
def add_repository(m, query, body):
    refuse_unknown(body, ('handle', 'digest'))
    files = _repositories(m[1])
    check_digest(body, files)
    if repo := _configured(files, body['handle']):
        repo['Enabled'] = 1
    else:
        _, name, uri, component = _STANDARD[body['handle']]
        files.setdefault(_sources(name), []).append(_repo(uri, 'trixie', component))


@front('GET', r'/nodes/([^/]+)/subscription')
def subscription(m, query, body):
    if not flag('no_subscription'):
        return answer('GET', m.string, query, body)
    return dict(status='notfound', message='There is no subscription key', serverid='A1B2C3D4E5F6',
                url='https://www.proxmox.com/en/proxmox-virtual-environment/pricing')


# ---------------------------------------------------------------- 전원 · 일괄 작업

@front('POST', r'/nodes/([^/]+)/status')
def node_power(m, query, body):
    refuse_unknown(body, ['command'])
    if body.get('command') not in ('reboot', 'shutdown'):
        raise STATE.PveError(400, 'Parameter verification failed.', {'command': 'value is not one of the allowed values'})
    return None


@front('POST', r'/nodes/([^/]+)/(startall|stopall|suspendall|migrateall)')
def bulk(m, query, body):
    known = {'startall': ['force', 'max-workers', 'vms'], 'stopall': ['force-stop', 'max-workers', 'timeout', 'vms'], 'suspendall': ['max-workers', 'vms'],
             'migrateall': ['target', 'max-workers', 'maxworkers', 'vms', 'with-local-disks']}
    refuse_unknown(body, known[m[2]])
    return start_task(m[1], m[2], '')


# ---- 서비스 ----
def _service(name, desc, active='active', unit='enabled', state='running'):
    return dict(name=name, service=name, desc=desc, state=state, **{'active-state': active, 'unit-state': unit})


SERVICES = [
    _service('chrony', 'chrony, an NTP client/server'),
    _service('corosync', 'Corosync Cluster Engine'),
    _service('cron', 'Regular background program processing daemon'),
    _service('ksmtuned', 'Kernel Samepage Merging (KSM) Tuning Daemon'),
    _service('postfix', 'Postfix Mail Transport Agent', state='exited'),
    _service('proxmox-firewall', 'Proxmox nftables firewall', 'inactive', 'disabled', 'dead'),
    _service('pve-cluster', 'The Proxmox VE cluster filesystem'),
    _service('pvedaemon', 'PVE API Daemon'),
    _service('pveproxy', 'PVE API Proxy Server'),
    _service('pvescheduler', 'Proxmox VE scheduler', 'failed', 'enabled', 'failed'),
    _service('pvestatd', 'PVE Status Daemon'),
    _service('spiceproxy', 'PVE SPICE Proxy Server', 'inactive', 'masked', 'dead'),
    _service('syslog', 'syslog', 'inactive', 'not-found', 'dead'),
    _service('systemd-timesyncd', 'systemd-timesyncd', 'inactive', 'not-found', 'dead'),
]


@front('GET', r'/nodes/([^/]+)/services')
def services(m, query, body):
    return SERVICES


@front('POST', r'/nodes/([^/]+)/services/([^/]+)/(start|stop|restart|reload)')
def service_command(m, query, body):
    node, name, command = m.groups()
    service = next(s for s in SERVICES if s['name'] == name)
    if command == 'stop' and name in ('pveproxy', 'pvedaemon', 'pve-cluster'):
        raise STATE.PveError(500, f"refusing to stop service '{name}'")
    on = command != 'stop'
    return start_task(node, f'srv{command}', name, lambda: service.update(
        {'active-state': 'active' if on else 'inactive', 'state': 'running' if on else 'dead'}))


# ---- 인증서: 넉넉한 것 · 곧 끝나는 것 · 이미 끝난 것 ----
def _certificate(name, subject, issuer, started, left, san, key='rsaEncryption', bits=2048):
    now, digest = int(time.time()), hashlib.sha256(name.encode()).hexdigest().upper()
    body = '\n'.join((digest.lower() * 2)[i:i + 64] for i in range(0, 64, 4))
    return {
        'filename': name, 'subject': subject, 'issuer': issuer, 'san': san, 'public-key-type': key, 'public-key-bits': bits,
        'notbefore': now - started * 86400, 'notafter': now + left * 86400 + 60,
        'fingerprint': ':'.join(digest[i:i + 2] for i in range(0, 64, 2)),
        'pem': f'-----BEGIN CERTIFICATE-----\n{body}\n-----END CERTIFICATE-----\n',
    }


@front('GET', r'/nodes/([^/]+)/certificates/info')
def certificates(m, query, body):
    node = m.group(1)
    names = ['127.0.0.1', '::1', 'localhost', '192.168.10.11', node, node + '.example.local']
    return [
        _certificate('pve-root-ca.pem', '/CN=Proxmox Virtual Environment/OU=5a5f/O=PVE Cluster Manager CA',
                     '/CN=Proxmox Virtual Environment/OU=5a5f/O=PVE Cluster Manager CA', 365, 3285, [], bits=4096),
        _certificate('pve-ssl.pem', f'/OU=PVE Cluster Node/O=Proxmox Virtual Environment/CN={node}.example.local',
                     '/CN=Proxmox Virtual Environment/OU=5a5f/O=PVE Cluster Manager CA', 733, -3, names),
        _certificate('pveproxy-ssl.pem', f'/CN={node}.example.com', "/C=US/O=Let's Encrypt/CN=E7", 87, 3,
                     [f'{node}.example.com', 'pve.example.com'], 'id-ecPublicKey', 384),
    ]


# ---- hosts 파일: digest 가 다르면(그사이 바뀌었으면) 거절한다 ----
HOSTS = {'text': '127.0.0.1 localhost.localdomain localhost\n192.168.10.11 pve1.example.local pve1\n'}


@front('GET', r'/nodes/([^/]+)/hosts')
def hosts(m, query, body):
    if flag('hosts_error'):
        raise STATE.PveError(500, "can't open '/etc/hosts': Permission denied")
    return dict(data=HOSTS['text'], digest=digest_of(HOSTS['text']))


@front('GET', r'/__fake/hosts')
def fake_hosts(m, query, body):
    """다른 관리자가 고친 것처럼 — ?text=…"""
    HOSTS.update(query)
    return True


@front('POST', r'/nodes/([^/]+)/hosts')
def save_hosts(m, query, body):
    refuse_unknown(body, ('data', 'digest'))
    check_digest(body, HOSTS['text'])
    HOSTS['text'] = body['data']
