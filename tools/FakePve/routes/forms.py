# 입력 창 검사용 — 서버가 값을 거절하는 경우와 느린 저장
#   이메일이 @bad 로 끝나면 칸별 까닭(errors)과 함께 400
#   /__fake/set?form_hold=1   사용자 추가의 답을 붙들어 둔다 — 0 이면 답한다(보내는 중 화면)
import time


@route('POST', r'/access/users')
def add_user(m, query, body):
    while STATE.STATE_FLAGS.get('form_hold') == '1': time.sleep(0.05)
    if body.get('email', '').endswith('@bad'):
        raise STATE.PveError(400, 'Parameter verification failed.',
                             {'email': "invalid format - value does not look like a valid email address"})
    return None
