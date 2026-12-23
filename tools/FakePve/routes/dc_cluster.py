"""데이터센터 클러스터 화면(요약·저장소·백업 일정·복제·옵션·CPU 모델·클러스터 로그)의 예시 응답.

/cluster/resources 와 /cluster/tasks 는 fake_pve.py 가 답하므로 여기서 다시 만들지 않는다(검색 탭은 그것을 쓴다).
/version 은 기본 9.0.10 으로 두어 다른 화면과 같다. CPU 모델(9.2+) 화면을 검증할 때만
DC_CLUSTER_PVE_VERSION=9.2.1 을 넣어 서버를 띄운다.
"""
import os
import time

NOW = int(time.time())


@route('GET', r'/cluster/status')
def cluster_status(m, query, body):
    return [
        dict(name='pve-lab', type='cluster', version=3, nodes=2, quorate=1),
        dict(name='pve1', type='node', nodeid=1, ip='192.168.10.11', online=1, local=1),
        dict(name='pve2', type='node', nodeid=2, ip='192.168.10.12', online=1, local=0),
    ]


@route('GET', r'/storage')
def storage_list(m, query, body):
    return [
        dict(storage='local', type='dir', path='/var/lib/vz', content='iso,vztmpl,backup,images',
             shared=0, disable=0, nodes=''),
        dict(storage='local-lvm', type='lvmthin', vgname='pve', thinpool='data', content='images,rootdir',
             shared=0, disable=0, nodes=''),
        dict(storage='nas', type='nfs', server='192.168.10.5', export='/volume1/proxmox',
             content='backup,iso,vztmpl', shared=1, disable=0, nodes='pve1,pve2'),
        dict(storage='pbs-main', type='pbs', server='pbs.lab.example', datastore='main', content='backup',
             shared=1, disable=0, nodes=''),
        dict(storage='archive', type='dir', path='/mnt/archive', content='backup', shared=0, disable=1,
             nodes='pve2'),
    ]


@route('GET', r'/cluster/backup/([^/]+)/included_volumes')
def backup_included(m, query, body):
    return {
        'children': [
            {'id': 100, 'type': 'qemu', 'name': 'web-01', 'children': [
                {'id': 'scsi0', 'name': 'local-lvm:vm-100-disk-0', 'included': 1, 'reason': 'all'},
                {'id': 'ide2', 'name': 'local-lvm:vm-100-cloudinit', 'included': 0, 'reason': 'cdrom'},
            ]},
            {'id': 101, 'type': 'qemu', 'name': 'db-01', 'children': [
                {'id': 'scsi0', 'name': 'local-lvm:vm-101-disk-0', 'included': 1, 'reason': 'all'},
            ]},
            {'id': 200, 'type': 'lxc', 'name': 'dns', 'children': [
                {'id': 'rootfs', 'name': 'local-lvm:subvol-200-disk-0', 'included': 1, 'reason': 'all'},
            ]},
        ]
    }


@route('GET', r'/cluster/options')
def cluster_options(m, query, body):
    return {
        'keyboard': 'en-us',
        'console': 'html5',
        'email_from': 'pve@lab.example',
        'mac_prefix': 'BC:24:11',
        'http_proxy': 'http://proxy.lab.example:3128',
        'migration': {'type': 'secure', 'network': '10.10.0.0/24'},
        'ha': {'shutdown_policy': 'migrate'},
        'crs': {'ha': 'basic', 'ha-rebalance-on-start': 1},
        'bwlimit': 'migration=100000,clone=51200',
        'max_workers': 4,
        'next-id': {'lower': 100, 'upper': 100000},
        'user-tag-access': {'user-allow': 'list', 'user-allow-list': 'ops;dev'},
        'registered-tags': ['prod', 'web'],
        'webauthn': {'rp': 'PVE Lab', 'origin': 'https://pve1.lab.example:8006', 'id': 'pve1.lab.example'},
    }


@route('GET', r'/cluster/log')
def cluster_log(m, query, body):
    return [
        dict(uid='7', time=NOW - 120, node='pve1', user='root@pam', tag='pvedaemon', pri='6',
             msg='starting task UPID:pve1:0000A1B2:0012C3D4:68E5A6C0:qmstart:100:root@pam:'),
        dict(uid='6', time=NOW - 900, node='pve2', user='root@pam', tag='pvescheduler', pri='6',
             msg='backup job backup-db-daily started'),
        dict(uid='5', time=NOW - 3600, node='pve1', user='root@pam', tag='pmxcfs', pri='6',
             msg='received new cluster configuration'),
        dict(uid='4', time=NOW - 7200, node='pve2', user='root@pam', tag='corosync', pri='5',
             msg='Token has not been received in 4000 ms'),
    ]


@route('GET', r'/nodes/([^/]+)/capabilities/qemu/cpu-flags')
def cpu_flags(m, query, body):
    return [
        dict(name='aes', description='Advanced Encryption Standard', **{'supported-on': 'x86-64'}),
        dict(name='avx2', description='Advanced Vector Extensions 2', **{'supported-on': 'x86-64'}),
        dict(name='pcid', description='Process-Context Identifiers', **{'supported-on': 'x86-64'}),
    ]
