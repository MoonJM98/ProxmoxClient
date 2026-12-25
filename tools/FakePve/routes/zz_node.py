# 노드 관리에 더한 화면(ZFS 풀 상세·파티션·업데이트 이력·시간·MDS·스니펫·ACME 계정)의 검사용 응답.
# storage2.py 의 Ceph 경로보다 먼저 답하도록 이름이 zz_ 로 시작한다.
#   zfs_fail=1    ZFS 풀 하나를 읽을 수 없다
#   free_part=1   디스크에 아무도 쓰지 않는 파티션이 있다
#   time_skew=90  서버 시계가 그만큼(초) 빠르다
#   mds_fail=1    CephFS 의 MDS 목록을 읽을 수 없다
#   changelogs_fail=1  대기 중인 업데이트의 변경 기록을 받지 못한다
import re
import time
import zoneinfo
from datetime import datetime

start_task = shared('PUT', '/nodes/pve1/disks/wipedisk', 'start_task')
refuse_unknown = shared('PUT', '/nodes/pve1/disks/wipedisk', 'refuse_unknown')


def flag(name, default=''):
    return STATE.STATE_FLAGS.get(name, default)


# ---- ZFS 풀: tank 는 멀쩡하고, data 는 미러 한쪽이 고장 났고 다른 쪽에도 체크섬 오류가 있다 ----
GIB = 1024 ** 3


def _vdev(name, state='ONLINE', read=0, write=0, cksum=0, msg='', children=()):
    counts = {} if state in ('', 'AVAIL') else dict(read=read, write=write, cksum=cksum)
    return dict(name=name, msg=msg, leaf=int(not children), **({'state': state} if state else {}), **counts,
                **({'children': list(children)} if children else {}))


_BY_ID = '/dev/disk/by-id/'
ZFS_POOLS = {
    'tank': dict(
        name='tank', state='ONLINE', scan='scrub repaired 0B in 02:13:11 with 0 errors on Sun Dec 13 02:37:12 2026',
        errors='No known data errors', children=[_vdev('tank', children=[_vdev('/dev/nvme0n1p1')])]),
    'data': dict(
        name='data', state='DEGRADED', scan='scrub repaired 1.50M in 05:12:44 with 0 errors on Sun Dec 13 05:36:45 2026',
        status='One or more devices are faulted in response to persistent errors. Sufficient replicas exist for the pool to continue '
               'functioning in a degraded state.',
        action="Replace the faulted device, or use 'zpool clear' to mark the device repaired.", errors='No known data errors',
        children=[
            _vdev('data', 'DEGRADED', children=[
                _vdev('mirror-0', 'DEGRADED', children=[
                    _vdev(_BY_ID + 'ata-WDC_WD40EFRX-68N32N0_WD-WCC7K0000001', cksum=12),
                    _vdev(_BY_ID + 'ata-WDC_WD40EFRX-68N32N0_WD-WCC7K0000002', 'FAULTED', 3, 118, 0, 'too many errors')]),
                _vdev('mirror-1', children=[_vdev('/dev/sdg'), _vdev('/dev/sdh')])]),
            _vdev('spares', '', children=[_vdev('/dev/sdi', 'AVAIL')])]),
}


@front('GET', r'/nodes/([^/]+)/disks/zfs')
def zfs_pools(m, query, body):
    return answer('GET', m.string, query, body) + [
        dict(name='data', size=7448 * GIB, free=2100 * GIB, alloc=5348 * GIB, frag=21, dedup='1.00', health='DEGRADED')]


@front('GET', r'/nodes/([^/]+)/disks/zfs/([^/]+)')
def zfs_pool(m, query, body):
    if flag('zfs_fail') == '1':
        raise STATE.PveError(500, f"command 'zpool status -P {m[2]}' failed: exit code 1")
    return ZFS_POOLS[m[2]]


# ---- 파티션: include-partitions 를 보내야 준다. 그때 디스크의 용도는 partitions 다(실서버와 같다) ----
def _part(disk, number, size, used=None, **extra):
    return dict(devpath=f'{disk}{number}', parent=disk, type='partition', size=size, gpt=1, used=used, osdid=-1, **extra)


PARTITIONS = [
    _part('/dev/nvme0n1', 'p1', 1000 ** 4 - 8 * 1024 ** 2, 'ZFS'), _part('/dev/nvme0n1', 'p9', 8 * 1024 ** 2, 'ZFS reserved'),
    _part('/dev/sda', '1', 1007 * 1024, 'BIOS boot'), _part('/dev/sda', '2', GIB, 'EFI', mounted=1), _part('/dev/sda', '3', 793 * GIB, 'LVM'),
    _part('/dev/sdc', '1', 100 * 1024 ** 2, 'ext4', mounted=1), _part('/dev/sdc', '10', 60 * GIB, 'LVM', db=2),
    _part('/dev/sdc', '2', 400 * GIB, 'LVM') | {'osdid': 3, 'osdid-list': [3, 4]},
]
FREE_PARTITION = _part('/dev/sda', '4', 100 * GIB)


@front('GET', r'/nodes/([^/]+)/disks/list')
def disks_with_partitions(m, query, body):
    refuse_unknown(query, {'type', 'include-partitions', 'skipsmart'})
    disks = answer('GET', m.string, {}, body)
    if query.get('include-partitions') == '1':
        partitions = PARTITIONS + ([FREE_PARTITION] if flag('free_part') == '1' else [])
        disks = [d | ({'used': 'partitions'} if any(p['parent'] == d['devpath'] for p in partitions) else {}) for d in disks]
        disks = sorted(disks + partitions, key=lambda d: d['devpath'])
    return [d for d in disks if query.get('type') != 'unused' or not d.get('used')]


# ---- apt 이력(9.3 부터): 새것부터. start-time 과 start-index 로 하나를 가린다 ----
_DAY = 86400
_START = int(time.time()) // 60 * 60


def _change(package, action, old=None, new=None):
    return {'package': package, 'arch': 'amd64', 'action': action, **({'old-version': old} if old else {}), **({'new-version': new} if new else {})}


def _run(ago, command, packages, seconds=95, **extra):
    start = _START - ago
    return {'start-time': start, 'start-index': 0, 'command-line': command, 'packages': packages,
            **({'end-time': start + seconds} if seconds else {}), **{key.replace('_', '-'): value for key, value in extra.items()}}


APT_RUNS = [
    _run(600, 'apt-get dist-upgrade', [_change('zfsutils-linux', 'upgrade', '2.3.3-pve1', '2.3.4-pve1')], seconds=0, running=True),
    _run(2 * _DAY, 'apt-get dist-upgrade', [
        _change('pve-manager', 'upgrade', '9.3.0', '9.3.1'), _change('qemu-server', 'upgrade', '9.1.4', '9.1.6'),
        _change('ceph-base', 'upgrade', '19.2.3-pve1', '19.2.3-pve2'), _change('ceph-common', 'upgrade', '19.2.3-pve1', '19.2.3-pve2'),
        _change('proxmox-kernel-6.17.4-1-pve-signed', 'install', new='6.17.4-1')], requested_by='alice', requested_by_uid=1000),
    _run(9 * _DAY, 'apt install nut-client', [_change('nut-client', 'install', new='2.8.1-5')], error='Sub-process /usr/bin/dpkg returned an error code (1)'),
    _run(9 * _DAY, 'apt purge nut-client', [_change('nut-client', 'purge', old='2.8.1-5')], start_index=1, seconds=2),
    _run(30 * _DAY, '/usr/bin/unattended-upgrade', [_change('libc6', 'upgrade', '2.41-1', '2.41-2')], seconds=0, running=False),
]


def _entry(package, version, *changes):
    return dict(package=package, version=version, distributions='trixie', urgency='medium', changes='\n'.join('  * ' + c for c in changes) + '\n',
                maintainer='Proxmox Support Team <support@proxmox.com>', date='Mon, 14 Dec 2026 10:00:00 +0100')


CHANGELOGS = {
    'pve-manager': [_entry('pve-manager', '9.3.1', 'ui: apt history: show the terminal output'), _entry('pve-manager', '9.3.0', 'update shipped appliance info index')],
    'qemu-server': [_entry('qemu-server', '9.1.6', 'fix #6424: agent: file-write: close the file on errors')],
    'libc6': [_entry('glibc', '2.41-2', 'debian/patches/git-updates.diff: update from upstream stable branch')],
}


def _changelogs(changes):
    groups = {}
    for change in changes:
        groups.setdefault('ceph' if change['package'].startswith('ceph') else change['package'], []).append(change)
    return [dict(source=source, packages=changes, **(
        {'entries': [], 'error': 'changelog for ceph could not be downloaded: 404 Not Found'} if source == 'ceph'
        else {'entries': [_entry('proxmox-kernel', '6.17.4-2', 'update to 6.17.4')], 'unlisted-version': True} if 'kernel' in source
        else {'entries': CHANGELOGS.get(source, [])})) for source, changes in groups.items()]


def _known_run(query):
    found = [r for r in APT_RUNS if str(r['start-time']) == query['start-time'] and str(r['start-index']) == query.get('start-index', '0')]
    if not found:
        raise STATE.PveError(400, 'no such transaction')
    return found[0]


@front('GET', r'/nodes/([^/]+)/apt/history')
def apt_history(m, query, body):
    refuse_unknown(query, {'limit', 'package', 'since', 'until'})
    return APT_RUNS[:int(query.get('limit', len(APT_RUNS)))]


@front('GET', r'/nodes/([^/]+)/apt/transaction-changelogs')
def apt_run_changelogs(m, query, body):
    refuse_unknown(query, {'start-time', 'start-index'})
    return _changelogs(_known_run(query)['packages'])


@front('GET', r'/nodes/([^/]+)/apt/termlog')
def apt_run_output(m, query, body):
    refuse_unknown(query, {'start-time', 'start-index', 'format'})
    run = _known_run(query)
    return '\n'.join([f'Log started: {run["command-line"]}', '(Reading database ... 71234 files and directories currently installed.)']
                     + [f'Setting up {c["package"]} ({c.get("new-version", c.get("old-version"))}) ...' for c in run['packages']]) + '\n'


@front('GET', r'/nodes/([^/]+)/apt/update-changelogs')
def apt_update_changelogs(m, query, body):
    refuse_unknown(query, ())
    if flag('changelogs_fail') == '1':
        raise STATE.PveError(500, 'could not download changelogs: Temporary failure resolving')
    return _changelogs([_change(u['Package'], 'upgrade' if u.get('OldVersion') else 'install', u.get('OldVersion'), u['Version'])
                        for u in answer('GET', f'/nodes/{m[1]}/apt/update')])


# ---- 시간: localtime 은 시간대를 더한 값이다. time_skew=90 이면 서버 시계가 90초 빠르다 ----
TIMEZONE = {'timezone': 'Asia/Seoul'}


@front('GET', r'/nodes/([^/]+)/time')
def node_clock(m, query, body):
    now = int(time.time()) + int(flag('time_skew', '0'))
    offset = datetime.now(zoneinfo.ZoneInfo(TIMEZONE['timezone'])).utcoffset()
    return dict(TIMEZONE, time=now, localtime=now + int(offset.total_seconds()))


@front('PUT', r'/nodes/([^/]+)/time')
def set_timezone(m, query, body):
    refuse_unknown(body, {'timezone'})
    if body['timezone'] not in zoneinfo.available_timezones():
        raise STATE.PveError(400, 'Parameter verification failed.', {'timezone': 'No such timezone'})
    TIMEZONE.update(body)


# ---- CephFS 와 MDS: 멈춘 MDS 의 일은 대기 중인 것이 이어받는다. mds_fail=1 이면 MDS 목록을 읽을 수 없다 ----
def _mds(name, host, port):
    return dict(name=name, host=host, addr=f"192.168.10.{10 + int(host[-1])}:{port}/38115", state='up:standby', standby_replay=0, rank=-1,
                ceph_version_short='19.2.3', ceph_version='ceph version 19.2.3 (f55b1a4) squid (stable)', service=1)


MDS = {'pve1': _mds('pve1', 'pve1', 6812), 'pve2': _mds('pve2', 'pve2', 6810)}
FILE_SYSTEMS = [dict(name='cephfs', metadata_pool='cephfs_metadata', data_pool='cephfs_data')]


def _elect():
    for fs in FILE_SYSTEMS:
        if all(mds.get('fs_name') != fs['name'] for mds in MDS.values()):
            for mds in [m for m in MDS.values() if m['state'] == 'up:standby'][:1]:
                mds.update(state='up:active', fs_name=fs['name'], rank=0)


def _set_mds(name, state):
    MDS[name] = {k: v for k, v in MDS[name].items() if k != 'fs_name'} | dict(state=state, rank=-1)
    _elect()


_elect()


@front('GET', r'/nodes/([^/]+)/ceph/mds')
def mds_list(m, query, body):
    if flag('mds_fail') == '1':
        raise STATE.PveError(500, 'rados_connect failed - Connection timed out')
    return list(MDS.values()) if answer('GET', m.string, query, body) else []


@front('POST', r'/nodes/([^/]+)/ceph/mds/([^/]+)')
def mds_create(m, query, body):
    refuse_unknown(body, {'hotstandby'})
    if m[2] in MDS:
        raise STATE.PveError(500, f"MDS '{m[2]}' already referenced in ceph config, abort!")
    return start_task(m[1], 'cephcreatemds', f'mds.{m[2]}', lambda: (MDS.update({m[2]: _mds(m[2], m[1], 6820)}), _elect()))


@front('DELETE', r'/nodes/([^/]+)/ceph/mds/([^/]+)')
def mds_delete(m, query, body):
    return start_task(m[1], 'cephdestroymds', f'mds.{m[2]}', lambda: (MDS.pop(m[2]), _elect()))


@front('POST', r'/nodes/([^/]+)/ceph/(start|stop|restart)')
def mds_command(m, query, body):
    kind, _, name = body.get('service', '').partition('.')
    if kind != 'mds':
        return answer('POST', m.string, query, body)
    return start_task(m[1], 'srv' + m[2], body['service'], lambda: _set_mds(name, 'stopped' if m[2] == 'stop' else 'up:standby'))


@front('GET', r'/nodes/([^/]+)/ceph/fs')
def file_systems(m, query, body):
    return FILE_SYSTEMS if answer('GET', m.string, query, body) else []


@front('POST', r'/nodes/([^/]+)/ceph/fs/([^/]+)')
def file_system_create(m, query, body):
    refuse_unknown(body, {'pg_num', 'add-storage'})
    if all(mds['state'] != 'up:standby' for mds in MDS.values()):
        raise STATE.PveError(500, 'no standby Metadata Server (MDS) found!')
    return start_task(m[1], 'cephfscreate', m[2], lambda: (
        FILE_SYSTEMS.append(dict(name=m[2], metadata_pool=m[2] + '_metadata', data_pool=m[2] + '_data')), _elect()))


# ---- ACME 계정: 알려진 기관 말고도 사설 기관(약관 없음)과, 미리 받은 키가 있어야 하는 기관이 있다 ----
ACME_META = {
    'https://acme-v02.api.letsencrypt.org/directory': dict(
        termsOfService='https://letsencrypt.org/documents/LE-SA-v1.5.pdf', website='https://letsencrypt.org', caaIdentities=['letsencrypt.org']),
    'https://ca.example.com/acme/acme/directory': {},
    'https://eab.example.com/directory': dict(termsOfService='https://eab.example.com/terms', externalAccountRequired=True),
}
ACME_ACCOUNTS = {}


@front('GET', r'/cluster/acme/meta')
def acme_meta(m, query, body):
    if query['directory'] not in ACME_META:
        raise STATE.PveError(500, f"GET to {query['directory']} failed - 500 Can't connect to {query['directory'].split('/')[2]}:443 (Name or service not known)")
    return ACME_META[query['directory']]


@front('GET', r'/cluster/acme/account')
def acme_accounts(m, query, body):
    return answer('GET', m.string, query, body) + [dict(name=name) for name in ACME_ACCOUNTS]


@front('GET', r'/cluster/acme/account/([^/]+)')
def acme_account(m, query, body):
    directory = ACME_ACCOUNTS.get(m[1], {}).get('directory', 'https://acme-v02.api.letsencrypt.org/directory')
    return dict(directory=directory, location=directory.replace('directory', 'acct/1184532110'), tos=ACME_META[directory].get('termsOfService', ''),
                account=dict(status='valid', contact=['mailto:admin@example.com', 'mailto:ops@example.com'], createdAt='2026-03-02T04:05:06Z',
                             key=dict(kty='RSA', n='0vx7agoebGc', e='AQAB')))


@front('POST', r'/cluster/acme/account')
def acme_register(m, query, body):
    refuse_unknown(body, {'name', 'contact', 'directory', 'tos_url', 'eab-kid', 'eab-hmac-key'})
    for key, other in (('eab-kid', 'eab-hmac-key'), ('eab-hmac-key', 'eab-kid')):
        if key in body and other not in body:
            raise STATE.PveError(400, 'Parameter verification failed.', {key: f"missing property - '{other}' requires this property"})
    if any(a['name'] == body['name'] for a in acme_accounts(re.match('.*', '/cluster/acme/account'), {}, {})):
        raise STATE.PveError(400, 'Parameter verification failed.', {'name': f"ACME account config file '{body['name']}' already exists."})
    return start_task('pve1', 'acmeregister', body['name'], lambda: ACME_ACCOUNTS.update({body['name']: dict(body)}))
