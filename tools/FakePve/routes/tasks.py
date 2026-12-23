# 노드 작업 — 실서버처럼 조건(source·errors·typefilter·userfilter·since·until·vmid)으로 거르고 전체 개수(total)를 준다.
#   tasks_down=노드   그 노드의 작업 목록은 응답하지 않는 것처럼 거절한다
import re
import time

_DAY = 86400
_LAST = int(time.time()) - 10 * 3600  # 열 시간 전의 백업이 가장 최근 것
# guest_tabs.py 의 목록(도는 백업 하나 + 이번에 시작한 작업들) — 여기에 지난 작업을 더한다
_recent = next(fn for method, rx, fn in STATE.ROUTES if method == 'GET' and rx.fullmatch('/nodes/pve1/tasks'))


def _done(node, kind, user, start, seconds, status):
    return {'upid': f'UPID:{node}:0000B1C2:0012C3D4:{start:08X}:{kind}::{user}:', 'node': node, 'type': kind, 'id': '',
            'user': user, 'starttime': start, 'endtime': start + seconds, 'status': status}


def _old(node):
    """날마다 백업(일주일에 한 번 실패·경고)과 세 시간 뒤 패키지 목록 갱신 — 최근 것부터"""
    for day in range(90):
        start = _LAST - day * _DAY
        yield _done(node, 'aptupdate', 'root@pam', start + 3 * 3600, 12, 'OK')
        yield _done(node, 'vzdump', 'backup@pve', start, 1500 + day,
                    {0: 'job errors', 3: 'WARNINGS: 2'}.get(day % 7, 'OK'))


def node_tasks(m, query, body):
    node = m.group(1)
    if STATE.STATE_FLAGS.get('tasks_down') == node:
        raise STATE.PveError(595, 'No route to host')
    rows = _recent(m, {}, body) + list(_old(node))
    running = [dict(row, status='RUNNING') for row in rows if not row.get('endtime')]
    source = query.get('source', 'archive')
    rows = (running if source != 'archive' else []) + ([r for r in rows if r.get('endtime')] if source != 'active' else [])
    tests = {
        'errors': lambda r, v: v != '1' or r['status'] != 'OK',
        'typefilter': lambda r, v: r['type'] == v,
        'userfilter': lambda r, v: v.lower() in r['user'].lower(),
        'since': lambda r, v: r['starttime'] >= int(v),
        'until': lambda r, v: r['starttime'] <= int(v),
        'vmid': lambda r, v: str(r['id']) == v,
    }
    for name, passes in tests.items():
        if name in query:
            rows = [r for r in rows if passes(r, query[name])]
    start = int(query.get('start', '0'))
    return STATE.Page(rows[start:start + int(query.get('limit', '50'))], len(rows))


STATE.ROUTES.insert(0, ('GET', re.compile(r'/nodes/([^/]+)/tasks'), node_tasks))


# 작업 멈추기 — 실서버처럼 신호로 끊긴 작업은 "interrupted by signal" 로 끝난다.
@route('DELETE', r'/nodes/([^/]+)/tasks/([^/]+)')
def task_stop(m, query, body):
    task = STATE.PENDING.get(m.group(2))
    if task and time.time() < task['done']:
        task.update(done=0, exit='interrupted by signal', applied=True)
        for row in STATE.TASKS:
            if row['upid'] == m.group(2):
                row.update(status='interrupted by signal', endtime=int(time.time()))
    return None
