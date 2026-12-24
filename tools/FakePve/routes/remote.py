# 원격 콘솔 검사(check:remote)용 — 가짜 VNC 게스트(../vnc.py)의 클립보드와 받은 글자.
#   /__fake/vnc-guest?vmid=100          기기가 보낸 글(got), 키로 받은 글(typed), 큐가 넘쳐 버린 키 수(dropped), 눌린 채인 키(held)
#   /__fake/vnc-guest?vmid=100&copy=글  게스트에서 이 글을 복사한 것처럼(&picture=1 은 그림)
#   /__fake/vnc-guest?vmid=100&clear=1  모은 것을 지운다
#   /__fake/vnc-guest?vmid=100&leds=4   게스트의 잠금 키 상태(2 NumLock · 4 CapsLock) — 그 뒤로 바뀔 때마다 기기에 알린다
#   /__fake/set?vnc_linked=1            VM 101 의 클립보드도 게스트와 이어져 있다(콘솔 창 둘)
import vnc


@route('GET', r'/__fake/vnc-guest')
def vnc_guest(m, query, body):
    vm = vnc.guest(query['vmid'])
    if 'copy' in query or 'picture' in query:
        vm.copy(query.get('copy'))
    if 'leds' in query:
        vm.light(int(query['leds']))
    if 'clear' in query:
        vm.got, vm.typed, vm.dropped = [], '', 0
    return [{'got': '|'.join(vm.got), 'count': len(vm.got), 'typed': vm.typed, 'dropped': vm.dropped,
             'held': ' '.join(hex(k) for k in vm.held)}]


@front('GET', r'/nodes/([^/]+)/qemu/101/pending')
def second_vm(m, query, body):
    rows = answer('GET', m.string, query, body)
    return rows + [{'key': 'vga', 'value': 'qxl,clipboard=vnc'}] if STATE.STATE_FLAGS.get('vnc_linked') == '1' else rows
