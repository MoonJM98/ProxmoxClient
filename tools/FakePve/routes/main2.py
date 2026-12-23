# PC 메인 화면과 탐색(check:navigation) 검사용
#   /__fake/main2?vmid=100&lock=backup&hastate=error   그 게스트의 잠금·HA 상태(빈 값이면 지운다)
#   /__fake/main2?vmid=102&tags=dev                    그 게스트의 태그
#   /__fake/main2?vmid=101&cpu=0.47                    그 게스트의 CPU 사용률
#   /__fake/main2?vmid=101&node=pve2                   그 게스트가 옮겨 간 노드
#   /__fake/main2?bulk=0                               /__fake/set?extra_guests=N 으로 더한 게스트를 치운다
#   /__fake/main2?running=100,200                      다른 곳에서 시작한 백업이 그 게스트들에서 도는 것으로(빈 값이면 모두 끝낸다)
#   /__fake/main2?pools=1                              풀(prod: 100·200, dev: 102)과 pve1 에서도 보이는 공유 저장소 nas(0 이면 되돌린다)
import time

# 호스트가 실제로 내준 메모리(PVE 9) — 한 대만 알려 준다
next(g for g in STATE.GUESTS if g['vmid'] == 101)['memhost'] = 13_743_895_347

_RUNNING = []
_POOLS = {'prod': (100, 200), 'dev': (102,)}
_EXTRA = []


# 전체 목록에 줄을 더한다 — 앞에 끼운 resources(desktop_main.py)가 이 경로를 찾아 부른다
def _with_extra(inner):
    def rows(m, query, body):
        return inner(m, query, body) + [r for r in _EXTRA if query.get('type', r['type']) == r['type']]
    return rows


_at = next(i for i, route_ in enumerate(STATE.ROUTES) if route_[2].__name__ == 'cluster_resources')
STATE.ROUTES[_at] = (*STATE.ROUTES[_at][:2], _with_extra(STATE.ROUTES[_at][2]))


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
        while _RUNNING: _RUNNING.pop().update(status='OK', endtime=int(time.time()))
        for vmid in filter(None, query['running'].split(',')):
            node = _guest(vmid)['node']
            _RUNNING.append(dict(upid=STATE.upid(node, 'vzdump', vmid, 'backup@pve'), node=node, type='vzdump', id=vmid,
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


# 스냅숏을 찍을 수 있는 구성인가 — CT 200 은 스냅숏을 모르는 저장소에 있다
@route('GET', r'/nodes/([^/]+)/(qemu|lxc)/(\d+)/feature')
def feature(m, query, body):
    return dict(hasFeature=0 if m.group(3) == '200' else 1, nodes=['pve1', 'pve2'])


# 풀의 구성원(8.1 부터는 /pools?poolid=)
def _pool_members(inner):
    def pools(m, query, body):
        if 'poolid' not in query: return inner(m, query, body)
        return [dict(p, members=[g for g in STATE.GUESTS if g['vmid'] in _POOLS.get(p['poolid'], ())])
                for p in inner(m, {}, body) if p['poolid'] == query['poolid']]
    return pools


_at = next(i for i, route_ in enumerate(STATE.ROUTES) if route_[0] == 'GET' and route_[1].fullmatch('/pools'))
STATE.ROUTES[_at] = (*STATE.ROUTES[_at][:2], _pool_members(STATE.ROUTES[_at][2]))


# 데이터센터의 태그 모양 — 처음에는 정하지 않은 것으로(서버 기본값), PUT 으로 바꾸면 그 값으로
_TAG_STYLE = {}


def _with_tag_style(inner):
    def options(m, query, body):
        return {**inner(m, query, body), 'tag-style': _TAG_STYLE}
    return options


_at = next(i for i, route_ in enumerate(STATE.ROUTES) if route_[0] == 'GET' and route_[1].fullmatch('/cluster/options'))
STATE.ROUTES[_at] = (*STATE.ROUTES[_at][:2], _with_tag_style(STATE.ROUTES[_at][2]))


@route('PUT', r'/cluster/options')
def put_options(m, query, body):
    if 'tag-style' in body:
        _TAG_STYLE.clear()
        _TAG_STYLE.update(part.split('=', 1) for part in body['tag-style'].split(','))
    if 'tag-style' in body.get('delete', '').split(','): _TAG_STYLE.clear()


def _powered(vmid, action):
    if action == 'start' and _guest(vmid).get('lock') == 'suspended': del _guest(vmid)['lock']


STATE.ON_POWER.append(_powered)
