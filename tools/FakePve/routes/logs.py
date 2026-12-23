# 로그 — 파일 로그(방화벽·Ceph·복제)는 실서버처럼 앞에서부터 start·limit 만큼 주고 전체 줄 수(total)를 붙인다.
# 시스템 로그(journal)는 커서로 이어 읽는다: 9.3 전에는 글자 목록(첫 줄과 끝 줄이 커서), 9.3 부터 structured=1 이면 나눈 값.
# /__fake/set 으로: syslog_extra=N 새 줄 N 개, fw_log_extra=N 방화벽 새 줄, fw_log_rotated=N 돌려 써 N 줄만 남은 방화벽 로그,
# fw_log_quiet=1 막은 기록이 드문 방화벽 로그, fw_log_fail=1 읽지 못하는 방화벽 로그, fw_log_delay_ms=N 늦게 답한다,
# syslog_hold=all 비울 때까지 시스템 로그에 답하지 않는다, syslog_hold=4 이면 그 등급으로 거른 것만.
import fnmatch
import os
import time

_COUNT = 1200
_NOW = int(time.time())

_ASKED = {}  # 마지막으로 받은 조건 — /__fake/log_query 로 본다
_READS = [0]  # 로그를 청한 횟수 — /__fake/log_reads


def _flag(key):
    return int(STATE.STATE_FLAGS.get(key, '0'))


def _ask(query):
    _READS[0] += 1
    _ASKED.clear()
    _ASKED.update(query)


@route('GET', r'/__fake/log_query')
def log_query(m, query, body):
    return _ASKED


@route('GET', r'/__fake/log_reads')
def log_reads(m, query, body):
    return {'count': _READS[0]}


def _page(lines, query):
    start, limit = int(query.get('start', '0')), int(query.get('limit', '50'))
    return STATE.Page([dict(n=start + i + 1, t=t) for i, t in enumerate(lines[start:start + limit])], len(lines))


def _stamp(i, count, step):
    return time.localtime(_NOW - (count - i) * step)


# ---------------------------------------------------------------- 시스템 저널

_STRUCTURED_ONLY = ('structured', 'priority', 'service', 'unit', 'kernel', 'identifiers', 'units')


def _entries(node):
    """20초마다 하나 — 가끔 경고(4)와 오류(3, 옛것은 두 줄짜리), 커널 오류 하나."""
    kinds = [('pvestatd', 1011, 6, 'status update time (0.412 seconds)'),
             ('pvedaemon', 1234, 6, f'<root@pam> starting task UPID:{node}:0000A1B2:0012C3D4:qmstart:100:root@pam:'),
             ('pveproxy', 2201, 7, 'worker 2202 started'), ('CRON', 3301, 6, '(root) CMD (/usr/sbin/pvesr)')]
    for i in range(_COUNT + _flag('syslog_extra')):
        id, pid, priority, text = kinds[i % 4]
        unit = 'cron.service' if id == 'CRON' else id + '.service'
        if i % 100 == 48:
            priority, text = 4, 'storage \'nas\' is not online'
        if i % 300 == 52:
            priority, text = 3, 'command timed out' + ('\ncheck the network' if i < 700 else '')
        if i == _COUNT - 40:
            id, pid, unit, priority = 'kernel', None, None, 2
            text = 'EXT4-fs error (device dm-1): ext4_lookup:1855: inode #2: comm pveproxy: iget: checksum invalid'
        yield dict(i=i, at=_NOW - (_COUNT - i) * 20, id=id, pid=pid, unit=unit, p=priority, msg=text)


def _priorities(value):
    low, _, high = value.partition('..')
    return range(int(low), int(high) + 1) if high else range(int(low) + 1)


@route('GET', r'/nodes/([^/]+)/journal')
def journal(m, query, body):
    node = m.group(1)
    _ask(query)
    while STATE.STATE_FLAGS.get('syslog_hold') in ('all', query.get('priority', 'any')):
        time.sleep(0.05)
    version = STATE.STATE_FLAGS.get('pve_version') or os.environ.get('DC_CLUSTER_PVE_VERSION', '9.0.10')
    unknown = [key for key in _STRUCTURED_ONLY if key in query] if [int(v) for v in version.split('.')[:2]] < [9, 3] else []
    if unknown:
        raise STATE.PveError(400, 'Parameter verification failed.', {
            key: 'property is not defined in schema and the schema does not allow additional properties' for key in unknown})
    if 'lastentries' in query and ('since' in query or 'startcursor' in query):
        raise STATE.PveError(500, 'lastentries conflicts with a range')

    lines = list(_entries(node))
    units = sorted({line['unit'] for line in lines if line['unit']})
    if 'startcursor' in query:
        lines = [line for line in lines if line['i'] > _position(query['startcursor'])]
    if 'endcursor' in query:
        lines = [line for line in lines if line['i'] < _position(query['endcursor'])]
    if 'since' in query:
        lines = [line for line in lines if line['at'] >= int(query['since'])]
    if 'until' in query:
        lines = [line for line in lines if line['at'] <= int(query['until'])]
    if 'priority' in query:
        lines = [line for line in lines if line['p'] in _priorities(query['priority'])]
    if 'service' in query:
        lines = [line for line in lines if fnmatch.fnmatchcase(line['id'], query['service'])]
    if 'unit' in query:
        lines = [line for line in lines if (line['unit'] or '').removesuffix('.service') == query['unit'].removesuffix('.service')]
    if query.get('kernel') == '1':
        lines = [line for line in lines if line['id'] == 'kernel']
    if 'lastentries' in query:
        lines = lines[-int(query['lastentries']):]

    if query.get('structured') == '1':
        entries = [dict(t=line['at'] * 1_000_000, id=line['id'], msg=line['msg'], p=line['p'])
                   | ({'pid': line['pid']} if line['pid'] else {}) for line in lines]
        if lines:
            entries = [dict(ty='cursor', c=_cursor(lines[0])), dict(ty='host', h=node), *entries, dict(ty='cursor', c=_cursor(lines[-1]))]
        return entries + ([dict(ty='units', names=units)] if query.get('units') == '1' else [])
    return [_cursor(lines[0]), *(_text(node, line) for line in lines), _cursor(lines[-1])] if lines else []


@route('GET', r'/nodes/([^/]+)/syslog')
def syslog(m, query, body):
    """줄 번호로 나눠 준다 — 서비스로 거를 수 있다."""
    _ask(query)
    unit = query.get('service', '') + '.service'
    lines = [text.replace('\n', '\n    ') for text in (_text(m.group(1), line) for line in _entries(m.group(1)) if 'service' not in query or line['unit'] == unit)]
    return _page('\n'.join(lines).split('\n') if lines else ['no content'], query)


def _text(node, line):
    return (f"{time.strftime('%b %d %T', time.localtime(line['at']))} {node} {line['id']}"
            f"{'[%s]' % line['pid'] if line['pid'] else ''}: {line['msg']}")


def _cursor(line):
    return f"s=0;i={line['i']:x};b=0;m=0;t=0;x=0"


def _position(cursor):
    return int(cursor.split(';')[1][2:], 16)


# ---------------------------------------------------------------- 파일 로그

@route('GET', r'/nodes/([^/]+)(?:/(?:qemu|lxc)/\d+)?/firewall/log')
def firewall_log(m, query, body):
    _ask(query)
    time.sleep(_flag('fw_log_delay_ms') / 1000)
    if _flag('fw_log_fail'):
        raise STATE.PveError(500, "unable to open file - No such file or directory")
    count = _flag('fw_log_rotated') or _COUNT + _flag('fw_log_extra')
    lines = []
    for i in range(count):
        at = _stamp(i, _COUNT, 5)
        if int(query.get('since', '0')) <= time.mktime(at) <= int(query.get('until', '9999999999')):
            blocked = i % 600 == 7 if _flag('fw_log_quiet') else i % 5 != 0
            lines.append(f"0 {5 if blocked else 6} PVEFW-HOST-IN {time.strftime('%d/%b/%Y:%H:%M:%S', at)} +0900 "
                         f"{'policy DROP' if blocked else 'ACCEPT'}: IN=vmbr0 "
                         f"SRC=192.168.10.{i % 200 + 2} DST=192.168.10.11 LEN=52 PROTO=TCP SPT={40000 + i} DPT={(22, 445, 3389)[i % 3]}")
    return _page(lines or ['no content'], query)


@route('GET', r'/nodes/([^/]+)/ceph/log')
def ceph_log(m, query, body):
    lines = [f"{time.strftime('%Y-%m-%dT%H:%M:%S', _stamp(i, _COUNT, 5))}.123 mgr.pve1 (mgr.14125) {5000 + i} : cluster [DBG] "
             f"pgmap v{5000 + i}: 128 pgs: 128 active+clean; 420 GiB data" for i in range(_COUNT)]
    lines[-1] = time.strftime('%Y-%m-%dT%H:%M:%S', time.localtime(_NOW)) + '.456 mon.pve1 (mon.0) 912 : cluster [WRN] Health check failed: 1 osds down (OSD_DOWN)'
    return _page(lines, query)
