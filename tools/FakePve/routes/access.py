# 로그인 화면 검사용 — /__fake/set?token_reject=1 이면 버전 조회를 401 로 거부한다(지운 API 토큰처럼)
@route('GET', r'/version')
def version(m, query, body):
    if STATE.STATE_FLAGS.get('token_reject') == '1':
        raise STATE.PveError(401, 'invalid token value!')
    return dict(version='9.0.10', release='9.0', repoid='abcdef')
