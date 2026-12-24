# 화면 공통 검사용
#   look_refuse=1      방화벽 옵션 저장을 권한이 없다고 거절한다
#   tfa_yubico=1       tfa@pam 의 2단계 인증에 Yubico 도 있다(fake_pve.py 가 읽는다)


def flag(key):
    value = STATE.STATE_FLAGS.get(key, '')
    return '' if value == '0' else value


@front('PUT', r'/nodes/[^/]+/(?:qemu|lxc)/\d+/firewall/options')
def refuse_options(m, query, body):
    if flag('look_refuse'):
        raise STATE.PveError(403, 'Permission check failed (/vms/101, VM.Config.Network)')
    return answer('PUT', m.string, query, body)
