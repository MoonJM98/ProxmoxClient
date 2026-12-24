# 게스트 화면과 인증 앱 등록 — 실서버처럼 틀린 것을 거절한다.
#   gs_totp_code=654321      맞는 확인 코드(안 넣으면 123456)
import time


def flag(name, default=''):
    return STATE.STATE_FLAGS.get(name, default)


# ---- 인증 앱(TOTP) ----
TOTP = {}


@front('POST', r'/access/tfa/([^/]+)')
def add_totp(m, query, body):
    if body.get('type') != 'totp':
        return answer('POST', m.string, query, body)
    if flag('login_as', 'root@pam') != 'root@pam' and body.get('password') != 'secret':
        raise STATE.PveError(500, 'invalid credentials\n')
    if body['value'] != flag('gs_totp_code', '123456'):
        raise STATE.PveError(500, 'failed to verify TOTP challenge\n')
    entry = {'id': f'totp{len(TOTP)}', 'type': 'totp', 'description': body['description'], 'enable': 1, 'created': int(time.time())}
    TOTP.setdefault(m.group(1), []).append(entry)
    return {'id': entry['id']}


@front('GET', r'/access/tfa')
def tfa(m, query, body):
    users = answer('GET', m.string, query, body)
    return [dict(user, entries=user['entries'] + TOTP.get(user['userid'], [])) for user in users]
