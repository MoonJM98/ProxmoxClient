# 느리거나 읽지 못하는 서버 — /__fake/set?키=값. 값은 "GET /nodes/pve1/time" 처럼 '메서드 경로?쿼리' 전체에 맞춰 보는 정규식(비우면 끈다)
#   hold=…   지울 때까지 답을 붙들어 둔다
#   down=…   500 으로 거절한다
import re
import time
import urllib.parse

_ext = STATE.H.ext


def _slowed(self, method, path, body=None):
    asked = f"{method} {urllib.parse.unquote(self.path.replace('/api2/json', ''))}"

    def matches(flag):
        return not path.startswith('/__fake/') and re.fullmatch(STATE.STATE_FLAGS.get(flag) or '(?!)', asked)

    while matches('hold'):
        time.sleep(0.05)
    if matches('down'):
        self.send_error_json(500, 'got timeout')
        return True
    return _ext(self, method, path, body)


STATE.H.ext = _slowed
