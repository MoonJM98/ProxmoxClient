# 공통·데이터센터 검사용 — 다른 파일의 답에 빠진 값(digest 등)을 채운다.
#   stale=1            읽은 뒤에 다른 사람이 설정을 바꾼 것처럼 거절한다(access2.py 와 같다)
#   standalone=1       클러스터가 아닌 노드 하나(만들면 클러스터가 된다)   join_fail=1  가입 정보를 읽을 수 없다


def _access(name):
    return shared('GET', '/cluster/sdn/route-maps/entries', name)


# ---------------------------------------------------------------- 데이터센터 방화벽의 별칭·IP 집합·보안 그룹 — 줄마다 digest 를 주고 바꾼 것을 기억한다
_firewall = {}


def _firewall_rows(kind):
    if kind not in _firewall:
        _firewall[kind] = answer('GET', '/cluster/firewall/' + kind, skip=lambda fn: fn.__globals__ is globals())
    return _firewall[kind]


@front('GET', r'/cluster/firewall/(aliases|groups|ipset(?:/[^/]+)?)')
def firewall_objects(m, query, body):
    rows = _firewall_rows(m[1])
    return [dict(row, digest=_access('digest_of')(rows)) for row in rows]


@front('PUT', r'/cluster/firewall/(aliases|ipset/[^/]+)/(.+)')
def firewall_change(m, query, body):
    rows = _firewall_rows(m[1])
    _access('check')(body.pop('digest', None), rows)
    key = 'name' if m[1] == 'aliases' else 'cidr'
    row = next(row for row in rows if row[key] == m[2])
    row.update({k: v for k, v in body.items() if k != 'rename'}, **{key: body.get('rename', m[2])})


# 만들기와 바꾸기가 같은 요청이다 — rename 은 옛 이름
@front('POST', r'/cluster/firewall/(ipset|groups)')
def firewall_save(m, query, body):
    rows, digest, old = _firewall_rows(m[1]), body.pop('digest', None), body.pop('rename', None)
    if old is None:
        rows.append(body)
        return
    _access('check')(digest, rows)
    next(row for row in rows if old in (row.get('name'), row.get('group'))).update(body)


# ---------------------------------------------------------------- SDN 라우팅 — 접두사 목록은 verbose=1 일 때만 digest 를 준다
@front('GET', r'/cluster/sdn/prefix-lists')
def prefix_lists(m, query, body):
    if query.get('verbose') != '1':
        return answer('GET', m.string, query, body)
    lists = _access('_config')['prefix-lists']
    return [dict(id=name, entries=item['entries'], digest=_access('digest_of')(lists)) for name, item in lists.items()]


@front('PUT', r'/cluster/sdn/(prefix-lists|route-maps)/.+')
def routing_change(m, query, body):
    _access('check')(body.pop('digest', None), _access('_config')[m[1]])
    return answer('PUT', m.string, query, body)


# ---------------------------------------------------------------- 인증 영역
@front('PUT', r'/access/domains/([^/]+)')
def realm_change(m, query, body):
    if body.get('digest') and _access('flag')('stale') == '1':
        raise STATE.PveError(500, _access('_STALE'))
    return answer('PUT', m.string, query, body)


# ---------------------------------------------------------------- 권한 — 준 것을 기억한다
_granted = []


@front('GET', r'/access/acl')
def acl_list(m, query, body):
    return answer('GET', m.string, query, body) + _granted


@front('PUT', r'/access/acl')
def acl_change(m, query, body):
    kind = next(k for k in ('users', 'groups', 'tokens') if k in body)
    row = dict(path=body['path'], type=kind[:-1], ugid=body[kind], roleid=body['roles'])
    _granted[:] = [r for r in _granted if any(r[k] != row[k] for k in row)]
    if body.get('delete') != '1':
        _granted.append(dict(row, propagate=int(body.get('propagate', 1))))


# ---------------------------------------------------------------- SDN 상태 — sdn_fabric=1 이면 PVE 9.1 처럼 패브릭도, 유형과 함께 준다
@front('GET', r'/cluster/resources')
def resources(m, query, body):
    rows = answer('GET', m.string, query, body)
    if STATE.STATE_FLAGS.get('sdn_fabric') != '1':
        return rows
    kinds = {'prod': 'vlan', 'dev': 'simple'}
    return [dict(row, **{'zone-type': kinds[row['network']]}) if row['type'] == 'network' else row for row in rows] + [
        {'id': f'network/{node}/fabric/fab1', 'type': 'network', 'network-type': 'fabric', 'network': 'fab1', 'protocol': 'openfabric',
         'node': node, 'status': status} for node, status in (('pve1', 'ok'), ('pve2', 'not ok'))]


# ---------------------------------------------------------------- 자원 매핑 — check-node 를 주면 그 노드의 실제 장치와 견준다(node_off 인 노드는 답하지 않는다)
def _mapping_check(kind, row, node):
    entries = [dict(p.split('=', 1) for p in e.split(',')) for e in row['map']]
    entries = [e for e in entries if e['node'] == node]
    if not entries:
        return [dict(severity='warning', message=f'No mapping for node {node}.')]
    found = []
    for e in entries:
        if kind == 'dir':
            found.append('' if e['path'].startswith('/mnt/') else f"Path {e['path']} does not exist")
        elif kind == 'usb':
            devices = {f"{d['vendid']}:{d['prodid']}" for d in answer('GET', f'/nodes/{node}/hardware/usb', {}, {})}
            found.append('' if e['id'] in devices else f"usb device '{e['id']}' not found")
        else:
            devices = {d['id']: f"{d['vendor']}:{d['device']}".replace('0x', '') for d in answer('GET', f'/nodes/{node}/hardware/pci', {}, {})}
            real = devices.get(e['path'])
            found.append(f"pci device '{e['path']}' not found" if real is None else
                         '' if real == e['id'] else f"'id' does not match for '{row['id']}' ({real} != {e['id']})")
    return [dict(severity='error', message=f'Invalid configuration: {text}\n') for text in found if text]


@front('GET', r'/cluster/mapping/(pci|usb|dir)')
def mappings(m, query, body):
    rows, node = answer('GET', m.string, query, body), query.get('check-node')
    if node is None:
        return rows
    if STATE.STATE_FLAGS.get('node_off') == node:
        raise STATE.PveError(595, 'No route to host')
    return [dict(row, **{'errors' if m[1] == 'usb' else 'checks': _mapping_check(m[1], row, node)}) for row in rows]


# ---------------------------------------------------------------- 클러스터 설정
_cluster = {'name': 'pve-lab', 'version': '3'}


def _is_standalone():
    return STATE.STATE_FLAGS.get('standalone') == '1'


@front('GET', r'/cluster/config/nodes')
def cluster_nodes(m, query, body):
    return [] if _is_standalone() else answer('GET', m.string, query, body)


@front('GET', r'/cluster/config/join')
def cluster_join_info(m, query, body):
    if STATE.STATE_FLAGS.get('join_fail') == '1':
        raise STATE.PveError(403, 'Permission check failed (/, Sys.Audit)')
    if _is_standalone():
        raise STATE.PveError(424, 'node is not in a cluster, no join info available!')
    nodes = [dict(n, pve_addr=n['ring0_addr'], pve_fp=':'.join(['AB'] * 32)) for n in answer('GET', '/cluster/config/nodes')]
    return dict(nodelist=nodes, preferred_node='pve1', config_digest='c1', totem=dict(
        cluster_name=_cluster['name'], config_version=_cluster['version'], interface={'0': {'linknumber': '0'}}, version='2', secauth='on'))


@front('POST', r'/cluster/config')
def cluster_create(m, query, body):
    _cluster.update(name=body['clustername'], version='1')
    STATE.STATE_FLAGS['standalone'] = '0'
    return _access('_sdn_task')('clustercreate')
