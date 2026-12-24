# 권한·인증·방화벽·SDN 검사용 — 받은 값을 기억하고, 실서버처럼 정한 값만 돌려주며 digest 가 다르면 거절한다.
#   version=9.1.2      GET /version 의 버전
#   fw_unreadable=1    아래 방화벽의 옵션을 읽을 수 없다
#   fw_rule_error=1    둘째 규칙이 잘못됐다고 알린다
#   fw_no_macros=1     매크로 목록을 읽을 수 없다
#   old_realm=1        옛 방식(secure)으로 저장된 LDAP 영역 old-ldap 이 있다
#   odd_values=1       목록에 없는 값 — 백업 작업은 꺼진 저장소 archive 를 쓰고, crs 의 ha 는 dynamic 이다. 방화벽에는 옛 ICMP 규칙이 있다
#   privs=Sys.Audit,…  로그인한 사용자의 권한이 이것뿐이다
#   token_policy=1     토큰 정책 — 최대 90일·권한 분리·만료 늦추기 금지(short 면 최대 1시간)
#   tokens_denied=1    사용자 한 명의 토큰 목록을 볼 수 없다
#   tfa_locked=사용자    그 사용자의 TOTP 도 잠겼다
#   sdn_denied=1       SDN 적용 미리 보기를 볼 권한이 없다
#   sdn_delay_ms       SDN 적용 미리 보기의 답이 늦는 시간(ms)
#   sdn_more=1         QinQ 영역 svc 와 BGP·IS-IS 컨트롤러도 있다
#   stale=1            읽은 뒤에 다른 사람이 설정을 바꾼 것처럼 거절한다
import copy
import hashlib
import json
import time

_STALE = 'detected modified configuration - file changed by other user? Try again.\n'


def flag(key):
    """검사가 정한 값 — 0 은 끈 것이다(빈 값은 주소에서 사라져 되돌릴 수 없다)."""
    value = STATE.STATE_FLAGS.get(key, '')
    return '' if value == '0' else value


def digest_of(data):
    return hashlib.sha1(json.dumps(data, sort_keys=True).encode()).hexdigest()


def check(sent, data):
    """보낸 digest 가 지금 것과 다르면 거절한다(보내지 않으면 그냥 받는다 — 실서버와 같다)."""
    if sent and (sent != digest_of(data) or flag('stale') == '1'):
        raise STATE.PveError(500, _STALE)


@front('GET', r'/version')
def version(m, query, body):
    found = answer('GET', m.string, query, body)
    number = flag('version')
    return dict(found, version=number, release=number.rpartition('.')[0]) if number else found

# ---------------------------------------------------------------- 방화벽(노드 pve2 · 게스트 101 · VNet)
_FW = r'(/nodes/pve2/firewall|/nodes/\w+/qemu/101/firewall|/cluster/sdn/vnets/\w+/firewall)'
_options = {}


@route('GET', _FW + '/options')
def fw_options(m, query, body):
    if flag('fw_unreadable') == '1':
        raise STATE.PveError(500, 'unable to open file - Permission denied')
    options = _options.setdefault(m[1], {})
    return dict(options, digest=digest_of(options))


@route('PUT', _FW + '/options')
def fw_set_options(m, query, body):
    options = _options.setdefault(m[1], {})
    check(body.pop('digest', None), options)
    for key in body.pop('delete', '').split(','):
        options.pop(key, None)
    options.update(body)


# 규칙 — 실서버처럼 목록 전체의 digest 를 행마다 붙이고, 새 규칙은 맨 위에 넣는다
_RULES = [
    dict(type='in', action='ACCEPT', enable=1, macro='SSH', source='+dc/management', iface='vmbr0', log='nolog', comment='관리망에서 SSH'),
    dict(type='in', action='ACCEPT', enable=1, proto='tcp', dport='8006', source='192.168.10.0/24', comment='웹 관리 화면(사내에서만)'),
    dict(type='in', action='ACCEPT', enable=1, proto='igmp', comment='멀티캐스트'),
    dict(type='in', action='DROP', enable=1, proto='tcp', dport='22', log='info', comment='그 밖의 SSH 는 막기'),
    dict(type='group', action='monitoring', enable=1, comment='모니터링 에이전트'),
    dict(type='in', action='REJECT', enable=0, proto='tcp', dport='3306,33060,5432,6379,9200,27017', source='192.168.50.0/24,192.168.60.0/24',
         dest='192.168.10.12', comment='데이터베이스는 업무망에서 접속 금지 — 응용 서버만 통과'),
    dict(type='out', action='ACCEPT', enable=1, proto='udp', dport='53', sport='1024:65535', comment='DNS'),
]
_rules = {}


def _rules_of(base):
    return _rules.setdefault(base, [dict(r) for r in _RULES])


@route('GET', _FW + '/rules')
def fw_rules(m, query, body):
    rules = _rules_of(m[1])
    if flag('odd_values') == '1' and 'icmp' not in [r.get('proto') for r in rules]:  # icmp-type 이 없던 때에는 유형을 포트 칸에 적었다
        rules.insert(0, dict(type='in', action='ACCEPT', enable=1, proto='icmp', dport='echo-request', comment='핑만'))
    rows = [dict(r, pos=i, digest=digest_of(rules)) for i, r in enumerate(rules)]
    if flag('fw_rule_error') == '1':
        rows[1]['errors'] = {'source': "no such alias 'office'"}
    return rows


@route('POST', _FW + '/rules')
def fw_add_rule(m, query, body):
    _rules_of(m[1]).insert(0, body)


@route('PUT', _FW + r'/rules/(\d+)')
def fw_set_rule(m, query, body):
    rules, pos = _rules_of(m[1]), int(m[2])
    check(body.pop('digest', None), rules)
    if 'moveto' in body:
        # 옛 번호로 '그 규칙 앞' — 자기 자리를 가리키면 실서버는 규칙을 잃는다
        to = int(body['moveto'])
        moved = [r for i, old in enumerate(rules) if i != pos for r in ([rules[pos], old] if i == to else [old])]
        rules[:] = moved + [rules[pos]] * (to >= len(rules))
        return
    for key in body.pop('delete', '').split(','):
        rules[pos].pop(key, None)
    rules[pos].update(body)


@route('DELETE', _FW + r'/rules/(\d+)')
def fw_delete_rule(m, query, body):
    check(query.get('digest'), _rules_of(m[1]))
    del _rules_of(m[1])[int(m[2])]


@route('GET', r'/cluster/firewall/macros')
def fw_macros(m, query, body):
    if flag('fw_no_macros') == '1':
        raise STATE.PveError(500, 'unable to read macros')
    return [dict(macro='DNS', descr='Domain Name System traffic (upd and tcp)'), dict(macro='HTTPS', descr='Hypertext Transfer Protocol (WWW) over SSL'),
            dict(macro='Ping', descr='ICMP echo request'), dict(macro='SSH', descr='Secure shell traffic')]


# 출발지·목적지에 쓸 수 있는 것 — 게스트는 데이터센터 것과 자기 것을 함께 받는다
@route('GET', r'(/cluster|/nodes/\w+/qemu/\d+)/firewall/refs')
def fw_refs(m, query, body):
    refs = [dict(type='alias', name='office', ref='office', scope='dc', comment='사무실 회선'),
            dict(type='ipset', name='management', ref='+management', scope='dc', comment='관리망에서 접속하는 PC'),
            dict(type='ipset', name='vnet100-all', ref='+sdn/vnet100-all', scope='sdn', comment='vnet100 의 모든 주소')]
    if m[1] != '/cluster':
        refs.append(dict(type='alias', name='office', ref='office', scope='guest', comment=''))
    return refs


# ---------------------------------------------------------------- 사용자
# 2단계 인증을 쓰는지(keys — x 는 표시일 뿐이다)와 잠겼는지, 다른 인증 서버의 사용자
@route('GET', r'/access/users')
def users(m, query, body):
    more = {'root@pam': dict(keys='ccccccbcgujh'), 'alice@pve': dict(keys='x'), 'bob@pve': {'keys': 'x', 'totp-locked': 1}}
    if query.get('full') == '1':
        more['alice@pve']['tokens'] = [dict(tokenid='ci', privsep=1, expire=0, comment='CI 배포'), dict(tokenid='monitor', privsep=0, expire=0)]
    rows = [dict(r, **more.get(r['userid'], {})) for r in answer('GET', m.string, query, body)]
    return rows + [{'userid': 'carol@corp-ldap', 'enable': 1, 'expire': 0, 'firstname': 'Carol', 'lastname': 'Park', 'keys': 'x!oath',
                    'email': 'carol@example.com', 'groups': 'devs', 'comment': '', 'tfa-locked-until': int(time.time()) + 3600}]


@route('GET', r'/access/users/([^/]+)')
def user(m, query, body):
    return next((u for u in answer('GET', '/access/users', query) if u['userid'] == m[1]), None) or answer('GET', m.string, query, body)


# 실서버(9.2)의 이름들 — 관리자 역할은 모두 가진다
_PRIVILEGES = (
    'Datastore.Allocate Datastore.AllocateSpace Datastore.AllocateTemplate Datastore.Audit Group.Allocate Mapping.Audit Mapping.Modify Mapping.Use '
    'Permissions.Modify Pool.Allocate Pool.Audit Realm.Allocate Realm.AllocateUser SDN.Allocate SDN.Audit SDN.Use Sys.AccessNetwork Sys.Audit '
    'Sys.Console Sys.Incoming Sys.Modify Sys.PowerMgmt Sys.Syslog User.Modify VM.Allocate VM.Audit VM.Backup VM.Clone VM.Config.CDROM VM.Config.CPU '
    'VM.Config.Cloudinit VM.Config.Disk VM.Config.HWType VM.Config.Memory VM.Config.Network VM.Config.Options VM.Console VM.GuestAgent.Audit '
    'VM.GuestAgent.FileRead VM.GuestAgent.FileSystemMgmt VM.GuestAgent.FileWrite VM.GuestAgent.Unrestricted VM.Migrate VM.PowerMgmt VM.Replicate '
    'VM.Snapshot VM.Snapshot.Rollback').split()


@route('GET', r'/access/roles')
def roles(m, query, body):
    return [dict(r, privs=','.join(_PRIVILEGES if r['roleid'] == 'Administrator' else r['privs'].split()))
            for r in answer('GET', m.string, query, body)]


@route('GET', r'/access/permissions')
def permissions(m, query, body):
    who = query.get('userid', '')
    if who.startswith('carol'):
        raise STATE.PveError(403, 'Permission check failed (/access, Sys.Audit)')
    if who:  # 감사 역할은 아래 경로까지, VM 100 의 역할은 그 경로만
        audit = {name: 1 for name in ('Datastore.Audit', 'Mapping.Audit', 'Pool.Audit', 'SDN.Audit', 'Sys.Audit', 'VM.Audit', 'VM.GuestAgent.Audit')}
        operate = {name: 0 for name in ('VM.Console', 'VM.PowerMgmt', 'VM.Snapshot')}
        paths = ('/', '/access', '/access/groups', '/mapping', '/nodes', '/pool', '/sdn', '/storage', '/vms')
        return {**{path: dict(audit) for path in paths}, '/vms/100': dict(audit, **operate)}
    if flag('privs'):
        return {'/': {privilege: 1 for privilege in flag('privs').split(',')}}
    return answer('GET', m.string, query, body)


@route('GET', r'/access/tfa')
def tfa(m, query, body):
    return [dict(u, **{'totp-locked': 1}) if u['userid'] in ('bob@pve', flag('tfa_locked')) else u for u in answer('GET', m.string, query, body)]


# ---------------------------------------------------------------- 인증 영역
@route('GET', r'/access/domains')
def domains(m, query, body):
    rows = answer('GET', m.string, query, body)
    return rows + [dict(realm='old-ldap', type='ldap', comment='옛 방식(secure)')] * (flag('old_realm') == '1')


# 옛 버전이 만든 LDAP(방식 대신 secure, 동기화는 full — 읽을 때 서버가 같은 뜻의 remove-vanished 를 더한다) · 대소문자 구분을 정하지 않은 AD
@route('GET', r'/access/domains/old-ldap')
def old_ldap(m, query, body):
    return dict(realm='old-ldap', type='ldap', base_dn='dc=example,dc=com', user_attr='uid', server1='ldap.example.com', secure=1,
                comment='옛 방식(secure)', digest='realm1', **{'sync-defaults-options': 'full=1,remove-vanished=entry;properties,scope=users'})


@route('GET', r'/access/domains/corp-ad')
def corp_ad(m, query, body):
    return dict(realm='corp-ad', type='ad', domain='corp.example.com', server1='ad1.example.com', mode='ldap+starttls', verify=1,
                comment='사내 Active Directory', digest='realm1')


# 연결 확인은 설정이 아니다 — 그것만 오면 바꿀 것이 없다고 거절한다
@route('PUT', r'/access/domains/([^/]+)')
def realm_change(m, query, body):
    if not body.keys() - {'check-connection', 'digest'}:
        raise STATE.PveError(500, 'update auth server failed: no options specified\n')


# 동기화 — 작업 로그에 무엇이 바뀌는지 적는다
@route('POST', r'/access/domains/([^/]+)/sync')
def realm_sync(m, query, body):
    preview = body.get('dry-run') == '1'
    upid = STATE.upid('pve1', 'auth-realm-sync' + ('-test' if preview else ''), m[1])
    row = dict(upid=upid, node='pve1', type=upid.split(':')[5], id=m[1], user='root@pam', starttime=int(time.time()), status=None)
    removed = body.get('remove-vanished', 'acl;entry')  # 보내지 않으면 영역의 기본값
    _sync_logs[upid] = ['(dry test run) ' * preview + f'starting sync for realm {m[1]}', 'got data from server, updating users',
                        'adding user \'dana@corp-ldap\'', *(["deleting user 'eve@corp-ldap'"] if 'entry' in removed else []),
                        *(["purged users 'eve@corp-ldap' ACL entries"] if 'acl' in removed else []), 'TASK OK']
    STATE.PENDING[upid] = dict(start=time.time(), done=time.time() + 0.3, exit='OK',
                               apply=lambda: row.update(status='OK', endtime=int(time.time())))
    STATE.TASKS.insert(0, row)
    return upid


_sync_logs = {}


# 동기화 작업 — 범위만 정했다(나머지는 영역의 기본값)
@route('GET', r'/cluster/jobs/realm-sync/([^/]+)')
def realm_sync_job(m, query, body):
    return dict(id=m[1], realm='corp-ldap', enabled=1, schedule='daily 02:00', scope='users', comment='야간 동기화')


@route('GET', r'/nodes/\w+/tasks/([^/]+:auth-realm-sync(?:-test)?:[^/]+)/log')
def realm_sync_log(m, query, body):
    start = int(query.get('start', '0'))
    return [dict(n=i + 1, t=t) for i, t in enumerate(_sync_logs[m[1]])][start:]


# ---------------------------------------------------------------- 목록에 없는 값이 든 설정
@route('GET', r'/cluster/backup/([^/]+)')
def backup_job(m, query, body):
    job = answer('GET', m.string, query, body)
    return dict(job, storage='archive') if flag('odd_values') == '1' else job


@route('GET', r'/cluster/options')
def cluster_options(m, query, body):
    options = answer('GET', m.string, query, body)
    if flag('token_policy') == 'short':
        options = dict(options, **{'token-policy': {'max-lifetime': 3600}})
    elif flag('token_policy'):
        options = dict(options, **{'token-policy': {'max-lifetime': 90 * 86400, 'require-privilege-separation': 1,
                                                    'disallow-expiry-extension': 1, 'allow-extension-on-regenerate': 1}})
    return dict(options, crs={'ha': 'dynamic', 'ha-rebalance-on-start': 1}) if flag('odd_values') == '1' else options


@route('GET', r'/access/users/([^/]+)/token')
def tokens(m, query, body):
    if flag('tokens_denied') == '1':
        raise STATE.PveError(403, 'Permission check failed')
    rows = answer('GET', m.string, query, body)
    return [dict(r, expire=int(time.time()) + 10 * 86400) if r['expire'] else r for r in rows] if flag('token_policy') else rows


@route('POST', r'/access/users/([^/]+)/token/([^/]+)')
def token_add(m, query, body):
    return {'full-tokenid': f'{m[1]}!{m[2]}', 'info': {'privsep': body.get('privsep')}, 'value': '3f2a9c1e-8b7d-4e5f-9a01-c2d3e4f5a6b7'}


@route('PUT', r'/access/users/([^/]+)/token/([^/]+)')
def token_edit(m, query, body):
    return {'value': '7c61b0d2-44aa-4f0e-8d5c-19e7f3a2b8c4'} if body.get('regenerate') else {}


# ---------------------------------------------------------------- SDN — 적용한 설정(running)과 고쳐 둔 설정
def _map_entry(name, order, action, **more):
    return {'route-map-id': name, 'order': order, 'action': action, **more}


_running = {
    'zones': {
        'lab': dict(type='simple', nodes='pve2'),
        'overlay': dict(type='vxlan', fabric='fab1'),
        'prod': dict(type='vlan', bridge='vmbr0', nodes='pve1,pve2', mtu=1500, ipam='pve'),
        'tunnel': dict(type='vxlan', peers='192.168.10.11,192.168.10.12'),
    },
    'vnets': {
        'vnet100': dict(type='vnet', zone='prod', tag=100, alias='web', vlanaware=1),
        'vnet200': dict(type='vnet', zone='prod', tag=200, alias='db'),
    },
    'subnets': {'prod-10.10.100.0-24': dict(type='subnet', vnet='vnet100', cidr='10.10.100.0/24', gateway='10.10.100.1', snat=1)},
    'controllers': {
        'evpn1': dict(type='evpn', asn=65000, peers='10.0.0.1,10.0.0.2'),
        'evpn2': dict(type='evpn', asn=65010, fabric='fab1', **{'peer-group-name': 'LAB'}),
    },
    'fabric': {'fab1': dict(protocol='openfabric', ip_prefix='10.100.0.0/24')},
    'node': {'fab1_pve1': dict(node_id='pve1', protocol='openfabric', ip='10.100.0.1', interfaces=['name=ens19'])},
    'prefix-lists': {
        'pl-internal': dict(entries=[dict(seq=10, action='permit', prefix='10.0.0.0/8')]),
        'pl-old': dict(entries=[]),
    },
    'route-maps': {
        'rm-in/entry/10': _map_entry('rm-in', 10, 'permit', match=['key=ip-address-prefix-list,value=pl-internal'], set=['key=local-preference,value=200']),
        'rm-old/entry/10': _map_entry('rm-old', 10, 'permit'),
        'rm-out/entry/10': _map_entry('rm-out', 10, 'permit', match=['key=ip-address-prefix-list,value=pl-internal', 'key=metric,value=5']),
    },
}
_config = copy.deepcopy(_running)
_config['zones']['prod'].update(mtu=9000, dns='cloudflare')
del _config['zones']['prod']['ipam'], _config['zones']['lab']
_config['zones']['dev'] = dict(type='simple', nodes='pve1', mtu=1450, ipam='pve')
_config['vnets']['devnet'] = dict(type='vnet', zone='dev', alias='개발')
_config['subnets']['prod-10.10.101.0-24'] = dict(type='subnet', vnet='vnet100', cidr='10.10.101.0/24', gateway='10.10.101.1',
                                                 **{'dhcp-range': ['start-address=10.10.101.50,end-address=10.10.101.99']})
_config['prefix-lists']['pl-partner'] = dict(entries=[dict(seq=10, action='permit', prefix='172.16.0.0/12', le=24)])
del _config['prefix-lists']['pl-old'], _config['route-maps']['rm-old/entry/10']
_config['route-maps']['rm-out/entry/10']['action'] = 'deny'
_config['route-maps']['rm-new/entry/20'] = _map_entry('rm-new', 20, 'permit', set=['key=metric,value=100', 'key=tag,value=7'])
_NAMES = {'zones': 'zone', 'vnets': 'vnet', 'subnets': 'subnet', 'controllers': 'controller', 'fabric': 'id', 'node': 'node_id', 'prefix-lists': 'id'}


def _pending(kind, query):
    """pending=1 이면 실서버처럼 적용한 값은 윗단, 고친 값은 pending(지운 칸은 'deleted'), 바뀐 것만 state."""
    if query.get('pending') != '1':
        return [dict(item, **({} if kind == 'node' else {_NAMES[kind]: name}), digest=digest_of(_config[kind]))
                for name, item in _config[kind].items()]
    rows = []
    for name in sorted(_running[kind].keys() | _config[kind].keys()):
        old, new = _running[kind].get(name), _config[kind].get(name)
        row = dict(old or {k: new[k] for k in ('type', 'vnet', 'protocol', 'node_id') if k in new})
        if kind in _NAMES:  # 라우트 맵의 새 항목은 이름도 pending 안에만 있다
            row.setdefault(_NAMES[kind], name)
        if new is None:
            row.update(state='deleted', pending={})
        elif new != old:
            changed = {k: v for k, v in new.items() if (old or {}).get(k) != v}
            row.update(state='changed' if old else 'new', pending={**changed, **{k: 'deleted' for k in old or {} if k not in new}})
        rows.append(row)
    return rows


def _sdn_path(path):
    """(종류, 이름) — /cluster/sdn/ 뒤의 zones/prod · vnets/vnet100/subnets/ID · fabrics/node/fab1/pve1"""
    parts = path.split('/')
    if parts[0] == 'fabrics':
        return parts[1], '_'.join(parts[2:])
    return (parts[2], parts[3]) if len(parts) > 2 else (parts[0], parts[1])


_ITEM = r'/cluster/sdn/((?:zones|vnets|controllers)/[^/]+|vnets/[^/]+/subnets/[^/]+|fabrics/fabric/[^/]+|fabrics/node/[^/]+/[^/]+)'
_MORE = {
    'zones': {'svc': dict(type='qinq', bridge='vmbr0', tag=50, **{'vlan-protocol': '802.1q'})},
    'controllers': {
        'bgp1': dict(type='bgp', node='pve1', asn=65001, peers='10.0.0.2'),
        'isis1': dict(type='isis', node='pve1', **{'isis-domain': 'lab', 'isis-net': '49.0001.0000.0000.0001.00', 'isis-ifaces': 'ens19'}),
    },
}


@route('GET', r'/cluster/sdn/(zones|vnets|controllers)')
def sdn_list(m, query, body):
    if flag('sdn_more'):
        for data in (_running, _config):
            data[m[1]].update(_MORE.get(m[1], {}))
    return _pending(m[1], query)


@route('GET', r'/cluster/sdn/(ipams|dns)/([^/]+)')
def sdn_service(m, query, body):
    key = 'dns' if m[1] == 'dns' else 'ipam'
    return next(dict(row, digest='sdn1') for row in answer('GET', f'/cluster/sdn/{m[1]}', query, body) if row[key] == m[2])


@route('GET', r'/cluster/sdn/vnets/([^/]+)/subnets')
def sdn_subnets(m, query, body):
    return [row for row in _pending('subnets', query) if row['vnet'] == m[1]]


@route('GET', r'/cluster/sdn/fabrics/(?:(fabric)|(node)/fab1)')
def sdn_fabrics(m, query, body):
    return _pending(m[1] or m[2], query)


@route('GET', _ITEM)
def sdn_item(m, query, body):
    kind, name = _sdn_path(m[1])
    if name not in _config[kind]:
        raise STATE.PveError(500, f"sdn '{name}' does not exist")
    return dict(_config[kind][name], **{_NAMES[kind]: name.rpartition('_')[2]}, digest=digest_of(_config[kind]))


@route('PUT', _ITEM)
def sdn_change(m, query, body):
    kind, name = _sdn_path(m[1])
    check(body.pop('digest', None), _config[kind])
    item = dict(_config[kind][name])
    for key in body.pop('delete', '').split(','):
        item.pop(key, None)
    item.update(body)
    if item.get('type') == 'vxlan' and ('peers' in item) == ('fabric' in item):
        raise STATE.PveError(400, 'Parameter verification failed.', dict.fromkeys(('peers', 'fabric'), 'must have exactly one of peers / fabric defined'))
    _config[kind][name] = item


@route('DELETE', _ITEM)
def sdn_delete(m, query, body):
    kind, name = _sdn_path(m[1])
    del _config[kind][name]


# ---- 라우팅 정책(9.1+) — 접두사 목록은 이름과 state 만 온다. 항목은 고쳐 둔 것뿐이고, 라우트 맵에는 줄마다 digest 가 있다
def _change_entry(item, body, removable):
    """delete 는 배열이라 이름마다 따로 온다(줄로 이어져 있다) — 쉼표로 이은 한 칸은 모르는 이름이 된다."""
    for key in filter(None, body.pop('delete', '').split('\n')):
        if key not in removable:
            raise STATE.PveError(400, 'Parameter verification failed.',
                                 {'delete[0]': f"value '{key}' does not have a value in the enumeration '{', '.join(removable)}'"})
        item.pop(key, None)
    item.update({k: v.split('\n') if k in ('match', 'set') else v for k, v in body.items()})


@route('GET', r'/cluster/sdn/prefix-lists')
def prefix_lists(m, query, body):
    return [{k: row[k] for k in ('id', 'state') if k in row} for row in _pending('prefix-lists', query)]


@route('GET', r'/cluster/sdn/prefix-lists/([^/]+)/entries')
def prefix_entries(m, query, body):
    return _config['prefix-lists'][m[1]]['entries']


@route('PUT', r'/cluster/sdn/prefix-lists/([^/]+)/entries/(\d+)')
def prefix_entry_change(m, query, body):
    entry = next(e for e in _config['prefix-lists'][m[1]]['entries'] if e['seq'] == int(m[2]))
    _change_entry(entry, body, ('le', 'ge', 'seq'))


@route('GET', r'/cluster/sdn/route-maps/entries')
def route_maps(m, query, body):
    return [dict(row, digest=digest_of(_config['route-maps'])) for row in _pending('route-maps', query)]


@route('PUT', r'/cluster/sdn/route-maps/entries/([^/]+/entry/\d+)')
def route_map_change(m, query, body):
    _change_entry(_config['route-maps'][m[1]], body, ('set', 'match', 'call', 'exit-action'))


@route('DELETE', r'/cluster/sdn/route-maps/entries/([^/]+/entry/\d+)')
def route_map_delete(m, query, body):
    del _config['route-maps'][m[1]]


def _sdn_task(kind):
    upid = STATE.upid('pve1', kind, '')
    row = dict(upid=upid, node='pve1', type=kind, id='', user='root@pam', starttime=int(time.time()), status=None)
    STATE.PENDING[upid] = dict(start=time.time(), done=time.time() + 0.3, exit='OK',
                               apply=lambda: row.update(status='OK', endtime=int(time.time())))
    STATE.TASKS.insert(0, row)
    return upid


@route('PUT', r'/cluster/sdn')
def sdn_apply(m, query, body):
    _running.update(copy.deepcopy(_config))
    return _sdn_task('reloadnetworkall')


@route('POST', r'/cluster/sdn/rollback')
def sdn_rollback(m, query, body):
    _config.update(copy.deepcopy(_running))
    return None


# 적용 미리 보기(node 는 꼭 보내야 한다)
_FRR_DIFF = """--- /etc/frr/frr.conf
+++ /etc/frr/frr.conf.new
@@ -4,8 +4,12 @@
 hostname pve1
 log syslog informational
 service integrated-vtysh-config
 !
+vrf vrf_office
+ vni 10000
+exit-vrf
+!
 router bgp 65000
- bgp router-id 192.168.10.1
+ bgp router-id 192.168.10.11
  no bgp hard-administrative-reset
  no bgp default ipv4-unicast
"""
_IF_DIFF = """--- /etc/network/interfaces.d/sdn
+++ /etc/network/interfaces.d/sdn.new
@@ -1,9 +1,16 @@
-#version:6
+#version:7

+auto dmz
+iface dmz
+	bridge_ports vmbr0.30
+	bridge_stp off
+	bridge_fd 0
+
 auto office
 iface office
 	bridge_ports vmbr0.20
 	bridge_stp off
"""


@route('GET', r'/cluster/sdn/dry-run')
def sdn_dry_run(m, query, body):
    node = query.get('node')
    if not node:
        raise STATE.PveError(400, 'Parameter verification failed.', {'node': 'property is missing and it is not optional'})
    time.sleep(int(flag('sdn_delay_ms') or 0) / 1000)
    if flag('sdn_denied') == '1':
        raise STATE.PveError(403, f'Permission check failed (/nodes/{node}, Sys.Audit)')
    return {'frr-diff': _FRR_DIFF, 'interfaces-diff': _IF_DIFF} if node == 'pve1' else {}
