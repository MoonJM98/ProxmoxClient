# 하드웨어·옵션·그래프 화면이 더 쓰는 것 — 다른 게스트의 설정, 디스크 작업.
#   /__fake/add-guest?vmid=201&node=pve2&type=lxc&name=files   게스트를 더한다
#   /__fake/pending?vmid=100&acpi=0&serial0=-                  재시작하면 바뀔 값('-' 는 지워질 것)
#   /__fake/set?guest_agent=silent|denied|many                 에이전트가 답하지 않음 · 권한 없음 · 주소가 여럿
#   /__fake/set?guest_agent_ms=1500                            에이전트의 답이 늦게 온다
#   /__fake/set?no_snapshot=100                                그 게스트는 스냅숏을 찍을 수 없음
#   /__fake/set?config_denied=101                              그 게스트의 설정을 볼 권한이 없음(101·102·104·201 만)
#   /__fake/set?slow_config=101                                그 게스트의 설정을 늦게 답함(같은 게스트들만)
#   /__fake/snapshot?vmid=100&name=elsewhere                   다른 곳에서 만든 스냅숏
import math, time


def zz(name):
    """맨 뒤에 읽히는 zz_guest.py 의 것 — 요청을 받을 때 찾는다."""
    return shared('GET', '/__fake/requests', name)


OTHERS = {
    101: {'name': 'db-01', 'ostype': 'l26', 'cores': '8', 'memory': '16384', 'scsihw': 'virtio-scsi-single', 'agent': '0',
          'boot': 'order=scsi0', 'scsi0': 'local-lvm:vm-101-disk-0,size=100G', 'scsi1': 'local-lvm:vm-101-disk-1,size=200G',
          'net0': 'virtio=BC:24:11:AA:BB:01,bridge=vmbr0', 'digest': 'aaa'},
    102: {'name': 'win11-test', 'ostype': 'win11', 'cores': '4', 'memory': '8192', 'scsihw': 'virtio-scsi-single',
          'boot': 'order=scsi0;ide2', 'scsi0': 'local-lvm:vm-102-disk-0,size=64G', 'ide2': 'none,media=cdrom',
          'net0': 'virtio=BC:24:11:AA:BB:02,bridge=vmbr0', 'digest': 'bbb'},
    104: {'name': 'mail', 'ostype': 'l26', 'cores': '2', 'memory': '2048', 'boot': 'order=scsi0',
          'scsi0': 'local-lvm:vm-104-disk-0,size=8G', 'digest': 'ddd'},
    201: {'hostname': 'files', 'ostype': 'debian', 'arch': 'amd64', 'cores': '1', 'memory': '512', 'swap': '512',
          'rootfs': 'local-lvm:vm-201-disk-0,size=8G', 'mp0': 'local-lvm:vm-201-disk-1,mp=/srv,size=4G',
          'net0': 'name=eth0,bridge=vmbr0,hwaddr=BC:24:11:12:34:57,ip=dhcp', 'digest': 'ccc'},
}


@route('GET', r'/nodes/[^/]+/(?:qemu|lxc)/(101|102|104|201)/(config|pending)')
def other_config(m, query, body):
    if STATE.STATE_FLAGS.get('config_denied') == m.group(1):
        raise STATE.PveError(403, f'Permission check failed (/vms/{m.group(1)}, VM.Audit)')
    if STATE.STATE_FLAGS.get('slow_config') == m.group(1):
        time.sleep(1.5)
    config = OTHERS[int(m.group(1))]
    return dict(config) if m.group(2) == 'config' else [dict(key=k, value=v) for k, v in config.items()]


@route('POST', r'/nodes/([^/]+)/(qemu|lxc)/(\d+)/config')
def change_config(m, query, body):
    """분리한 디스크는 미사용 디스크로 남는다."""
    body.pop('background_delay', None)
    config = zz('CONFIGS').get(int(m.group(3)), [{}])[0]
    for key in body.get('delete', '').split(','):
        if key.startswith(('scsi', 'virtio', 'sata', 'ide')) and 'media=cdrom' not in config.get(key, 'media=cdrom'):
            slot = next(f'unused{i}' for i in range(256) if f'unused{i}' not in config)
            config[slot] = config[key].split(',')[0]
    return answer('PUT', m.string, query, body)


@route('GET', r'/__fake/add-guest')
def add_guest(m, query, body):
    if not zz('_guest')(query['vmid']):
        zz('_add_guest')(query['node'], query['type'], int(query['vmid']), query['name'], False)
    return True


@route('GET', r'/__fake/pending')
def add_pending(m, query, body):
    zz('CONFIGS')[int(query.pop('vmid'))][1].update({key: None if value == '-' else value for key, value in query.items()})
    return True


@route('GET', r'/__fake/snapshot')
def add_snapshot(m, query, body):
    zz('SNAPSHOTS')[int(query['vmid'])].insert(0, {'name': query['name'], 'description': '', 'snaptime': int(time.time())})
    return True


@route('POST', r'/nodes/([^/]+)/(qemu|lxc)/(\d+)/(move_disk|move_volume)')
def move_disk(m, query, body):
    return zz('start_task')(m.group(1), 'qmmove' if m.group(2) == 'qemu' else 'move_volume', m.group(3))


@route('PUT', r'/nodes/([^/]+)/(?:qemu|lxc)/(\d+)/resize')
def resize_disk(m, query, body):
    return zz('start_task')(m.group(1), 'resize', m.group(2))


@route('GET', r'/nodes/([^/]+)/rrddata')
def node_usage(m, query, body):
    """노드에는 디스크 IO 가 없고 메모리 항목 이름이 다르다."""
    now = int(time.time()) // 60 * 60
    return [{'time': now - (59 - i) * 60, 'cpu': 0.12 + 0.05 * math.sin(i / 5), 'memused': (28 + 2 * math.sin(i / 9)) * 2**30,
             'memtotal': 62.8 * 2**30, 'netin': 9e6 + 4e6 * math.sin(i / 4), 'netout': 3e6 + 1e6 * math.cos(i / 6)} for i in range(60)]


@route('GET', r'/nodes/([^/]+)/qemu/102/rrddata')
def stopped_usage(m, query, body):
    """꺼진 게스트에는 전체 용량만 남는다."""
    now = int(time.time()) // 60 * 60
    return [{'time': now - (59 - i) * 60, 'maxmem': 8 * 2**30, 'maxcpu': 4} for i in range(60)]


@route('GET', r'/nodes/[^/]+/(?:qemu|lxc)/(\d+)/feature')
def feature(m, query, body):
    return {'hasFeature': 0 if STATE.STATE_FLAGS.get('no_snapshot') == m.group(1) else 1, 'nodes': ['pve1', 'pve2']}


@route('GET', r'/nodes/([^/]+)/qemu/(\d+)/agent/network-get-interfaces')
def agent_interfaces(m, query, body):
    """guest_agent=silent|denied — 답하지 않는 에이전트, 권한 없음. 설정에서 꺼 두면(agent=0) 서버가 묻지도 않는다."""
    vmid, mode = m.group(2), STATE.STATE_FLAGS.get('guest_agent')
    time.sleep(int(STATE.STATE_FLAGS.get('guest_agent_ms', '0')) / 1000)
    if mode == 'denied':
        raise STATE.PveError(403, f'Permission check failed (/vms/{vmid}, VM.GuestAgent.Audit|VM.GuestAgent.Unrestricted)')
    if zz('CONFIGS').get(int(vmid), [{}])[0].get('agent', '1').startswith('0'):
        raise STATE.PveError(500, 'No QEMU guest agent configured')
    if mode == 'silent':
        raise STATE.PveError(500, 'QEMU guest agent is not running')

    def ip(address, prefix):
        return {'ip-address': address, 'ip-address-type': 'ipv6' if ':' in address else 'ipv4', 'prefix': prefix}
    cards = [('lo', '00:00:00:00:00:00', [ip('127.0.0.1', 8), ip('::1', 128)]),
             ('eth0', 'bc:24:11:aa:bb:cc', [ip('192.168.10.21', 24), ip('fe80::1', 64), ip('2001:db8::21', 64)])]
    if mode == 'many':
        cards.append(('docker0', '02:42:7b:1c:9e:10', [ip('172.17.0.1', 16)]))
    return {'result': [{'name': name, 'hardware-address': mac, 'ip-addresses': ips} for name, mac, ips in cards]}


@route('GET', r'/nodes/([^/]+)/lxc/(\d+)/interfaces')
def ct_interfaces(m, query, body):
    """설정의 MAC 과 짝이 맞게 — 서버는 소문자로 준다. 꺼져 있으면 빈 답이다."""
    if zz('_guest')(m.group(2))['status'] == 'stopped':
        return None
    config = zz('CONFIGS').get(int(m.group(2)), [{}])[0]
    cards = [{'name': 'lo', 'hwaddr': '00:00:00:00:00:00', 'inet': '127.0.0.1/8', 'inet6': '::1/128'}]
    for i, value in enumerate(value for key, value in config.items() if key.startswith('net')):
        net = dict(part.split('=', 1) for part in value.split(','))
        ip = net['ip'] if '/' in net.get('ip', '') else f'192.168.10.{53 + i}/24'
        card = {'name': net['name'], 'hwaddr': net.get('hwaddr', '').lower(), 'inet': ip, 'inet6': f'fe80::{2 + i}/64'}
        if net.get('ip6') == 'auto':  # 9.x 는 주소를 모두 준다
            card['ip-addresses'] = [dict(zip(('ip-address', 'prefix'), a.split('/'))) for a in (ip, card['inet6'], f'2001:db8::{53 + i}/64')]
        cards.append(card)
    return cards
