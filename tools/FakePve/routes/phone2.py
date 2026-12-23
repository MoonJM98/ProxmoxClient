# 휴대폰·계정·메모 검사(check:mobile)용.
#   /__fake/phone?offline=pve2 로 끈 노드는 실서버처럼 상태·그래프를 답하지 않는다.
#   /__fake/set?cards=1        휴대폰 카드 검사용 줄을 더한다(만료된 사용자, 두 노드 매핑, 보안 그룹 규칙 등)
import re
import time


class _OfflineNode:
    """꺼진 노드에 묻는 경로에만 맞는 패턴 — 켜진 노드는 원래 답하던 곳으로 넘어간다."""

    pattern = r'/nodes/([^/]+)/(status|rrddata)'

    def fullmatch(self, path):
        m = re.fullmatch(self.pattern, path)
        return m if m and any(n['node'] == m[1] and n['status'] == 'offline' for n in STATE.NODES) else None


def _unreachable(m, query, body):
    raise STATE.PveError(595, 'No route to host')


STATE.ROUTES.insert(0, ('GET', _OfflineNode(), _unreachable))


def _cards(path):
    """cards=1 일 때만 원래 답을 바꾼다."""
    original = next(fn for name, rx, fn in STATE.ROUTES if name == 'GET' and rx.fullmatch(path))

    def deco(change):
        STATE.ROUTES.insert(0, ('GET', re.compile(path), lambda m, query, body:
                                change(original(m, query, body)) if STATE.STATE_FLAGS.get('cards') == '1' else original(m, query, body)))
        return change
    return deco


@_cards('/access/users')
def _expired_user(rows):
    return [{**row, 'expire': int(time.time()) - 86400} if row['userid'] == 'backup@pve' else row for row in rows]


@_cards('/cluster/mapping/pci')
def _two_nodes(rows):
    # 실서버는 노드마다 하나씩 배열로 준다
    return [{**row, 'map': ['id=10de:2684,iommugroup=1,node=pve1,path=0000:01:00.0', 'id=10de:2684,node=pve2,path=0000:41:00.0']}
            for row in rows]


@_cards('/cluster/firewall/rules')
def _group_rule(rows):
    return [*rows, dict(pos=3, enable=1, type='out', action='REJECT', source='+trusted', dest='10.0.0.0/8', proto='tcp', dport='25'),
            dict(pos=4, enable=1, type='group', action='web', iface='vmbr0')]


@_cards('/cluster/notifications/targets')
def _builtin_target(rows):
    return [*rows, dict(name='mail-to-root', type='sendmail', origin='builtin', comment="Send mails to root@pam's email address")]


@_cards('/cluster/log')
def _ended_task(rows):
    return [dict(uid='8', time=int(time.time()), node='pve1', user='root@pam', tag='pvedaemon', pri='6',
                 msg='end task UPID:pve1:0000A1B2:0012C3D4:68E5A6C0:vzdump:100:root@pam: OK'), *rows]


# ---- 데이터센터·노드의 메모: 저장하면 다음 읽기에 그대로 나온다 ----
_MEMOS = {}


def _memo(pattern, path):
    original = next(fn for name, rx, fn in STATE.ROUTES if name == 'GET' and rx.fullmatch(path))

    def read(m, query, body):
        row = original(m, query, body)
        return {**row, 'description': _MEMOS.get(m.string, row.get('description', ''))}

    def write(m, query, body):
        if 'description' in body or body.get('delete') == 'description':
            _MEMOS[m.string] = body.get('description', '')

    STATE.ROUTES.insert(0, ('GET', re.compile(pattern), read))
    STATE.ROUTES.insert(0, ('PUT', re.compile(pattern), write))


_memo('/cluster/options', '/cluster/options')
_memo('/nodes/([^/]+)/config', '/nodes/pve1/config')
