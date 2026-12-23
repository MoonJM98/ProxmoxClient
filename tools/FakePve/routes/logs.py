# 로그 — 파일 로그(방화벽·Ceph·복제)는 실서버처럼 앞에서부터 start·limit 만큼 주고 전체 줄 수(total)를 붙인다.
# 시스템 로그(journal)는 글자 목록이고 첫 줄과 끝 줄은 커서다. /__fake/set?syslog_extra=N 이면 새 줄 N 개가 더 쌓인다.
import time

_COUNT = 1200
_NOW = int(time.time())


def _page(lines, query):
    start, limit = int(query.get('start', '0')), int(query.get('limit', '50'))
    return STATE.Page([dict(n=start + i + 1, t=t) for i, t in enumerate(lines[start:start + limit])], len(lines))


def _stamp(i, count, step):
    return time.localtime(_NOW - (count - i) * step)


@route('GET', r'/nodes/([^/]+)/journal')
def journal(m, query, body):
    node = m.group(1)
    count = _COUNT + int(STATE.STATE_FLAGS.get('syslog_extra', '0'))
    texts = ['pvestatd[1011]: status update time (0.412 seconds)',
             'pvedaemon[1234]: <root@pam> starting task UPID:%s:0000A1B2:0012C3D4:qmstart:100:root@pam:' % node,
             'pveproxy[2201]: worker 2202 started', 'CRON[3301]: (root) CMD (/usr/sbin/pvesr)']
    lines = [f"{time.strftime('%b %d %T', _stamp(i, _COUNT, 20))} {node} {texts[i % 4]}" for i in range(count)]
    if count > _COUNT // 2:
        lines[_COUNT - 40] = f"{time.strftime('%b %d %T', _stamp(_COUNT - 40, _COUNT, 20))} {node} kernel: EXT4-fs error (device dm-1): ext4_lookup:1855: inode #2: comm pveproxy: iget: checksum invalid"
    last = int(query.get('lastentries', '0')) or count
    return ['s=0;i=1;b=0;m=0;t=0;x=0'] + lines[-last:] + ['s=0;i=2;b=0;m=0;t=1;x=0']


@route('GET', r'/nodes/([^/]+)(?:/(?:qemu|lxc)/\d+)?/firewall/log')
def firewall_log(m, query, body):
    lines = [f"0 5 PVEFW-HOST-IN {time.strftime('%d/%b/%Y:%H:%M:%S', _stamp(i, _COUNT, 7))} +0900 policy DROP: IN=vmbr0 "
             f"SRC=192.168.10.{i % 200 + 2} DST=192.168.10.11 LEN=52 PROTO=TCP SPT={40000 + i} DPT={(22, 445, 3389)[i % 3]}"
             for i in range(_COUNT)]
    return _page(lines, query)


@route('GET', r'/nodes/([^/]+)/ceph/log')
def ceph_log(m, query, body):
    lines = [f"{time.strftime('%Y-%m-%dT%H:%M:%S', _stamp(i, _COUNT, 5))}.123 mgr.pve1 (mgr.14125) {5000 + i} : cluster [DBG] "
             f"pgmap v{5000 + i}: 128 pgs: 128 active+clean; 420 GiB data" for i in range(_COUNT)]
    lines[-1] = time.strftime('%Y-%m-%dT%H:%M:%S', time.localtime(_NOW)) + '.456 mon.pve1 (mon.0) 912 : cluster [WRN] Health check failed: 1 osds down (OSD_DOWN)'
    return _page(lines, query)
