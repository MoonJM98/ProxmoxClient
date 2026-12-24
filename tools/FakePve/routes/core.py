# 로그인 직후 공통 요청 — 권한 요약(관리자처럼 모든 권한)
@route('GET', r'/access/permissions')
def permissions(m, query, body):
    privs = ['Sys.Audit', 'Sys.Syslog', 'Sys.Modify', 'Sys.Console', 'Sys.PowerMgmt', 'VM.PowerMgmt', 'VM.Audit', 'VM.Allocate',
             'VM.Migrate', 'VM.Snapshot', 'VM.Backup', 'VM.Console', 'VM.Config.Disk', 'VM.Config.Options',
             'VM.Config.CDROM', 'VM.Config.CPU', 'VM.Config.Cloudinit', 'VM.Config.HWType', 'VM.Config.Memory', 'VM.Config.Network',
             'VM.Clone', 'VM.Replicate', 'VM.Snapshot.Rollback', 'VM.GuestAgent.Audit', 'VM.GuestAgent.FileRead',
             'VM.GuestAgent.FileSystemMgmt', 'VM.GuestAgent.FileWrite', 'VM.GuestAgent.Unrestricted',
             'Datastore.Allocate', 'Datastore.Audit', 'Datastore.AllocateSpace', 'User.Modify', 'Group.Allocate',
             'Pool.Allocate', 'Permissions.Modify', 'Realm.Allocate', 'Realm.AllocateUser', 'SDN.Allocate', 'SDN.Audit',
             'Mapping.Modify', 'Mapping.Audit']
    return {'/': {p: 1 for p in privs}}

# Ceph 상태(실서버의 ceph status 모양) — /__fake/set?ceph=none 이면 설치되지 않은 클러스터
@route('GET', r'/cluster/ceph/status')
def ceph_status(m, query, body):
    if STATE.STATE_FLAGS.get('ceph') == 'none': raise STATE.PveError(500, 'binary not installed: /usr/bin/ceph-mon')
    return dict(health=dict(status='HEALTH_WARN', checks=dict(
                    OSD_DOWN=dict(severity='HEALTH_WARN', summary=dict(message='1 osds down', count=1), muted=False),
                    MON_CLOCK_SKEW=dict(severity='HEALTH_WARN', summary=dict(message='clock skew detected on mon.pve2', count=1), muted=True))),
                monmap=dict(num_mons=3), osdmap=dict(num_osds=4, num_up_osds=3, num_in_osds=3),
                pgmap=dict(num_pgs=128, bytes_used=1_200_000_000_000, bytes_total=6_000_000_000_000))
