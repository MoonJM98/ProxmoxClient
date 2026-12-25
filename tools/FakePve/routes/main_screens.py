# 메인 화면(클러스터·작업 로그·연결) 검사용 — 실행 중에 /__fake/set?키=값 으로 서버 동작을 바꾼다.
#   tasklog_delay_ms  작업 로그 응답 지연(느린 서버에서 새로 고침이 겹치는지)
#   tasklog_lines     작업 로그 줄 수(기본 3 — 예전과 같은 세 줄)
#   tasks_forbidden   1 이면 /cluster/tasks 를 403 으로 거부(권한 없음)
#   tasks_late        1 이면 그때부터 0 으로 되돌릴 때까지 /cluster/tasks 가 바뀌지 않는다(실서버의 목록은 몇 초 늦다)
#   task_unreadable   1 이면 작업의 결과를 읽지 못한다(fake_pve.py 가 읽는다)
#   ticket_delay_ms   로그인(/access/ticket) 지연 — 연결 취소 검사(fake_pve.py 가 읽는다)
#   extra_guests      게스트 N 개를 더한다(긴 목록 가상화 검사)
#   power_fail        이 VMID(쉼표로 여러 개)의 전원 작업을 실패로 끝낸다(fake_pve.py 가 읽는다)
#   stop_answer_ms    강제 정지 요청의 답이 늦는 시간(ms) — 작업 번호를 받기 전에 떠나는 검사
#   stop_warn         이 VMID 의 강제 정지를 경고 하나와 함께 끝낸다(꺼지기는 한다)
#   power_ms          전원 작업이 걸리는 시간(ms, 기본 1500 — fake_pve.py 가 읽는다)
import copy
import time

FLAGS = {}
_LATE = []


@route('GET', r'/__fake/set')
def fake_set(m, query, body):
    for key, value in query.items():
        if key == 'extra_guests':
            base = 5000
            for i in range(int(value)):
                vmid = base + i
                STATE.GUESTS.append(dict(id=f'qemu/{vmid}', type='qemu', vmid=vmid, name=f'bulk-{vmid}', node='pve1',
                                         status='stopped', cpu=0, maxcpu=1, mem=0, maxmem=1_073_741_824, disk=0,
                                         maxdisk=10_737_418_240, netin=0, netout=0, uptime=0, template=0))
        else:
            if key == 'tasks_late':
                _LATE[:] = copy.deepcopy(STATE.TASKS)
            FLAGS[key] = value
            STATE.STATE_FLAGS[key] = value
    return True


# /__fake/guest?vmid=100&status=io-error — 켜진 채 멈춘 VM(목록과 실시간 상태가 함께 바뀐다)
@route('GET', r'/__fake/guest')
def fake_guest(m, query, body):
    guest = next(g for g in STATE.GUESTS if g['vmid'] == int(query['vmid']))
    guest.update(status=query['status'], qmp=query['status'])
    return True


@route('GET', r'/cluster/tasks')
def cluster_tasks(m, query, body):
    if FLAGS.get('tasks_forbidden') == '1':
        return STATE.Status(403, None)
    return _LATE if FLAGS.get('tasks_late') == '1' else STATE.TASKS


_FIXED = ['starting task', 'doing things...', 'TASK OK']


@route('GET', r'/nodes/(\w+)/tasks/([^/]+)/log')
def task_log(m, query, body):
    task = STATE.PENDING.get(m[2])
    fixed = _FIXED[:-1] if task and time.time() < task['done'] else _FIXED  # 마지막 줄은 끝날 때 적힌다
    delay = int(FLAGS.get('tasklog_delay_ms', '0'))
    if delay:
        time.sleep(delay / 1000)
    count = int(FLAGS.get('tasklog_lines', '3'))
    lines = fixed if count == 3 else [f'line {n:05d}' for n in range(1, count + 1)] or ['no content']  # 실서버도 한 줄도 없으면 이렇게 준다
    start = int(query.get('start', '0'))
    limit = int(query.get('limit', '50'))
    return [dict(n=start + i + 1, t=t) for i, t in enumerate(lines[start:start + limit])]
