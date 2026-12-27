# 화면을 연 채 노드가 꺼지거나 게스트가 옮겨 가거나 지워진 경우를 실서버처럼 — 꺼진 노드나 그 게스트가 없는 노드에 물으면 거절한다.
import re

_ext = STATE.H.ext


def _refusal(path):
    m = re.fullmatch(r'/nodes/([^/]+)/(?:(qemu|lxc)/(\d+)/)?(.+)', path)
    if not m:
        return None
    node, kind, vmid, rest = m.groups()
    # 깨우는 요청은 접속한 노드가 처리한다
    if rest != 'wakeonlan' and any(n['node'] == node and n['status'] == 'offline' for n in STATE.NODES):
        return 595, 'No route to host'
    # 방화벽 설정과 사용량 기록은 클러스터가 함께 가져 어느 노드나 안다
    if not vmid or rest.startswith(('firewall', 'rrd')):
        return None
    guest = next((g for g in STATE.GUESTS if g['vmid'] == int(vmid)), None)
    if guest is None or guest['node'] != node:
        folder = 'qemu-server' if kind == 'qemu' else 'lxc'
        return 500, f"Configuration file 'nodes/{node}/{folder}/{vmid}.conf' does not exist\n"
    return None


def _checked(self, method, path, body=None):
    if refusal := _refusal(path):
        self.send_error_json(*refusal)
        return True
    return _ext(self, method, path, body)


STATE.H.ext = _checked


# 노드가 꺼져 상태를 모르는 게스트는 이름과 사용량도 없이 온다
_KNOWN = {'id', 'vmid', 'node', 'type', 'status', 'pool', 'lock', 'tags', 'hastate'}


@front('GET', r'/cluster/resources')
def resources(m, query, body):
    return [{k: v for k, v in r.items() if k in _KNOWN} if r['type'] in ('qemu', 'lxc') and r['status'] == 'unknown' else r
            for r in answer('GET', m.string, query, body)]
