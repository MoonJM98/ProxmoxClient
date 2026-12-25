"""가짜 VNC 콘솔 — vncwebsocket 웹소켓 위에서 RFB 3.8(보안 None)로 800x600 화면을 보내고,
받은 포인터·키 이벤트를 'RFB ...' 줄로 로그에 남긴다(모바일 조작성 검사에서 제스처 → 이벤트를 확인).
게스트(VM 마다 하나)의 클립보드와 받은 글자는 routes/remote.py 의 /__fake/vnc-guest 로 본다."""
import base64, hashlib, re, struct, sys, threading, time, zlib

W, H = 800, 600
GUID = '258EAFA5-E914-47DA-95CA-C5AB0DC85B11'


def log(text):
    sys.stderr.write('RFB %s\n' % text)
    sys.stderr.flush()


def make_desktop():
    # BGRX: 위쪽 작업 표시줄 + 창 두 개 + 격자(확대해서 보기 좋게)
    buf = bytearray(W * H * 4)
    for y in range(H):
        for x in range(W):
            i = (y * W + x) * 4
            if y < 32:
                b, g, r = 0x40, 0x30, 0x20
            elif 80 <= x < 460 and 70 <= y < 360:
                b, g, r = (0xCC, 0x7A, 0x00) if y < 100 else (0xF5, 0xF5, 0xF5)
            elif 360 <= x < 760 and 260 <= y < 560:
                b, g, r = (0x3C, 0x8C, 0x2E) if y < 290 else (0xFF, 0xFF, 0xFF)
            else:
                b, g, r = 0x80 + (x * 60 // W), 0x50 + (y * 60 // H), 0x30
                if x % 50 == 0 or y % 50 == 0:
                    b, g, r = b + 20, g + 20, r + 20
            buf[i:i + 4] = bytes((b & 255, g & 255, r & 255, 0))
    return bytes(buf)


DESKTOP = None

# 화살표 커서 12x19 — '#' 검정 테두리, '.' 흰 채움
ARROW = [
    '#', '##', '#.#', '#..#', '#...#', '#....#', '#.....#', '#......#', '#.......#', '#........#',
    '#.........#', '#..........#', '#......#####', '#...#..#', '#..##..#', '#.#  #..#', '##   #..#', '#     #..#', '      ###']
CW, CH = 12, 19


def cursor_shape():
    pixels = bytearray(CW * CH * 4)
    mask = bytearray(((CW + 7) // 8) * CH)
    for y, row in enumerate(ARROW):
        for x, c in enumerate(row[:CW]):
            if c in '#.':
                v = 0 if c == '#' else 255
                pixels[(y * CW + x) * 4:(y * CW + x) * 4 + 4] = bytes((v, v, v, 0))
                mask[y * ((CW + 7) // 8) + x // 8] |= 0x80 >> (x % 8)
    return bytes(pixels) + bytes(mask)


# 확장 클립보드(Extended Clipboard) — 글만
EXT_CLIPBOARD = 0xC0A1E5CE - (1 << 32)
TEXT, CAPS, REQUEST, PEEK, NOTIFY, PROVIDE = 1, 1 << 24, 1 << 25, 1 << 26, 1 << 27, 1 << 28

US_KEYS = {xt: pair for row, first in ((['`~'], 0x29), ('1! 2@ 3# 4$ 5% 6^ 7& 8* 9( 0) -_ =+'.split(), 0x02),
                                       ('qQ wW eE rR tT yY uU iI oO pP [{ ]}'.split(), 0x10), (['\\|'], 0x2B),
                                       ('aA sS dD fF gG hH jJ kK lL ;: \'"'.split(), 0x1E),
                                       ('zZ xX cC vV bB nN mM ,< .> /?'.split(), 0x2C))
           for xt, pair in enumerate(row, first)}
US_KEYS.update({0x39: '  ', 0x1C: '\n\n', 0x0F: '\t\t', 0xF2: '[한/영]'})
KEYPAD = dict(zip(range(0x47, 0x54), '[Home]7 [Up]8 [PgUp]9 -- [Left]4 [Begin]5 [Right]6 ++ [End]1 [Down]2 [PgDn]3 [Ins]0 [Del].'.split()))
NUM_LOCK, CAPS_LOCK = 2, 4  # LED 비트


class Guest:
    """게스트 하나 — vdagent 가 다루는 클립보드와 PS/2 키보드."""
    QUEUE = 16  # PS/2 큐 크기(바이트). 넘치면 QEMU 처럼 그 키를 버린다

    def __init__(self, vmid):
        self.vmid = vmid
        self.sessions = []
        self.clip = None  # 게스트에서 복사한 글(기기가 준 것이면 None)
        self.got = []     # 기기가 보낸 글
        self.typed, self.dropped, self.held = '', 0, []
        self.queue, self.last = 0.0, 0.0
        self.leds, self.screens = None, []  # 잠금 키의 상태(None 이면 알리지 않는다)와 그것을 알 만한 기기들

    def linked(self, node):
        """지금 켜진 VM 의 디스플레이가 clipboard=vnc 여야 vdagent 가 붙는다(바꾼 설정은 껐다 켜야 적용된다)."""
        pve = sys.modules['__main__']
        try:
            rows = pve.answer('GET', f'/nodes/{node}/qemu/{self.vmid}/pending')
        except Exception:
            return False  # 설정을 볼 권한이 없는 게스트
        return any(row['key'] == 'vga' and 'clipboard=vnc' in row.get('value', '') for row in rows)

    def receive(self, data):
        self.clip = None
        self.got.append(data.decode('utf-8', 'replace'))
        log('cut %r' % data)

    def copy(self, text):
        """게스트에서 복사했다(글이 아니면 None) — 붙어 있는 기기에 알린다."""
        self.clip = text
        for ws in list(self.sessions):
            ws.send(clipboard_message(NOTIFY | (0 if text is None else TEXT)))

    def light(self, leds):
        """게스트가 잠금 키의 LED 를 바꿨다 — QEMU 처럼 붙어 있는 기기에 알린다."""
        self.leds = leds
        for ws in list(self.screens):
            ws.send(led_state(leds))

    def key(self, down, xt):
        now = time.monotonic()
        self.queue = max(0.0, self.queue - (now - self.last) * 1000)  # 게스트는 1ms 에 한 바이트 읽는다
        self.last = now
        size = (1 if down else 2) + (xt > 0x7F)  # 확장 키는 0x80 을 더한 한 바이트로 온다
        if self.queue + size > self.QUEUE:
            self.dropped += 1
            return
        self.queue += size
        if not down:
            self.held = [k for k in self.held if k != xt]
            return
        shift = 0x2A in self.held or 0x36 in self.held
        shortcut = 0x1D in self.held or 0x38 in self.held  # Ctrl·Alt 와 함께 누른 것은 글자가 아니다
        self.held.append(xt)
        leds = self.leds or 0
        if self.leds is not None and xt in (0x3A, 0x45):
            self.light(leds ^ (CAPS_LOCK if xt == 0x3A else NUM_LOCK))
        elif self.leds is not None and xt in KEYPAD:
            self.typed += KEYPAD[xt][-1] if leds & NUM_LOCK else KEYPAD[xt][:-1]
        pair = US_KEYS.get(xt)
        if pair and not shortcut:
            self.typed += pair if len(pair) > 2 else pair[shift != (pair[0].isalpha() and bool(leds & CAPS_LOCK))]


GUESTS = {}


def guest(vmid):
    return GUESTS.setdefault(int(vmid), Guest(int(vmid)))


def clipboard_message(flags, payload=b''):
    return struct.pack('>B3xiI', 3, -(4 + len(payload)), flags) + payload


def led_state(leds):
    return struct.pack('>BBHHHHHiB', 0, 0, 1, 0, 0, 1, 1, -261, leds)


class WebSocket:
    def __init__(self, sock):
        self.sock = sock
        self.buf = b''
        self.lock = threading.Lock()

    def _recv_exact(self, n):
        while len(self.buf) < n:
            chunk = self.sock.recv(65536)
            if not chunk:
                raise EOFError
            self.buf += chunk
        data, self.buf = self.buf[:n], self.buf[n:]
        return data

    def read_frame(self):
        b1, b2 = self._recv_exact(2)
        opcode = b1 & 0x0F
        length = b2 & 0x7F
        if length == 126:
            length = struct.unpack('>H', self._recv_exact(2))[0]
        elif length == 127:
            length = struct.unpack('>Q', self._recv_exact(8))[0]
        mask = self._recv_exact(4) if b2 & 0x80 else None
        payload = bytearray(self._recv_exact(length))
        if mask:
            for i in range(length):
                payload[i] ^= mask[i % 4]
        if opcode == 9:  # 핑 → 퐁. 답하지 않으면 앱이 25초 뒤 '서버 응답 없음'으로 끊는다
            with self.lock:
                self.sock.sendall(bytes([0x8A, length]) + payload)
        return opcode, bytes(payload)

    def send(self, data):
        n = len(data)
        head = bytes([0x82])
        if n < 126:
            head += bytes([n])
        elif n < 65536:
            head += bytes([126]) + struct.pack('>H', n)
        else:
            head += bytes([127]) + struct.pack('>Q', n)
        with self.lock:
            self.sock.sendall(head + data)


class Stream:
    """웹소켓 프레임을 이어 붙인 바이트 흐름."""

    def __init__(self, ws):
        self.ws = ws
        self.data = b''

    def read(self, n):
        while len(self.data) < n:
            opcode, payload = self.ws.read_frame()
            if opcode == 8:
                raise EOFError
            if opcode in (1, 2, 0):
                self.data += payload
        out, self.data = self.data[:n], self.data[n:]
        return out


def serve(handler):
    global DESKTOP
    if DESKTOP is None:
        DESKTOP = make_desktop()
    key = handler.headers.get('Sec-WebSocket-Key', '')
    accept = base64.b64encode(hashlib.sha1((key + GUID).encode()).digest()).decode()
    handler.send_response(101)
    handler.send_header('Upgrade', 'websocket')
    handler.send_header('Connection', 'Upgrade')
    handler.send_header('Sec-WebSocket-Accept', accept)
    handler.send_header('Sec-WebSocket-Protocol', 'binary')
    handler.end_headers()
    handler.wfile.flush()
    ws = WebSocket(handler.connection)
    stream = Stream(ws)
    node, vmid = re.search(r'/nodes/([^/]+)/qemu/(\d+)/', handler.path).groups()
    vm = guest(vmid)
    linked = vm.linked(node)
    log('connected')
    try:
        ws.send(b'RFB 003.008\n')
        stream.read(12)
        ws.send(bytes([1, 1]))  # 보안 유형 1개: None
        stream.read(1)
        ws.send(struct.pack('>I', 0))  # SecurityResult OK
        stream.read(1)  # ClientInit
        name = b'fake-vm'
        pf = bytes([32, 24, 0, 1]) + struct.pack('>HHH', 255, 255, 255) + bytes([16, 8, 0, 0, 0, 0])
        ws.send(struct.pack('>HH', W, H) + pf + struct.pack('>I', len(name)) + name)
        pending_full = True
        while True:
            t = stream.read(1)[0]
            if t == 0:  # SetPixelFormat
                stream.read(19)
            elif t == 2:  # SetEncodings
                _, n = struct.unpack('>BH', stream.read(3))
                encs = struct.unpack('>%di' % n, stream.read(4 * n))
                if -239 in encs:  # 커서 모양(RichCursor) — QEMU 처럼 커서는 화면에 그리지 않고 모양만 보낸다
                    ws.send(struct.pack('>BBH', 0, 0, 1) + struct.pack('>HHHHi', 0, 0, CW, CH, -239) + cursor_shape())
                    log('cursor shape sent')
                if -258 in encs:  # QEMU 확장 키 이벤트를 안다고 알린다(의사 영역 -258)
                    ws.send(struct.pack('>BBH', 0, 0, 1) + struct.pack('>HHHHi', 0, 0, 0, 0, -258))
                    log('qemu-ext-key on')
                if -261 in encs:  # 잠금 키의 LED
                    vm.screens.append(ws)
                    if vm.leds is not None:
                        ws.send(led_state(vm.leds))
                if EXT_CLIPBOARD in encs:  # QEMU 는 게스트에 이어져 있지 않아도 클립보드를 안다고 알린다
                    ws.send(clipboard_message(CAPS | REQUEST | PEEK | NOTIFY | PROVIDE | TEXT, struct.pack('>I', 1 << 20)))
                    if linked:
                        vm.sessions.append(ws)
            elif t == 3:  # FramebufferUpdateRequest
                inc, x, y, w, h = struct.unpack('>BHHHH', stream.read(9))
                log('update inc=%d' % inc)
                if not inc or pending_full:
                    pending_full = False
                    ws.send(struct.pack('>BBH', 0, 0, 1) + struct.pack('>HHHHi', 0, 0, W, H, 0) + DESKTOP)
                else:
                    # 바뀐 것 없음 — 실제 QEMU 처럼 입력 읽기를 막지 않고 조금 뒤에 답한다(막으면 입력이 50ms 씩 몰려 도착)
                    threading.Timer(0.05, lambda: ws.send(struct.pack('>BBH', 0, 0, 0))).start()
            elif t == 4:  # KeyEvent
                down, _, keysym = struct.unpack('>BHI', stream.read(7))
                log('key down=%d keysym=0x%x' % (down, keysym))
            elif t == 5:  # PointerEvent
                mask, x, y = struct.unpack('>BHH', stream.read(5))
                log('pointer mask=%d x=%d y=%d t=%.4f' % (mask, x, y, time.monotonic()))
            elif t == 6:  # ClientCutText
                n, = struct.unpack('>3xi', stream.read(7))
                data = stream.read(abs(n))
                flags = 0 if n >= 0 else struct.unpack('>I', data[:4])[0]
                if not linked or flags & CAPS:
                    pass  # 받을 곳이 없거나, 기기가 할 줄 아는 일을 알린 것이다
                elif n >= 0 or flags & PROVIDE:
                    vm.receive(data if n >= 0 else zlib.decompress(data[4:])[4:].rstrip(b'\0'))
                    ws.send(bytes([2]))  # 게스트가 벨을 울렸다(벨 검사용)
                elif flags & NOTIFY and flags & TEXT:
                    ws.send(clipboard_message(REQUEST | TEXT))
                elif flags & REQUEST and vm.clip is not None:  # QEMU 처럼 기기가 준 글은 돌려주지 않는다
                    body = vm.clip.encode() + b'\0'
                    ws.send(clipboard_message(PROVIDE | TEXT, zlib.compress(struct.pack('>I', len(body)) + body)))
            elif t == 255:  # QEMU 확장 키 이벤트
                sub, down, keysym, keycode = struct.unpack('>BHII', stream.read(11))
                log('qkey down=%d keysym=0x%x keycode=0x%x' % (down, keysym, keycode))
                vm.key(down, keycode)
            else:
                log('unknown message %d' % t)
                break
    except (EOFError, ConnectionError, OSError):
        pass
    for joined in (vm.sessions, vm.screens):
        if ws in joined:
            joined.remove(ws)
    vm.held = []  # QEMU 는 기기가 떠나면 눌린 키를 모두 뗀다
    log('closed')
