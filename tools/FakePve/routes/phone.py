# 휴대폰 목록·상세 검사(check:phone)용 — 작업 멈추기, 일시정지·최대 절전, 게스트 삭제·변환·이전, 문제 만들기.
#   /__fake/phone?offline=pve2     그 노드를 꺼진 것으로(online=pve2 면 다시 켜진 것으로)
#   /__fake/phone?full=local-lvm   그 스토리지를 97% 로
#   /__fake/phone?backup=200       이 앱이 시작하지 않은 긴 백업이 그 게스트에서 도는 것으로
#   /__fake/phone?gone=102         다른 곳에서 그 게스트를 지운 것으로(back=1 이면 되돌린다)
import time


def _guest(vmid):
    return next(g for g in STATE.GUESTS if g['vmid'] == int(vmid))


def _start(node, kind, vmid, apply, ms=1500):
    """작업 하나를 시작한다 — 끝나면 apply 를 부른다."""
    u = STATE.upid(node, kind, vmid)
    row = dict(upid=u, node=node, type=kind, id=str(vmid), user='root@pam', starttime=int(time.time()), status=None)

    def done():
        apply()
        row['status'] = STATE.PENDING[u]['exit']
        row['endtime'] = int(time.time())

    STATE.PENDING[u] = dict(start=time.time(), done=time.time() + ms / 1000, apply=done, exit='OK')
    STATE.TASKS.insert(0, row)
    return u


@route('DELETE', r'/nodes/([^/]+)/tasks/(.+)')
def stop_task(m, query, body):
    task = STATE.PENDING[m.group(2)]
    row = next(t for t in STATE.TASKS if t['upid'] == m.group(2))
    row['status'] = task['exit'] = 'received interrupt'
    row['endtime'] = int(time.time())
    task.update(done=0, applied=True)  # 게스트에는 아무 일도 하지 않고 끝난다
    return None


@route('POST', r'/nodes/([^/]+)/qemu/(\d+)/status/suspend')
def suspend(m, query, body):
    guest = _guest(m.group(2))
    if body.get('todisk') == '1':
        return _start(m.group(1), 'qmsuspend', guest['vmid'], lambda: guest.update(status='stopped', qmp='stopped', uptime=0, cpu=0, mem=0))
    return _start(m.group(1), 'qmpause', guest['vmid'], lambda: guest.update(status='paused', qmp='paused'))


@route('GET', r'/__fake/phone')
def phone(m, query, body):
    if 'offline' in query:
        next(n for n in STATE.NODES if n['node'] == query['offline']).update(status='offline', uptime=0)
        for guest in STATE.GUESTS:
            if guest['node'] == query['offline']:
                guest.update(status='unknown', before=guest['status'])
    if 'online' in query:
        next(n for n in STATE.NODES if n['node'] == query['online']).update(status='online', uptime=60)
        for guest in STATE.GUESTS:
            if guest['node'] == query['online']:
                guest['status'] = guest.pop('before')
    if 'full' in query:
        storage = next(s for s in STATE.STOR if s['storage'] == query['full'])
        storage['disk'] = storage['maxdisk'] * 97 // 100
    if 'backup' in query:
        guest = _guest(query['backup'])
        _start(guest['node'], 'vzdump', guest['vmid'], lambda: None, 3_600_000)
    if 'gone' in query:
        STATE.GONE = _guest(query['gone'])
        STATE.GUESTS.remove(STATE.GONE)
    if 'back' in query:
        STATE.GUESTS.append(STATE.GONE)
    return True
