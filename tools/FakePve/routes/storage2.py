# 저장소·Ceph 화면의 검사용 응답 — storage.py·node.py 의 예시에 더한다. 파일 이름이 zz_guest.py 앞이라 그쪽이 앞에 넣은 경로가 먼저다.
# /__fake/set?이름=값
#   storage_config_fail=101            그 게스트의 설정을 읽을 수 없다
#   storage_status=fail | off | esxi   저장소 상태를 읽을 수 없음 | 연결 안 됨 | 용량을 모르는 ESXi
#   more_storages=1                    ESXi 와 Ceph(외부·이 클러스터) 저장소도 있다
#   ceph_unsafe=1 | error              Ceph 이 지금 멈추거나 없애면 안 된다고 한다 | 확인 자체가 실패한다
#   subscription=none | error          구독 없음 | 읽을 수 없음
#   ceph=err | fail | none | new       위험한 문제까지 있는 Ceph(기본은 OSD 하나가 내려간 상태) | 상태를 읽을 수 없음 | 설치 전 | 설치만 함
#   ceph_mon=no-ip | broken | slow     첫 모니터를 거절한다 | 모니터를 만드는 작업이 실패한다 | 2초 더 걸린다
#   ceph_versions=fail                 데몬 버전을 읽을 수 없다
#   upload=fail                        올린 파일을 받지 못했다
# 환경 변수 DC_CLUSTER_PVE_VERSION=9.2.1 이면 그 버전의 서버(순차 재시작·음소거·릴리스 목록)
import os
import re
import time


def flag(name, default=''):
    return STATE.STATE_FLAGS.get(name, default)


def start_task(node, kind, subject, apply=lambda: None, fail=None):
    upid = STATE.upid(node, kind, subject)
    row = dict(upid=upid, node=node, type=kind, id=subject, user='root@pam', starttime=int(time.time()), status=None)

    def finish():
        if not fail:
            apply()
        row.update(status=fail or 'OK', endtime=int(time.time()))

    STATE.PENDING[upid] = dict(start=time.time(), done=time.time() + 0.4, apply=finish, exit=fail or 'OK')
    STATE.TASKS.insert(0, row)
    return upid


@front('GET', r'/version')
def version(m, query, body):
    now, chosen = answer('GET', m.string, query, body), os.environ.get('DC_CLUSTER_PVE_VERSION')
    return {**now, 'version': chosen, 'release': chosen.rsplit('.', 1)[0]} if chosen and not flag('pve_version') else now


@front('GET', r'/access/permissions')
def permissions(m, query, body):
    now = answer('GET', m.string, query, body)
    return now if flag('privs', '0') != '0' else {path: {**privs, 'Sys.AccessNetwork': 1} for path, privs in now.items()}  # URL·OCI 이미지 받기


# ---- 디스크 이미지: 지워진 게스트(150)의 것과 스냅숏이 담은 메모리 상태까지. 지우면 목록에서 사라진다 ----
CONTENT = shared('GET', '/nodes/pve1/storage/local/content', 'CONTENT')
DAY = 86400
CONTENT['local-lvm', 'images'] += [
    dict(volid='local-lvm:vm-100-state-weekly-2026-10', content='images', format='raw', vmid=100, size=8_589_934_592,
         ctime=int(time.time()) - 9 * DAY),
    dict(volid='local-lvm:vm-101-disk-7', content='images', format='raw', vmid=101, size=10_737_418_240,
         ctime=int(time.time()) - 70 * DAY),
    dict(volid='local-lvm:vm-150-disk-0', content='images', format='raw', vmid=150, size=21_474_836_480,
         ctime=int(time.time()) - 200 * DAY),
]

STATUS = shared('GET', '/nodes/pve1/storage/local/status', 'STATUS')  # zz_guest.py 가 여기서 찾는다


@front('GET', r'/nodes/([^/]+)/storage/([^/]+)/status')
def storage_status(m, query, body):
    if flag('storage_status') == 'fail':
        raise STATE.PveError(500, f"storage '{m.group(2)}' is not online")
    status, empty = answer('GET', m.string, query, body), dict(total=0, used=0, avail=0)
    return {**status, **empty, 'active': 0} if flag('storage_status') == 'off' \
        else {**status, **empty, 'type': 'esxi', 'content': 'import'} if flag('storage_status') == 'esxi' else status


TEMPLATE_CONFIG = {'name': 'debian-12-template', 'scsi0': 'local-lvm:base-9000-disk-0,size=10G', 'template': '1'}


@front('GET', r'/nodes/([^/]+)/qemu/(101|9000)/pending')
def pending(m, query, body):
    if flag('storage_config_fail') == m.group(2):
        raise STATE.PveError(500, f"unable to read config of guest {m.group(2)}")
    if m.group(2) == '9000':
        return [dict(key=k, value=v) for k, v in TEMPLATE_CONFIG.items()]
    return answer('GET', m.string, query, body)


@front('GET', r'/nodes/([^/]+)/(qemu|lxc)/(\d+)/snapshot/([^/]+)/config')
def snapshot_config(m, query, body):
    """그때는 메모리가 적었고 USB 장치와 미사용 디스크가 없었다."""
    config = {'scsi0': 'local-lvm:vm-100-disk-0,size=32G'}
    if m.group(3) == '100':
        now = shared('GET', '/__fake/requests', 'CONFIGS')[100][0]
        config = {**{key: value for key, value in now.items() if key not in ('usb0', 'unused0')}, 'memory': '2048', 'digest': 'snap',
                  'snaptime': 1759276800, 'description': '주간 백업 전', 'runningmachine': 'pc-q35-9.2+pve1'}
    return {**config, 'vmstate': 'local-lvm:vm-100-state-weekly-2026-10'} if m.group(4) == 'weekly-2026-10' else config


@front('DELETE', r'/nodes/([^/]+)/storage/([^/]+)/content/(.+)')
def delete_volume(m, query, body):
    volid = m.group(3)

    def apply():
        for rows in CONTENT.values():
            rows[:] = [r for r in rows if r['volid'] != volid]

    return start_task(m.group(1), 'imgdel', m.group(2), apply)


# ---- 저장소 설정 수정: 만든 뒤 못 바꾸는 칸이 하나라도 오면 실서버처럼 요청 전체를 거절한다 ----
SETTINGS = shared('GET', '/storage/local', 'CONFIG')
SETTINGS['nas'].update({'options': 'soft,vers=4.2,nconnect=4', 'prune-backups': {'keep-last': 3}})
SETTINGS['pbs-main'].update({'username': 'backup@pbs', 'fingerprint': '64:d3:ff:3a', 'prune-backups': {'keep-all': 1}})
FIXED = {'dir': {'path', 'snapshot-as-volume-chain'}, 'lvmthin': {'vgname', 'thinpool'}, 'pbs': {'server', 'datastore'}, 'esxi': {'server'},
         'nfs': {'server', 'export', 'path', 'snapshot-as-volume-chain'}, 'rbd': set(), 'lvm': {'vgname', 'base'}}
MORE = [dict(storage='esxi-old', type='esxi', server='192.168.10.50', username='root', content='import', **{'skip-cert-verification': 1}),
        dict(storage='ceph-ext', type='rbd', pool='vm-pool', monhost='10.0.0.1 10.0.0.2 10.0.0.3', username='admin', content='images'),
        dict(storage='ceph-vm', type='rbd', pool='vm-pool', content='images,rootdir', krbd=1)]
KNOWN = set('storage type content nodes disable shared path vgname base saferemove thinpool server export options share username password domain '
            'subdir smbversion portal target monhost fs-name keyring pool krbd namespace data-pool blocksize iscsiprovider sparse nowritecache '
            'lio_tpg comstar_hg comstar_tg datastore port fingerprint skip-cert-verification preallocation prune-backups max-protected-backups '
            'snapshot-as-volume-chain'.split())


@front('GET', r'/storage')
def storages(m, query, body):
    if flag('more_storages') == '1':
        SETTINGS.update({s['storage']: s for s in MORE if s['storage'] not in SETTINGS})
    shown = answer('GET', m.string, query, body)
    shown += [s for name, s in SETTINGS.items() if name not in {one['storage'] for one in shown}]
    pbs = flag('pbs_storage')
    return [dict(s, disable=1) if s['type'] == 'pbs' and pbs == 'off' else s for s in shown if s['type'] != 'pbs' or pbs != 'hidden']


@front('POST', r'/storage')
def add_storage(m, query, body):
    unknown = {*body} - KNOWN
    if unknown:
        raise STATE.PveError(400, 'Parameter verification failed.', {k: 'property is not defined in schema' for k in unknown})
    SETTINGS[body['storage']] = dict(body)
    return dict(storage=body['storage'], type=body['type'])


@front('PUT', r'/storage/([^/]+)')
def update_storage(m, query, body):
    config = SETTINGS[m.group(1)]
    cleared = [k for k in body.get('delete', '').split(',') if k]
    fixed = FIXED[config['type']] & {*body, *cleared}
    if fixed:
        why = 'property is not defined in schema and the schema does not allow additional properties'
        raise STATE.PveError(400, 'Parameter verification failed.', {k: why for k in fixed})
    config.update({k: v for k, v in body.items() if k not in ('delete', 'digest')})
    for key in cleared:
        config.pop(key, None)
    return dict(storage=m.group(1), type=config['type'])


# ---- Ceph ----
MUTED = {'MON_CLOCK_SKEW'}


def check(severity, message, *detail):
    return dict(severity=severity, summary=dict(message=message, count=1), detail=[dict(message=line) for line in detail])


# ceph=new 는 설치만 된 노드 — 만든 설정과 첫 모니터는 그대로 남는다. 이름을 바꾸면(new2) 처음부터다
SETUPS = {}


def setup():
    return SETUPS.setdefault(flag('ceph'), {}) if flag('ceph').startswith('new') else dict(network='', mon='pve1')


def check_setup():
    if flag('ceph') == 'none':
        raise STATE.PveError(500, 'binary not installed: /usr/bin/ceph-mon')
    if 'network' not in setup():
        raise STATE.PveError(500, "pveceph configuration not initialized - missing '/etc/pve/ceph.conf'")


@front('GET', r'/nodes/([^/]+)/ceph/(cfg/raw|config)')
def ceph_config(m, query, body):
    check_setup()
    network = setup()['network']
    return (f'[global]\n\tpublic_network = {network}\n' if network else answer('GET', m.string, query, body)) \
        + ('\tmon_host = 192.168.10.11\n' if 'mon' in setup() else '')


@front('GET', r'/nodes/([^/]+)/ceph/(mon|mgr|mds)')
def ceph_services(m, query, body):
    check_setup()
    return answer('GET', m.string, query, body) if 'mon' in setup() else []


@front('POST', r'/nodes/([^/]+)/ceph/init')
def ceph_init(m, query, body):
    setup()['network'] = body['network']


@front('POST', r'/nodes/([^/]+)/ceph/mon/([^/]+)')
def ceph_mon(m, query, body):
    now, how = setup(), flag('ceph_mon')
    if how == 'no-ip':
        raise STATE.PveError(500, f"No active IP found for the requested ceph public network '{now['network']}' on node '{m.group(1)}'")
    upid = start_task(m.group(1), 'cephcreatemon', 'mon.' + m.group(2), lambda: now.update(mon=m.group(2)),
                      "command 'ceph-mon --mkfs -i pve1' failed: exit code 1" if how == 'broken' else None)
    STATE.PENDING[upid]['done'] += 2 if how == 'slow' else 0
    return upid


@front('GET', r'/nodes/([^/]+)/network')
def networks(m, query, body):
    if not flag('ceph').startswith('new'):
        return answer('GET', m.string, query, body)
    return [dict(iface='lo', type='loopback', active=1, cidr='127.0.0.1/8'), dict(iface='eno1', type='eth', active=1),
            dict(iface='vmbr0', type='bridge', active=1, cidr='192.168.10.11/24', address='192.168.10.11', comments='관리와 게스트'),
            dict(iface='eno3', type='eth', active=1, cidr='10.10.10.11/24', address='10.10.10.11', cidr6='fd00:10::11/64', comments='10G Ceph'),
            dict(iface='eno4', type='eth', cidr='10.20.0.11/24', address='10.20.0.11')]


@front('GET', r'/(cluster|nodes/[^/]+)/ceph/status')
def ceph_status(m, query, body):
    check_setup()
    if flag('ceph') == 'fail' or 'mon' not in setup():
        raise STATE.PveError(500, 'rados_connect failed - Connection timed out')
    broken = flag('ceph') == 'err'
    checks = dict(OSD_DOWN=check('HEALTH_WARN', '1 osds down', 'osd.3 (root=default,host=pve2) is down'),
                  MON_CLOCK_SKEW=check('HEALTH_WARN', 'clock skew detected on mon.pve2',
                                       'mon.pve2 clock skew 0.42s > max 0.05s (latency 0.001s)'))
    states = {'active+clean': 116, 'active+clean+scrubbing+deep': 4, 'active+undersized+degraded': 8}
    if broken:
        checks['PG_DAMAGED'] = check('HEALTH_ERR', 'Possible data damage: 2 pgs inconsistent',
                                     'pg 2.1a is active+clean+inconsistent, acting [0,1,2]',
                                     'pg 2.2f is active+clean+inconsistent, acting [2,0,1]')
        states = {'active+clean': 101, 'active+clean+inconsistent': 2, 'active+recovering+degraded': 25}
    for code in MUTED & {*checks}:
        checks[code]['muted'] = 1
    for one in checks.values():
        one['blocks-restart'] = {kind: int(not one.get('muted')) for kind in ('osd', 'mon', 'mgr', 'mds')}
    shown = [c['severity'] for c in checks.values() if not c.get('muted')]
    return dict(
        health=dict(status='HEALTH_ERR' if 'HEALTH_ERR' in shown else 'HEALTH_WARN' if shown else 'HEALTH_OK', checks=checks),
        quorum_names=['pve1', 'pve2'] if broken else ['pve1', 'pve2', 'pve3'],
        monmap=dict(mons=[dict(rank=i, name=n) for i, n in enumerate(('pve1', 'pve2', 'pve3'))]),
        mgrmap=dict(available=True, active_name='pve1', standbys=[dict(name='pve2')]),
        fsmap={'by_rank': [dict(rank=0, name='pve1', status='up:active')], 'up:standby': 1},
        osdmap=dict(num_osds=4, num_up_osds=3, num_in_osds=3),
        pgmap=dict(num_pgs=128, pgs_by_state=[dict(state_name=k, count=v) for k, v in states.items()],
                   bytes_used=1_200_000_000_000, bytes_total=6_000_000_000_000, read_bytes_sec=52_428_800,
                   write_bytes_sec=13_107_200, read_op_per_sec=812, write_op_per_sec=240, degraded_objects=2150,
                   degraded_total=98304, misplaced_objects=640, misplaced_total=98304, recovering_objects_per_sec=11,
                   recovering_bytes_per_sec=48_234_496))


@front('GET', r'/cluster/ceph/health-mute')
def mutes(m, query, body):
    return [dict(code=code, summary='clock skew detected on mon.pve2' if code == 'MON_CLOCK_SKEW' else code, sticky=0)
            for code in sorted(MUTED)]


@front('PUT', r'/cluster/ceph/health-mute/([^/]+)')
def mute(m, query, body):
    MUTED.add(m.group(1)) if body['value'] == '1' else MUTED.discard(m.group(1))


@front('GET', r'/nodes/([^/]+)/ceph/cmd-safety')
def ceph_safety(m, query, body):
    if flag('ceph_unsafe') == 'error':
        raise STATE.PveError(500, 'rados_connect failed - Connection timed out')
    if flag('ceph_unsafe') == '1':
        return dict(safe=0, status='1 PGs are or would become offline' if query['service'] == 'osd'
                    else f"removing {query['service']}.{query['id']} would break quorum")
    return dict(safe=1)


@front('DELETE', r'/nodes/([^/]+)/ceph/(mon|mgr|mds)/([^/]+)')
def ceph_service_delete(m, query, body):
    return start_task(m.group(1), 'cephdestroy' + m.group(2), f'{m.group(2)}.{m.group(3)}')


@front('POST', r'/nodes/([^/]+)/ceph/(start|stop|restart)')
def ceph_service_command(m, query, body):
    return start_task(m.group(1), 'srv' + m.group(2), body['service'])


@front('GET', r'/nodes/([^/]+)/subscription')
def subscription(m, query, body):
    if flag('subscription') == 'error':
        raise STATE.PveError(500, 'unable to read subscription')
    return dict(status='notfound', message='There is no subscription key') if flag('subscription') == 'none' \
        else answer('GET', m.string, query, body)


# ---- OSD: 가중치·지연·PG 와 따로 둔 DB 장치, 넣기·빼기·스크럽 ----
def osds(item):
    return [item] if item.get('type') == 'osd' else [o for child in item.get('children', []) for o in osds(child)]


OSDS = {o['id']: o for o in osds(shared('GET', '/nodes/pve1/ceph/osd', '_CEPH_OSDS')['root'])}
for i, osd in OSDS.items():
    osd.update(pgs=96 + i, crush_weight=0.87329, reweight=1, apply_latency_ms=1 + i, commit_latency_ms=1 + i)
OSDS[1].update(dbdev='nvme0n1', commit_latency_ms=5, reweight=0.85)


@front('GET', r'/nodes/([^/]+)/ceph/osd/(\d+)/metadata')
def osd_metadata(m, query, body):
    osd = OSDS[int(m.group(2))]
    address = lambda port: f'[v2:192.168.10.11:{port}/2041,v1:192.168.10.11:{port + 1}/2041]'
    up = dict(pid=2041, mem_usage=3_435_973_836) if osd['status'] == 'up' else dict(mem_usage=0)
    # 9.1.18 부터 알려 준다 — osd.1 은 암호화했다
    version = flag('pve_version') or os.environ.get('DC_CLUSTER_PVE_VERSION', '9.0.10')
    encrypted = dict(encrypted=int(osd['id'] == 1)) if [int(n) for n in version.split('.')] >= [9, 1, 18] else {}
    devices = [dict(device='block', dev_node='dm-1', physical_device='sdb', size=960_197_124_096, type='ssd', support_discard=1)]
    if osd.get('dbdev'):
        devices.append(dict(device='db', dev_node='dm-4', physical_device='nvme0n1', size=64_424_509_440, type='ssd'))
    return dict(osd=dict(id=osd['id'], hostname=m.group(1), osd_objectstore='bluestore', osd_data=f'/var/lib/ceph/osd/ceph-{osd["id"]}',
                         version='ceph version 19.2.3 (f55b1a4) squid (stable)', front_addr=address(6800), back_addr=address(6804),
                         hb_front_addr=address(6806), hb_back_addr=address(6808), **encrypted, **up), devices=devices)


@front('GET', r'/nodes/([^/]+)/ceph/osd/(\d+)/lv-info')
def osd_volume(m, query, body):
    kind = query.get('type', 'block')
    if kind == 'db':
        raise STATE.PveError(500, 'no "db" device found for this OSD')
    group = 'ceph-2f1c8a52-3a0e-4a1b-9e51-0f6b7f0f5a11'
    return dict(lv_name=f'osd-{kind}-7d1b0c86-52c1-4c06-8f7a-2f8b8c1a7f10', vg_name=group, creation_time='2026-03-14 10:21:07 +0900',
                lv_path=f'/dev/{group}/osd-{kind}-7d1b0c86-52c1-4c06-8f7a-2f8b8c1a7f10', lv_size=960_197_124_096)


@front('POST', r'/nodes/([^/]+)/ceph/osd/(\d+)/(in|out|scrub)')
def osd_command(m, query, body):
    if m.group(3) != 'scrub':
        OSDS[int(m.group(2))]['in'] = int(m.group(3) == 'in')


@front('DELETE', r'/nodes/([^/]+)/ceph/osd/(\d+)')
def osd_delete(m, query, body):
    osd = OSDS[int(m.group(2))]
    if osd.get('in') or osd['status'] == 'up':
        raise STATE.PveError(500, f'osd is in use (in == 1)' if osd.get('in') else 'osd is still running (osd.%s)' % osd['id'])
    return start_task(m.group(1), 'cephdestroyosd', f'osd.{osd["id"]}')


# ---- 순차 재시작과 플래그: osd.1 은 업그레이드 뒤 아직 옛 버전으로 돈다 ----
@front('GET', r'/cluster/ceph/metadata')
def ceph_metadata(m, query, body):
    if flag('ceph_versions') == 'fail':
        raise STATE.PveError(500, 'rados_connect failed - Connection timed out')
    installed = {n: dict(version=dict(str='19.2.3', parts=[19, 2, 3]), buildcommit='f55b1a4') for n in ('pve1', 'pve2')}
    return dict(node=installed, mon={}, mgr={}, mds={},
                osd=[dict(id=i, hostname=o['host'], ceph_version_short='19.2.2' if i == 1 else '19.2.3') for i, o in OSDS.items()])


@front('POST', r'/(cluster|nodes/([^/]+))/ceph/restart-bulk')
def ceph_restart(m, query, body):
    if body.get('only-outdated') == '1' and body['service-type'] != 'osd':
        raise STATE.PveError(400, 'Parameter verification failed.', {'only-outdated': 'only supported with service-type=osd'})
    found = [f'{code}: {c["summary"]["message"]}' for code, c in ceph_status(None, {}, {})['health']['checks'].items()
             if c['blocks-restart'][body['service-type']]]
    refused = found and body.get('dry-run') != '1' and body.get('force') != '1'
    return start_task(m.group(2) or 'pve1', 'srvrestart', f"{m.group(2) or 'cluster'}-{body['service-type']}",
                      fail='Ceph cluster has blocking HEALTH_WARN issues, refusing rolling restart' if refused else None)


FLAGS = {'nobackfill': 'Backfilling of PGs is suspended.', 'nodeep-scrub': 'Deep Scrubbing is disabled.',
         'nodown': 'OSD failure reports are being ignored, such that the monitors will not mark OSDs down.',
         'noin': 'OSDs that were previously marked out will not be marked back in when they start.',
         'noout': 'OSDs will not automatically be marked out after the configured interval.',
         'norebalance': 'Rebalancing of PGs is suspended.', 'norecover': 'Recovery of PGs is suspended.',
         'noscrub': 'Scrubbing is disabled.', 'notieragent': 'Cache tiering activity is suspended.',
         'noup': 'OSDs are not allowed to start.', 'pause': 'Pauses read and writes.'}
SET_FLAGS = {'noscrub'}


@front('GET', r'/cluster/ceph/flags')
def ceph_flags(m, query, body):
    return [dict(name=name, value=int(name in SET_FLAGS), description=text) for name, text in FLAGS.items()]


@front('PUT', r'/cluster/ceph/flags')
def ceph_set_flags(m, query, body):
    def apply():
        for name, value in body.items():
            SET_FLAGS.add(name) if value == '1' else SET_FLAGS.discard(name)
    return start_task('pve1', 'cephsetflags', 'set', apply)


# ---- 풀: 자동 조정이 늘리려는 풀(64 → 128)과, 만든 뒤 복제 수를 못 바꾸는 이레이저 코딩 풀 ----
GIB = 1 << 30
POOLS = {p['pool_name']: p for p in (
    dict(pool=1, pool_name='.mgr', type='replicated', size=3, min_size=2, pg_num=1, pg_num_final=1, pg_autoscale_mode='on', crush_rule=0,
         crush_rule_name='replicated_rule', bytes_used=4_194_304, percent_used=0.000002),
    dict(pool=2, pool_name='vm-pool', type='replicated', size=3, min_size=2, pg_num=64, pg_num_final=128, pg_autoscale_mode='warn', crush_rule=0,
         crush_rule_name='replicated_rule', bytes_used=1260 * GIB, percent_used=0.412, target_size_ratio=0.5, target_size=2048 * GIB),
    dict(pool=3, pool_name='archive-data', type='erasure', size=6, min_size=5, pg_num=32, pg_autoscale_mode='on', crush_rule=2,
         crush_rule_name='archive-data', bytes_used=210 * GIB, percent_used=0.07))}
POOL_FIELDS = {'size', 'min_size', 'pg_num', 'pg_num_min', 'crush_rule', 'application', 'pg_autoscale_mode', 'target_size', 'target_size_ratio'}


def check_pool(body, *more):
    unknown = {*body} - POOL_FIELDS - {*more}
    if unknown:
        raise STATE.PveError(400, 'Parameter verification failed.', {k: 'property is not defined in schema' for k in unknown})
    if not re.fullmatch(r'\d+(\.\d+)?[KMGT]?', body.get('target_size', '0')):
        raise STATE.PveError(400, 'Parameter verification failed.', {'target_size': 'value does not match the regex pattern'})


def set_pool(pool, body):
    for key, value in body.items():
        if key == 'crush_rule':
            pool['crush_rule_name'] = value
        elif key == 'target_size':
            pool[key] = int(float(value.rstrip('KMGT')) * GIB)
        else:
            pool[key] = value if key == 'pg_autoscale_mode' else float(value) if '.' in value else int(value)


@front('GET', r'/nodes/([^/]+)/ceph/rules')
def ceph_rules(m, query, body):
    return [dict(name='replicated_rule'), dict(name='only-ssd'), dict(name='archive-data')]


@front('GET', r'/nodes/([^/]+)/ceph/pool')
def ceph_pools(m, query, body):
    return list(POOLS.values())


@front('POST', r'/nodes/([^/]+)/ceph/pool')
def ceph_pool_add(m, query, body):
    check_pool(body, 'name', 'add_storages', 'erasure-coding')
    pool = dict(pool=9, pool_name=body['name'], type='replicated', size=3, min_size=2, pg_num=128, pg_autoscale_mode='warn', bytes_used=0, percent_used=0)

    def apply():
        set_pool(pool, {k: v for k, v in body.items() if k in POOL_FIELDS})
        POOLS[body['name']] = pool
    return start_task(m.group(1), 'cephcreatepool', body['name'], apply)


@front('PUT', r'/nodes/([^/]+)/ceph/pool/([^/]+)')
def ceph_pool_set(m, query, body):
    check_pool(body)
    return start_task(m.group(1), 'cephsetpool', m.group(2), lambda: set_pool(POOLS[m.group(2)], body))


# ---- URL 조회: 사설 인증서 서버(private.lan) · 웹 페이지 · 압축된 ISO ----
@front('GET', r'/nodes/([^/]+)/query-url-metadata')
def url_metadata(m, query, body):
    url = query['url']
    if 'private.lan' in url and query.get('verify-certificates') != '0':
        raise STATE.PveError(500, "invalid server response: '500 Can't connect to private.lan:443 (certificate verify failed)'")
    if url.endswith('/'):
        return dict(mimetype='text/html')
    name = url.rsplit('/', 1)[-1]
    if name.endswith(('.iso', '.gz')):
        return dict(filename=name, size=1_270_000_000, mimetype='application/x-iso9660-image' if name.endswith('.iso') else 'application/gzip')
    return answer('GET', m.string, query, body)


# ---- 저장소 추가의 찾아보기: 볼륨 그룹과 풀은 노드마다 다르다 ----
SCANS = {
    'lvm': {'pve1': [dict(vg='pve', size=500_107_862_016, free=17_179_869_184)],
            'pve2': [dict(vg='pve', size=250_053_931_008, free=17_179_869_184), dict(vg='ssd-pve2', size=1_000_204_886_016, free=1_000_204_886_016)]},
    'lvmthin': {'pve1': [dict(lv='data', lv_size=400_000_000_000)], 'pve2': [dict(lv='thin2', lv_size=900_000_000_000)]},
    'zfs': {'pve1': [dict(pool='rpool', size=300_000_000_000), dict(pool='rpool/data', size=300_000_000_000)], 'pve2': [dict(pool='tank', size=4_000_000_000_000)]},
    'iscsi': {'pve1': [dict(target='iqn.2026-01.lab.nas:vm', portal='192.168.10.5:3260')]},
    'nfs': {'pve1': [dict(path='/volume1/proxmox', options='192.168.10.0/24'), dict(path='/volume1/backup', options='192.168.10.0/24')]},
}


@front('GET', r'/nodes/([^/]+)/scan/([a-z]+)')
def scan(m, query, body):
    node, kind = m.groups()
    if kind == 'zfs' and node == 'pve2':
        raise STATE.PveError(500, "command 'zfs list -t filesystem -Hp -o name,avail,used' failed: exit code 1")
    return SCANS.get(kind, {}).get('pve1' if node == 'localhost' else node, [])


# ---- 올리기: 본문이 글자가 아니라 여기서 읽는다. 요청 기록에는 파일 대신 이름과 크기를 남긴다 ----
_post = STATE.H.do_POST


def _upload(self):
    path = self.path.replace('/api2/json', '')
    if not path.endswith('/upload'):
        return _post(self)
    body = self.rfile.read(int(self.headers['Content-Length']))
    boundary = re.search(r'boundary="?([^";]+)', self.headers['Content-Type'])[1].encode()
    fields = {}
    for part in body.split(b'--' + boundary)[1:-1]:
        head, _, value = part[2:-2].partition(b'\r\n\r\n')
        name = re.search(rb'name="?([^";\r]+)', head)[1].decode()
        file = re.search(rb'filename="([^"]*)"', head)
        fields.update({'filename': file[1].decode(), 'size': str(len(value))} if file else {name: value.decode()})
    self.ext('POST', path, fields)


STATE.H.do_POST = _upload


@front('POST', r'/nodes/([^/]+)/storage/([^/]+)/upload')
def upload(m, query, body):
    if flag('upload') == 'fail':
        raise STATE.PveError(500, "unable to open temporary file - No space left on device")
    storage, kind, name = m.group(2), body['content'], body['filename']
    file = dict(volid=f'{storage}:{kind}/{name}', content=kind, format=name.rsplit('.', 1)[-1], size=int(body['size']), ctime=int(time.time()))
    return start_task(m.group(1), 'imgcopy', '', lambda: CONTENT.setdefault((storage, kind), []).append(file))
