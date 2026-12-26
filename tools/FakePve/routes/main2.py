# PC 메인 화면과 탐색(check:navigation) 검사용
#   /__fake/main2?vmid=100&lock=backup&hastate=error   그 게스트의 잠금·HA 상태(빈 값이면 지운다)
#   /__fake/main2?vmid=102&tags=dev                    그 게스트의 태그
#   /__fake/main2?vmid=101&cpu=0.47                    그 게스트의 CPU 사용률
#   /__fake/main2?vmid=101&node=pve2                   그 게스트가 옮겨 간 노드
#   /__fake/main2?bulk=0                               /__fake/set?extra_guests=N 으로 더한 게스트를 치운다
#   /__fake/main2?running=100,200                      다른 곳에서 시작한 백업이 그 게스트들에서 도는 것으로(빈 값이면 모두 끝낸다).
#                                                      kind=vncproxy 를 붙이면 백업 대신 그 작업,
#                                                      result=job errors 를 붙이면 앞의 것이 그 결과로 끝난다
#   /__fake/main2?pools=1                              풀(prod: 100·200, dev: 102)과 pve1 에서도 보이는 공유 저장소 nas(0 이면 되돌린다)
import time

# 호스트가 실제로 내준 메모리(PVE 9) — 한 대만 알려 준다
next(g for g in STATE.GUESTS if g['vmid'] == 101)['memhost'] = 13_743_895_347

_RUNNING = []
_POOLS = {'prod': (100, 200), 'dev': (102,)}
_EXTRA = []


# 전체 목록에 줄을 더한다
@front('GET', r'/cluster/resources')
def resources(m, query, body):
    return answer('GET', m.string, query, body) + [r for r in _EXTRA if query.get('type', r['type']) == r['type']]


def _guest(vmid):
    return next(g for g in STATE.GUESTS if g['vmid'] == int(vmid))


@route('GET', r'/__fake/main2')
def main2(m, query, body):
    if 'tags' in query:
        _guest(query['vmid'])['tags'] = query['tags']
    elif 'cpu' in query:
        _guest(query['vmid'])['cpu'] = float(query['cpu'])
    elif 'node' in query:
        _guest(query['vmid'])['node'] = query['node']
    elif 'vmid' in query:
        guest = _guest(query['vmid'])
        for key in ('lock', 'hastate'):
            if key in query: guest[key] = query[key]
            else: guest.pop(key, None)
    if 'running' in query:
        while _RUNNING: _RUNNING.pop().update(status=query.get('result', 'OK'), endtime=int(time.time()))
        kind = query.get('kind', 'vzdump')
        for vmid in filter(None, query['running'].split(',')):
            node = _guest(vmid)['node']
            _RUNNING.append(dict(upid=STATE.upid(node, kind, vmid, 'backup@pve'), node=node, type=kind, id=vmid,
                                 user='backup@pve', starttime=int(time.time()) - 95, status=None))
            STATE.TASKS.insert(0, _RUNNING[-1])
    if 'bulk' in query: # 더한 게스트(extra_guests)를 치운다
        STATE.GUESTS[:] = [g for g in STATE.GUESTS if not g['name'].startswith('bulk-')]
    if 'pools' in query:
        _EXTRA.clear()
        nas = next(s for s in STATE.STOR if s['storage'] == 'nas')
        nas.pop('shared', None)
        for guest in STATE.GUESTS: guest.pop('pool', None)
        if query['pools'] == '1':
            nas['shared'] = 1
            _EXTRA.append(dict(nas, id='storage/pve1/nas', node='pve1'))
            for pool, members in _POOLS.items():
                _EXTRA.append(dict(id='/pool/' + pool, type='pool', pool=pool, status='ok'))
                for vmid in members: _guest(vmid)['pool'] = pool
    return True


# 다른 곳에서 시작한 백업도 끝나기 전에는 도는 중이라고 답한다
@route('GET', r'/nodes/[^/]+/tasks/([^/]+:backup@pve:)/status')
def running_status(m, query, body):
    running = any(t['upid'] == m[1] for t in _RUNNING)
    return dict(dict(status='running') if running else dict(status='stopped', exitstatus='OK'),
                upid=m[1], starttime=int(m[1].split(':')[4], 16))


def _powered(vmid, action):
    if action == 'start' and _guest(vmid).get('lock') == 'suspended': del _guest(vmid)['lock']


STATE.ON_POWER.append(_powered)
