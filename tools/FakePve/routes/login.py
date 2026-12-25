"""OpenID 로그인 — 인증 기관은 없다. 앱이 넘긴 code 가 good 이고 state 가 이번 것이면 kim@sso 로 들여보낸다."""
import urllib.parse

_STATE = 'state-1'
_REDIRECT = []


@route('POST', r'/access/openid/auth-url')
def auth_url(m, query, body):
    _REDIRECT[:] = [body['redirect-url']]
    return 'https://sso.example.com/auth?' + urllib.parse.urlencode(
        {'client_id': 'pve', 'response_type': 'code', 'state': _STATE, 'redirect_uri': body['redirect-url']})


@route('POST', r'/access/openid/login')
def openid_login(m, query, body):
    if body.get('code') != 'good' or body.get('state') != _STATE or [body.get('redirect-url')] != _REDIRECT:
        raise STATE.PveError(401, 'authentication failure')
    return {'ticket': 'PVE:kim@sso:0000::sig', 'CSRFPreventionToken': 'csrf', 'username': 'kim@sso', 'cap': {}}
