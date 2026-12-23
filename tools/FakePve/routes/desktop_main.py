# PC 메인 화면 검사용 — /__fake/set?키=값 으로 서버 동작을 바꾼다(창구는 main_screens.py).
#   resources_fail      1 이면 /cluster/resources 를 거절한다(연결 끊김 표시)
#   resources_delay_ms  그 응답을 늦춘다(첫 목록을 읽기 전 모습)
#   resources_empty     1 이면 게스트가 하나도 없는 서버
#   guest_cpu           "200:0.99" 이면 그 게스트의 CPU 사용률을 바꾼다
#   wake_fail           1 이면 노드 깨우기를 거절한다
#   trouble             1 이면 꺼진 노드 · 바쁜 노드와 게스트 · 가득 찬 스토리지를 더한다(문제 목록, 80/90% 색)
# 도는 작업 멈추기(DELETE …/tasks/{upid})도 여기 있다 — 실서버처럼 종료가 도는 동안의 강제 정지는 잠금에 막힌다.
import re
import time

GB = 1_000_000_000
TROUBLE = [
    dict(id='node/pve3', type='node', node='pve3', status='offline', maxcpu=0, maxmem=0, maxdisk=0, level=''),
    dict(id='storage/pve1/backup', type='storage', storage='backup', node='pve1', plugintype='pbs', content='backup',
         disk=1920 * GB, maxdisk=2000 * GB, status='available'),
    dict(id='storage/pve3/local', type='storage', storage='local', node='pve3', plugintype='dir',
         content='iso,vztmpl,backup', disk=0, maxdisk=0, status='unknown'),
]


def flag(key):
    return STATE.STATE_FLAGS.get(key) == '1'


# 맨 앞에 끼워 두고, 다른 경로 파일이 주는 목록에 위 값만 덧씌운다
def resources(m, query, body):
    time.sleep(int(STATE.STATE_FLAGS.get('resources_delay_ms', '0')) / 1000)
    if flag('resources_fail'):
        raise STATE.PveError(500, 'unable to read cluster state')
    rows = next(fn for method, rx, fn in STATE.ROUTES
                if method == 'GET' and fn is not resources and rx.fullmatch(m.string))(m, query, body)
    if flag('resources_empty'):
        rows = [r for r in rows if r['type'] not in ('qemu', 'lxc')]
    vmid, _, cpu = STATE.STATE_FLAGS.get('guest_cpu', '').partition(':')
    rows = [dict(r, cpu=float(cpu)) if str(r.get('vmid')) == vmid else r for r in rows]
    if flag('trouble'):
        busy = {'node/pve2': (0.91, 0.94), 'qemu/101': (0.93, 0.85)}
        rows = [dict(r, cpu=busy[r['id']][0], mem=int(r['maxmem'] * busy[r['id']][1]))
                if r.get('id') in busy and r['status'] in ('online', 'running') else r for r in rows]
        rows += [r for r in TROUBLE if query.get('type', r['type']) == r['type']]
    return rows


STATE.ROUTES.insert(0, ('GET', re.compile(r'/cluster/resources'), resources))


@route('GET', r'/nodes/pve1/qemu/101/config')
def config_with_note(m, query, body):
    return dict(name='db-01', ostype='l26', cores='8', memory='16384', scsi0='local-lvm:vm-101-disk-0,size=100G',
                net0='virtio=BC:24:11:AA:BB:DD,bridge=vmbr0', description='운영 DB — 밤 2시에 백업\n담당: 인프라팀', digest='ghi')


@route('GET', r'/nodes/pve3/rrddata')
def offline_node(m, query, body):
    raise STATE.PveError(595, 'No route to host')


@route('POST', r'/nodes/(\w+)/wakeonlan')
def wake(m, query, body):
    if flag('wake_fail'):
        raise STATE.PveError(500, f"no WoL MAC address defined for node '{m[1]}'")
    return 'AA:BB:CC:DD:EE:03'


def running(vmid):
    """이 게스트에서 도는 종료·재부팅 작업."""
    return [t for t in STATE.TASKS if t['id'] == str(vmid) and t['status'] is None
            and t['type'].endswith(('shutdown', 'reboot')) and time.time() < STATE.PENDING[t['upid']]['done']]


@route('DELETE', r'/nodes/(\w+)/tasks/([^/]+)')
def stop_task(m, query, body):
    for task in STATE.TASKS:
        if task['upid'] == m[2] and task['status'] is None:
            task.update(status='interrupted by signal', endtime=int(time.time()))
            STATE.PENDING[m[2]].update(done=0, applied=True, exit=task['status'])


@route('POST', r'/nodes/(\w+)/(qemu|lxc)/(\d+)/status/stop')
def stop_guest(m, query, body):
    guest = next(g for g in STATE.GUESTS if g['vmid'] == int(m[3]))
    kind = 'qmstop' if m[2] == 'qemu' else 'vzstop'
    upid = STATE.upid(m[1], kind, m[3])
    result = f"can't lock file '/var/lock/qemu-server/lock-{m[3]}.conf' - got timeout" if running(m[3]) \
        else 'ERROR: stop failed' if m[3] in STATE.STATE_FLAGS.get('power_fail', '').split(',') else 'OK'
    row = dict(upid=upid, node=m[1], type=kind, id=m[3], user='root@pam', starttime=int(time.time()), status=None)

    def apply():
        if result == 'OK':
            guest.update(status='stopped', qmp='stopped', uptime=0, cpu=0, mem=0)
        row.update(status=result, endtime=int(time.time()))

    wait = int(STATE.STATE_FLAGS.get('stop_ms', '500')) / 1000
    STATE.PENDING[upid] = dict(start=time.time(), done=time.time() + wait, apply=apply, exit=result)
    STATE.TASKS.insert(0, row)
    return upid
