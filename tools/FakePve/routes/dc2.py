# 데이터센터(HA·백업 작업·알림·매핑·풀·옵션)의 고치기까지 — 실서버처럼 값을 검사하고, 바꾼 것이 남는다.
# /__fake/set?키=값 :
#   pve_version=9.3.1        서버 버전(앱은 버전을 다시 읽어야 안다)
#   digest=stale             다른 사람이 그사이 바꾼 것처럼, digest 를 함께 보낸 쓰기를 거절한다
#   ha_armed=disarmed        armed·standby·disarming·disarmed (9.1 부터 펜싱 줄이 온다)
#   ha_error=101             그 게스트의 HA 상태가 오류
#   ha_conflict=apart-db     그 HA 규칙이 다른 규칙과 부딪친다
#   ha_block=1 · ha_comigrate=1   옮기기를 규칙이 막는다 · 다른 게스트가 함께 옮겨진다
#   ha_status_fail=1         HA 상태를 읽을 수 없다
#   ha_maintenance=pve2      그 노드가 HA 유지 보수 중(9.3 부터 요청한 사실도 온다)
#   vzdump_fail=pve2         그 노드가 백업을 거절한다
#   not_backed_up=3          백업 작업이 없는 게스트 수(denied 면 볼 권한이 없다)
#   node_off=pve2            그 노드에 물을 수 없다(PCI 장치 목록)
#   pools=1                  클러스터 목록의 게스트에 풀 이름이 붙고, 풀도 한 줄씩 온다
#   node_level=pve1:b        그 노드의 구독 수준(c·b·s·p)
import datetime
import io
import re
import sys
import time
import urllib.parse

FLAGS = STATE.STATE_FLAGS
NOW = int(time.time())


# ---------------------------------------------------------------- 공통
def _join_repeated(handle):
    """같은 이름으로 여러 번 온 값(배열)을 줄로 이어 한 값으로 — 공용 서버는 이름마다 첫 값만 본다."""
    def run(self):
        if 'x-www-form-urlencoded' in self.headers.get('Content-Type', ''):
            raw = self.rfile.read(int(self.headers.get('Content-Length', 0))).decode()
            joined = urllib.parse.urlencode({k: '\n'.join(v) for k, v in urllib.parse.parse_qs(raw).items()}).encode()
            self.rfile = io.BytesIO(joined)
            del self.headers['Content-Length']
            self.headers['Content-Length'] = str(len(joined))
        handle(self)
    return run


STATE.H.do_POST = _join_repeated(STATE.H.do_POST)
STATE.H.do_PUT = _join_repeated(STATE.H.do_PUT)


def _others(method, m, query, body, mine):
    """이 경로를 다음 차례로 답할 파일의 응답 — 거기에 칸을 더할 때."""
    after = [fn for _, _, fn in STATE.ROUTES].index(mine) + 1
    other = next(fn for kind, rx, fn in STATE.ROUTES[after:] if kind == method and rx.fullmatch(m.string))
    return other(m, query, body)


def version(m, query, body):
    text = FLAGS.get('pve_version')
    plain = _others('GET', m, query, body, version)
    return dict(plain, version=text, release='.'.join(text.split('.')[:2])) if text else plain


STATE.ROUTES.insert(0, ('GET', re.compile('/version'), version))  # access.py 가 먼저 답한다


def _version():
    return tuple(int(n) for n in FLAGS.get('pve_version', '9.0.10').split('.')[:2])


def _invalid(**errors):
    raise STATE.PveError(400, 'Parameter verification failed.', {k.replace('_', '-'): v for k, v in errors.items()})


def _only(body, names, since=None):
    """모르는 매개변수는 실서버처럼 400 — since 는 {이름: (주, 부)} 로, 그 버전부터 받는다."""
    since = since or {}
    unknown = [k for k in body if k not in names.split() and (k not in since or _version() < since[k])]
    if unknown:
        raise STATE.PveError(400, 'Parameter verification failed.', {
            k: 'property is not defined in schema and the schema does not allow additional properties' for k in unknown})


_REV = {}


def _digest(name):
    return f'{name}-{_REV.get(name, 1)}'


def _write(name, body):
    """digest 가 왔으면 견주고, 쓰기마다 새 digest 가 된다."""
    sent = body.pop('digest', None)
    if sent and (sent != _digest(name) or FLAGS.get('digest') == 'stale'):
        raise STATE.PveError(500, 'detected modified configuration - file changed by other user? Try again.\n')
    _REV[name] = _REV.get(name, 1) + 1


def _find(rows, key, value, what):
    row = next((r for r in rows if r[key] == value), None)
    if row is None:
        raise STATE.PveError(500, f"no such {what} '{value}'\n")
    return row


def _change(row, body, separator=','):
    for name in filter(None, body.pop('delete', '').replace('\n', separator).split(separator)):
        row.pop(name, None)
    row.update(body)


# ---------------------------------------------------------------- HA
_RESOURCES = [
    dict(sid='vm:100', type='vm', state='started', max_restart=1, max_relocate=1, comment='웹 서버'),
    dict(sid='ct:200', type='ct', state='started', max_restart=2, max_relocate=1, comment='DNS'),
    dict(sid='vm:101', type='vm', state='stopped', max_restart=1, max_relocate=1, comment='DB (점검 중)'),
]
_RULES = [
    dict(rule='pin-web', type='node-affinity', resources='vm:100', nodes='pve1:2,pve2:1', strict=1,
         comment='웹 서버는 pve1 선호'),
    dict(rule='apart-db', type='resource-affinity', resources='vm:100,vm:101', affinity='negative',
         comment='웹과 DB 분리'),
]
_HA_FIELDS = 'state max_restart max_relocate comment group digest delete'


def _node_of(sid):
    return next((g['node'] for g in STATE.GUESTS if str(g['vmid']) == sid.split(':')[1]), 'pve1')


def _ha_since():
    return {'failback': (9, 0), 'auto-rebalance': (9, 2)}


@route('GET', r'/cluster/ha/resources')
def ha_resources(m, query, body):
    return [dict(r, digest=_digest('ha')) for r in _RESOURCES]


@route('POST', r'/cluster/ha/resources')
def ha_resource_add(m, query, body):
    _only(body, 'sid type ' + _HA_FIELDS, _ha_since())
    if any(r['sid'] == body['sid'] for r in _RESOURCES):
        raise STATE.PveError(500, f"resource ID '{body['sid']}' already defined\n")
    _write('ha', body)
    _RESOURCES.append(dict(body, type=body['sid'].split(':')[0]))


@route('PUT', r'/cluster/ha/resources/([^/]+)')
def ha_resource_update(m, query, body):
    _only(body, _HA_FIELDS, _ha_since())
    row = _find(_RESOURCES, 'sid', m.group(1), 'resource')
    _write('ha', body)
    _change(row, body)


@route('DELETE', r'/cluster/ha/resources/([^/]+)')
def ha_resource_delete(m, query, body):
    _only(query, '', {'purge': (9, 1)})
    row = _find(_RESOURCES, 'sid', m.group(1), 'resource')
    _RESOURCES.remove(row)
    if query.get('purge', '1') != '1':
        return
    for rule in list(_RULES):
        left = [sid for sid in rule['resources'].split(',') if sid != row['sid']]
        if left:
            rule['resources'] = ','.join(left)
        else:
            _RULES.remove(rule)


@route('POST', r'/cluster/ha/resources/([^/]+)/(migrate|relocate)')
def ha_resource_move(m, query, body):
    row = _find(_RESOURCES, 'sid', m.group(1), 'resource')
    if FLAGS.get('ha_error') == row['sid'].split(':')[1]:
        raise STATE.PveError(500, f"service '{row['sid']}' in error state, must be disabled and fixed first\n")
    if _version() < (9, 0):
        return None
    answer = {'sid': row['sid'], 'requested-node': body['node']}
    if FLAGS.get('ha_block') == '1':
        answer['blocking-resources'] = [{'sid': 'vm:101', 'cause': 'resource-affinity'},
                                        {'sid': row['sid'], 'cause': 'node-affinity'}]
    if FLAGS.get('ha_comigrate') == '1':
        answer['comigrated-resources'] = ['ct:200', 'vm:101']
    return answer


_MAINTENANCE = []


@route('GET', r'/cluster/ha/status/current')
def ha_status(m, query, body):
    if FLAGS.get('ha_status_fail') == '1':
        raise STATE.PveError(500, 'unable to read HA manager status\n')
    armed = FLAGS.get('ha_armed', 'armed') if _version() >= (9, 1) else ''
    now = time.strftime('%a %b %d %T %Y')
    maintenance, queued = FLAGS.get('ha_maintenance', ''), None
    if _MAINTENANCE:  # HA 관리자는 요청을 다음 차례에 처리한다
        queued, enable = _MAINTENANCE.pop()
        FLAGS['ha_maintenance'] = queued if enable else ''

    def lrm(node, state):
        state = 'disarm mode' if armed == 'disarmed' else 'maintenance mode' if maintenance == node else state
        row = dict(id='lrm:' + node, type='lrm', node=node, status=f'{node} ({state}, {now})', timestamp=int(time.time()))
        if _version() >= (9, 3):
            row['maintenance-requested'] = 1 if maintenance == node else 0
            row['maintenance-request-queued'] = 1 if queued == node else 0
        return row

    def service(row):
        broken = row['sid'].split(':')[1] == FLAGS.get('ha_error')
        state = 'error' if broken else 'freeze' if armed == 'disarmed' else row['state']
        return dict(id='service:' + row['sid'], sid=row['sid'], type='service', node=_node_of(row['sid']), state=state,
                    crm_state=state, request_state=row['state'], status=f"{row['sid']} ({_node_of(row['sid'])}, {state})")

    # 서버가 순서를 정해 주지는 않는다 — 화면이 정한다
    rows = [lrm('pve2', 'idle'), *(service(r) for r in _RESOURCES),
            dict(id='master', type='master', node='pve1', timestamp=int(time.time()),
                 status=f'pve1 (active, {now})' + (f', {armed}' if armed.startswith('disarm') else '')),
            lrm('pve1', 'active'), dict(id='quorum', type='quorum', node='pve1', status='OK', quorate=1)]
    if armed:
        status = {'armed': 'armed (CRM watchdog active)', 'standby': 'standby (no active HA resources)',
                  'disarming': 'disarming, resource mode: freeze (CRM watchdog active)',
                  'disarmed': 'disarmed, resource mode: freeze (CRM watchdog released)'}[armed]
        rows.append({'id': 'fencing', 'type': 'fencing', 'node': 'pve1', 'status': status, 'armed-state': armed,
                     **({'resource_mode': 'freeze'} if armed.startswith('disarm') else {})})
    return rows


@route('POST', r'/cluster/ha/status/(arm|disarm)-ha')
def ha_arm(m, query, body):
    _only(body, 'resource-mode' if m.group(1) == 'disarm' else '')
    FLAGS['ha_armed'] = 'armed' if m.group(1) == 'arm' else 'disarmed'


@route('PUT', r'/nodes/([^/]+)/maintenance')
def ha_maintenance(m, query, body):
    _only(body, 'maintenance-mode')
    enable = body['maintenance-mode'] == 'enable'
    if enable and FLAGS.get('ha_armed', 'armed').startswith('disarm'):
        raise STATE.PveError(400, 'cannot enable maintenance mode while HA is disarmed\n')
    _MAINTENANCE.append((m.group(1), enable))


@route('GET', r'/cluster/ha/rules')
def ha_rules(m, query, body):
    def shown(rule):
        errors = {'errors': {'resources': ["resource affinity rule conflicts with rule 'pin-web'"]}}
        return dict(rule, digest=_digest('ha-rules'), **(errors if FLAGS.get('ha_conflict') == rule['rule'] else {}))
    return [shown(rule) for rule in _RULES]


@route('POST', r'/cluster/ha/rules')
def ha_rule_add(m, query, body):
    _write('ha-rules', body)
    _RULES.append(dict(body))


@route('PUT', r'/cluster/ha/rules/([^/]+)')
def ha_rule_update(m, query, body):
    row = _find(_RULES, 'rule', m.group(1), 'rule')
    _write('ha-rules', body)
    _change(row, body)


@route('DELETE', r'/cluster/ha/rules/([^/]+)')
def ha_rule_delete(m, query, body):
    _RULES.remove(_find(_RULES, 'rule', m.group(1), 'rule'))


_GROUPS = [dict(group='prefer-pve1', nodes='pve1:2,pve2:1', restricted=0, nofailback=0, comment='pve1 우선')]


@route('GET', r'/cluster/ha/groups')
def ha_groups(m, query, body):
    if _version() >= (9, 0):
        raise STATE.PveError(500, 'cannot index groups: ha groups have been migrated to rules\n')
    return [dict(g, digest=_digest('ha-groups')) for g in _GROUPS]


@route('PUT', r'/cluster/ha/groups/([^/]+)')
def ha_group_update(m, query, body):
    row = _find(_GROUPS, 'group', m.group(1), 'ha group')
    _write('ha-groups', body)
    _change(row, body)


# ---------------------------------------------------------------- 백업 작업
_JOBS = [
    {'id': 'backup-weekly-all', 'type': 'vzdump', 'enabled': 1, 'schedule': 'sat 02:00', 'storage': 'nas', 'all': 1,
     'exclude': '9000', 'mode': 'snapshot', 'compress': 'zstd', 'notes-template': '{{guestname}}',
     'prune-backups': {'keep-last': 3, 'keep-weekly': 4}, 'comment': 'Weekly full backup (templates excluded)'},
    {'id': 'backup-db-daily', 'type': 'vzdump', 'enabled': 1, 'schedule': '21:00', 'storage': 'nas', 'node': 'pve1',
     'vmid': '101,999', 'mode': 'snapshot', 'compress': 'zstd', 'comment': 'Database, daily'},
    {'id': 'backup-prod-pool', 'type': 'vzdump', 'enabled': 0, 'schedule': 'mon..fri 23:30', 'storage': 'pbs-main',
     'pool': 'prod', 'mode': 'stop', 'prune-backups': {'keep-all': 1}},
]
_JOB_FIELDS = ('all bwlimit comment compress delete enabled exclude exclude-path fleecing id ionice lockwait mailnotification '
               'mailto mode node notes-template notification-mode pbs-change-detection-mode performance pigz pool protected '
               'prune-backups quiet remove repeat-missed schedule script stdexcludes stop stopwait storage tmpdir vmid zstd')


def _parse_properties(body):
    """서버는 이 값들을 읽을 때 객체로 준다."""
    for key in ('prune-backups', 'fleecing', 'performance'):
        if key in body:
            body[key] = dict(part.split('=', 1) for part in body[key].split(','))


def _check_job(body):
    if 'schedule' in body:
        _runs(body['schedule'], 1)
    if 'notes-template' in body and '\n' in body['notes-template']:
        _invalid(notes_template='value must be a single line')
    fleecing = body.get('fleecing', '')
    if 'enabled=1' in fleecing and 'storage=' not in fleecing:
        _invalid(fleecing="fleecing enabled, but no storage specified")


@route('GET', r'/cluster/backup')
def backup_jobs(m, query, body):
    return [dict(job, **{'next-run': _runs(job['schedule'], 1)[0]}) for job in _JOBS]


@route('POST', r'/cluster/backup')
def backup_job_add(m, query, body):
    _only(body, _JOB_FIELDS)
    _check_job(body)
    _parse_properties(body)
    _JOBS.append({'id': f'backup-{len(_JOBS):04x}', 'type': 'vzdump', 'enabled': 1, **body})


@route('GET', r'/cluster/backup/([^/]+)')
def backup_job(m, query, body):
    return _find(_JOBS, 'id', m.group(1), 'job')


@route('PUT', r'/cluster/backup/([^/]+)')
def backup_job_update(m, query, body):
    _only(body, _JOB_FIELDS)
    _check_job(body)
    _parse_properties(body)
    _change(_find(_JOBS, 'id', m.group(1), 'job'), body)


@route('DELETE', r'/cluster/backup/([^/]+)')
def backup_job_delete(m, query, body):
    _JOBS.remove(_find(_JOBS, 'id', m.group(1), 'job'))


@route('GET', r'/cluster/backup-info/not-backed-up')
def backup_not_backed_up(m, query, body):
    count = FLAGS.get('not_backed_up')
    if count == 'denied':
        raise STATE.PveError(403, 'Permission check failed (/, Sys.Audit)\n')
    covered = {vmid for job in _JOBS for vmid in job.get('vmid', '').split(',')}
    guests = [g for g in STATE.GUESTS if g['vmid'] in (102, 9000) and str(g['vmid']) not in covered]
    if count and count != '-':
        guests = STATE.GUESTS[:int(count)]
    return [dict(vmid=g['vmid'], name=g['name'], type=g['type']) for g in guests]


# 받아들인 뒤의 작업은 zz_guest.py 가 만든다
@route('POST', r'/nodes/([^/]+)/vzdump')
def backup_run(m, query, body):
    sys.stderr.write("MANAGE vzdump compress=%s\n" % body.get('compress', '(none)'))
    if FLAGS.get('vzdump_fail') == m.group(1):
        raise STATE.PveError(500, f"could not activate storage '{body.get('storage')}': storage is not online\n")


# ---------------------------------------------------------------- 일정
_WORDS = {'minutely': '*:*', 'hourly': '*:00', 'daily': '00:00', 'weekly': 'mon 00:00', 'monthly': '*-1 00:00',
          'yearly': '1-1 00:00'}
_DAYS = ['mon', 'tue', 'wed', 'thu', 'fri', 'sat', 'sun']


def _numbers(text, low, high):
    """'*', '*/15', '7..18', '7..18/2', '0,30' → 그 값들."""
    found = set()
    for part in text.split(','):
        part, _, step = part.partition('/')
        first, _, last = part.partition('..')
        if first == '*':
            first, last = low, high
        elif step and not last:
            last = high
        found.update(range(int(first), int(last or first) + 1, int(step or 1)))
    if not found or min(found) < low or max(found) > high:
        raise ValueError(text)
    return found


def _runs(schedule, count):
    """systemd 달력식의 일부만 — 요일, 월-일, 시:분."""
    try:
        days, months, dates = set(range(7)), set(range(1, 13)), set(range(1, 32))
        hours, minutes = {0}, {0}
        words = _WORDS.get(schedule, schedule).split()
        if not words:
            raise ValueError(schedule)
        for word in words:
            if word[:3] in _DAYS:
                days = _numbers(','.join('..'.join(str(_DAYS.index(d)) for d in part.split('..')) for part in word.split(',')), 0, 6)
            elif '-' in word:
                *month, date = word.split('-')
                months = _numbers(month[-1], 1, 12) if month else months
                dates = _numbers(date, 1, 31)
            elif ':' in word:
                hour, minute = word.split(':')
                hours, minutes = _numbers(hour, 0, 23), _numbers(minute, 0, 59)
            else:
                hours, minutes = set(range(24)), _numbers(word, 0, 59)
    except ValueError:
        _invalid(schedule=f"invalid format - unable to parse calendar event '{schedule}'")
    runs, day = [], datetime.datetime.now().replace(hour=0, minute=0, second=0, microsecond=0)
    for _ in range(366 * 4):
        if day.weekday() in days and day.month in months and day.day in dates:
            for hour in sorted(hours):
                for minute in sorted(minutes):
                    at = int(day.replace(hour=hour, minute=minute).timestamp())
                    if at > time.time():
                        runs.append(at)
                    if len(runs) == count:
                        return runs
        day += datetime.timedelta(days=1)
    return runs


@route('GET', r'/cluster/jobs/schedule-analyze')
def schedule_analyze(m, query, body):
    return [dict(timestamp=at, utc=time.strftime('%a %b %d %T %Y', time.gmtime(at)))
            for at in _runs(query['schedule'], int(query.get('iterations', '10')))]


# ---------------------------------------------------------------- 알림
_MAIL = 'author comment delete digest disable from-address mailto mailto-user name'
_ENDPOINT_FIELDS = {
    'sendmail': _MAIL,
    'smtp': _MAIL + ' mode password port server username',
    'gotify': 'comment delete digest disable name server token',
    'webhook': 'body comment delete digest disable header method name secret url',
}
_ENDPOINTS = [
    {'name': 'mail-to-root', 'type': 'sendmail', 'origin': 'builtin', 'mailto-user': ['root@pam'],
     'comment': 'Send mails to root@pam\'s email address'},
    {'name': 'mail-admin', 'type': 'sendmail', 'origin': 'user-created', 'mailto-user': ['root@pam', 'alice@pve'],
     'mailto': ['ops@example.com'], 'comment': '관리자 메일'},
    {'name': 'gotify', 'type': 'gotify', 'origin': 'user-created', 'server': 'https://gotify.example.com', 'disable': 1,
     'comment': '푸시 알림(꺼짐)'},
    {'name': 'chat-hook', 'type': 'webhook', 'origin': 'user-created', 'method': 'post',
     'url': 'https://chat.example.com/hooks/{{ secrets.token }}', 'body': 'eyJ0ZXh0IjogInt7IHRpdGxlIH19In0=',
     'header': ['name=Content-Type,value=YXBwbGljYXRpb24vanNvbg=='], 'secret': ['name=token', 'name=channel'],
     'comment': '업무 대화방'},
]
_OLD_CONDITIONS = 'match-severity match-field match-calendar mode invert-match'
_MATCHERS = [
    {'name': 'default-matcher', 'origin': 'modified-builtin', 'mode': 'all', 'target': ['mail-admin'],
     'comment': 'Route all notifications to mail-to-root'},
    {'name': 'backup-hours', 'origin': 'user-created', 'target': ['mail-admin', 'chat-hook'], 'comment': '업무 시간 백업',
     'expression': '{"all-of":[{"any-of":[{"match":{"type":"calendar","schedule":"mon..fri 09:00-17:00"}},'
                   '{"match":{"type":"severity","severities":["warning","error"]}}]},'
                   '{"match":{"type":"field","field":"type","values":["vzdump"]}}]}'},
    {'name': 'nightly', 'origin': 'user-created', 'mode': 'any', 'target': ['gotify'], 'comment': '밤 작업',
     'match-severity': ['error,unknown'], 'match-calendar': ['mon..fri 22:00-23:30'],
     'match-field': ['exact:type=replication,vzdump', 'regex:hostname=^pve']},
]


def _split(body, names):
    for name in names.split():
        if name in body:
            body[name] = body[name].split('\n')


def _check_endpoint(kind, body):
    _only(body, _ENDPOINT_FIELDS[kind])
    _split(body, 'mailto mailto-user header secret')
    for name in ('mailto', 'mailto-user'):
        for text in body.get(name, []):
            if not re.fullmatch(r'[^\s,;@]+(@[^\s,;@]+)?', text):
                _invalid(**{name.replace('-', '_'): 'invalid format - value does not look like a valid email address or user name'})


def _keep_secrets(row, body):
    """값 없이 이름만 온 것은 지금 값을 그대로 둔다. 읽을 때는 이름만 준다."""
    known = {text.split(',')[0] for text in row.get('secret', [])}
    for text in body.get('secret', []):
        if ',value=' not in text and text not in known:
            raise STATE.PveError(400, f"could not set secret: no value for '{text}'\n")
    if 'secret' in body:
        body['secret'] = [text.split(',')[0] for text in body['secret']]


@route('GET', r'/cluster/notifications/targets')
def notify_targets(m, query, body):
    return [{k: r[k] for k in ('name', 'type', 'origin', 'disable', 'comment') if k in r} for r in _ENDPOINTS]


@route('POST', r'/cluster/notifications/endpoints/(sendmail|smtp|gotify|webhook)')
def notify_endpoint_add(m, query, body):
    _check_endpoint(m.group(1), body)
    _keep_secrets({}, body)
    _ENDPOINTS.append(dict(body, type=m.group(1), origin='user-created'))


@route('GET', r'/cluster/notifications/endpoints/(sendmail|smtp|gotify|webhook)/([^/]+)')
def notify_endpoint(m, query, body):
    row = _find(_ENDPOINTS, 'name', m.group(2), 'endpoint')
    return {k: v for k, v in row.items() if k not in ('type', 'origin', 'token', 'password')} | {'digest': _digest('notify')}


@route('PUT', r'/cluster/notifications/endpoints/(sendmail|smtp|gotify|webhook)/([^/]+)')
def notify_endpoint_update(m, query, body):
    row = _find(_ENDPOINTS, 'name', m.group(2), 'endpoint')
    _check_endpoint(m.group(1), body)
    _keep_secrets(row, body)
    _write('notify', body)
    _change(row, body)
    if row['origin'] == 'builtin':
        row['origin'] = 'modified-builtin'


def _remove_notify(rows, name, what):
    row = _find(rows, 'name', name, what)
    if row['origin'] == 'builtin':
        raise STATE.PveError(400, f"could not delete '{name}': built-in {what}\n")
    if row['origin'] == 'modified-builtin':
        row['origin'] = 'builtin'
    else:
        rows.remove(row)


@route('DELETE', r'/cluster/notifications/endpoints/(sendmail|smtp|gotify|webhook)/([^/]+)')
def notify_endpoint_delete(m, query, body):
    _remove_notify(_ENDPOINTS, m.group(2), 'endpoint')


def _check_matcher(body):
    _only(body, 'name comment delete digest disable target ' + _OLD_CONDITIONS, {'expression': (9, 3)})
    _split(body, 'target match-severity match-field match-calendar')


def _check_conditions(row):
    if 'expression' in row and any(name in row for name in _OLD_CONDITIONS.split()):
        raise STATE.PveError(400, "could not update matcher: 'expression' is mutually exclusive with "
                                  "'match-*', 'mode' and 'invert-match'\n")


@route('GET', r'/cluster/notifications/matchers')
def notify_matchers(m, query, body):
    return _MATCHERS


@route('POST', r'/cluster/notifications/matchers')
def notify_matcher_add(m, query, body):
    _check_matcher(body)
    _check_conditions(body)
    _MATCHERS.append(dict(body, origin='user-created'))


@route('GET', r'/cluster/notifications/matchers/([^/]+)')
def notify_matcher(m, query, body):
    row = _find(_MATCHERS, 'name', m.group(1), 'matcher')
    return {k: v for k, v in row.items() if k != 'origin'} | {'digest': _digest('notify')}


@route('PUT', r'/cluster/notifications/matchers/([^/]+)')
def notify_matcher_update(m, query, body):
    row = _find(_MATCHERS, 'name', m.group(1), 'matcher')
    _check_matcher(body)
    changed = dict(row)
    _write('notify', body)
    _change(changed, body)
    _check_conditions(changed)
    row.clear()
    row.update(changed)
    if row['origin'] == 'builtin':
        row['origin'] = 'modified-builtin'


@route('DELETE', r'/cluster/notifications/matchers/([^/]+)')
def notify_matcher_delete(m, query, body):
    _remove_notify(_MATCHERS, m.group(1), 'matcher')


@route('GET', r'/cluster/notifications/matcher-field-values')
def notify_field_values(m, query, body):
    kinds = ('package-updates', 'fencing', 'multipath', 'replication', 'vzdump', 'system-mail')
    return [dict(field='type', value=kind) for kind in kinds] + \
        [dict(field='job-id', value=job['id'], comment=job.get('comment')) for job in _JOBS] + \
        [dict(field='hostname', value=name) for name in ('pve1', 'pve2')]


# ---------------------------------------------------------------- 리소스 매핑
_MAPPINGS = {
    'pci': [dict(id='gpu-rtx', map=['node=pve1,path=0000:01:00.0,id=10de:2684,iommugroup=1'], description='RTX 4090')],
    'usb': [dict(id='usb-yubikey', map=['node=pve2,id=1050:0407'], description='YubiKey')],
    'dir': [dict(id='share-nas', map=['node=pve1,path=/mnt/nas'], description='NAS 공유 폴더')],
}


@route('GET', r'/nodes/([^/]+)/hardware/pci')
def host_pci(m, query, body):
    if FLAGS.get('node_off') == m.group(1):
        raise STATE.PveError(595, 'No route to host')
    rows = _others('GET', m, query, body, host_pci)
    return [dict(r, vendor='0x' + r['vendor'].removeprefix('0x'), device='0x' + r['device'].removeprefix('0x'),
                 subsystem_vendor='0x1462', subsystem_device='0x8c96') for r in rows] + \
        [dict(id='0000:41:00.0', vendor='0x10de', device='0x2235', vendor_name='NVIDIA Corporation', device_name='GA102GL [A40]',
              **{'class': '0x030200'}, iommugroup=-1, mdev=1)]


@route('GET', r'/cluster/mapping/(pci|usb|dir)')
def mappings(m, query, body):
    return _MAPPINGS[m.group(1)]


@route('POST', r'/cluster/mapping/(pci|usb|dir)')
def mapping_add(m, query, body):
    _only(body, 'id map description mdev live-migration-capable')
    _write('mapping-' + m.group(1), body)
    _MAPPINGS[m.group(1)].append(dict(body, map=body['map'].split('\n')))


@route('GET', r'/cluster/mapping/(pci|usb|dir)/([^/]+)')
def mapping(m, query, body):
    row = _find(_MAPPINGS[m.group(1)], 'id', m.group(2), 'mapping')
    return dict(row, digest=_digest('mapping-' + m.group(1)))


@route('PUT', r'/cluster/mapping/(pci|usb|dir)/([^/]+)')
def mapping_update(m, query, body):
    _only(body, 'map description mdev live-migration-capable delete digest')
    row = _find(_MAPPINGS[m.group(1)], 'id', m.group(2), 'mapping')
    _write('mapping-' + m.group(1), body)
    _split(body, 'map')
    _change(row, body)


@route('DELETE', r'/cluster/mapping/(pci|usb|dir)/([^/]+)')
def mapping_delete(m, query, body):
    rows = _MAPPINGS[m.group(1)]
    rows.remove(_find(rows, 'id', m.group(2), 'mapping'))


# ---------------------------------------------------------------- 복제 작업·ACME 플러그인·CPU 모델
_REPLICATION = [
    {'id': '100-0', 'guest': '100', 'jobnum': 0, 'type': 'local', 'source': 'pve1', 'target': 'pve2', 'schedule': '*/15',
     'comment': 'web-01 standby'},
    {'id': '101-0', 'guest': '101', 'jobnum': 0, 'type': 'local', 'source': 'pve1', 'target': 'pve2', 'schedule': '*/30',
     'disable': 1, 'rate': '50'},
]


def _check_replication(body, names):
    _only(body, 'comment disable rate schedule skip-freeze-fs source ' + names)
    if 'schedule' in body:
        _runs(body['schedule'], 1)


@route('GET', r'/cluster/replication')
def replication(m, query, body):
    return _REPLICATION


@route('POST', r'/cluster/replication')
def replication_add(m, query, body):
    _check_replication(body, 'id type target')
    _REPLICATION.append(dict(body, guest=body['id'].split('-')[0], jobnum=int(body['id'].split('-')[1])))


@route('GET', r'/cluster/replication/([^/]+)')
def replication_job(m, query, body):
    return dict(_find(_REPLICATION, 'id', m.group(1), 'replication job'), digest=_digest('replication'))


@route('PUT', r'/cluster/replication/([^/]+)')
def replication_update(m, query, body):
    _check_replication(body, 'delete digest')
    row = _find(_REPLICATION, 'id', m.group(1), 'replication job')
    _write('replication', body)
    _change(row, body)


_PLUGINS = [
    {'plugin': 'cf-dns', 'type': 'dns', 'api': 'cf', 'validation-delay': 30, 'nodes': 'pve1', 'data': 'Q0ZfVG9rZW49dGVzdA=='},
    {'plugin': 'standalone', 'type': 'standalone', 'disable': 1},
]


@route('GET', r'/cluster/acme/plugins')
def acme_plugins(m, query, body):
    return [dict(row, digest=_digest('acme')) for row in _PLUGINS]


@route('PUT', r'/cluster/acme/plugins/([^/]+)')
def acme_plugin_update(m, query, body):
    _only(body, 'api data delete digest disable nodes validation-delay')
    row = _find(_PLUGINS, 'plugin', m.group(1), 'plugin')
    _write('acme', body)
    _change(row, body)


# 서버는 이름 앞에 custom- 을 붙여 준다. 받을 때는 붙어 있어도, 없어도 된다
_CPU_MODELS = [
    {'cputype': 'custom-lab-epyc', 'reported-model': 'EPYC-Rome', 'flags': '+aes;-avx2', 'hidden': 0, 'phys-bits': 'host'},
    {'cputype': 'custom-lab-xeon-legacy', 'reported-model': 'Skylake-Server', 'flags': '-pcid', 'hidden': 1, 'phys-bits': '40'},
]
_CPU_FIELDS = 'reported-model flags hidden phys-bits guest-phys-bits hv-vendor-id level '


@route('GET', r'/cluster/qemu/custom-cpu-models')
def cpu_models(m, query, body):
    return [dict(row, digest=_digest('cpu')) for row in _CPU_MODELS]


@route('POST', r'/cluster/qemu/custom-cpu-models')
def cpu_model_add(m, query, body):
    _only(body, 'cputype ' + _CPU_FIELDS)
    if not body.get('reported-model'):
        _invalid(reported_model='property is missing and it is not optional')
    _CPU_MODELS.append(dict(body, cputype='custom-' + body['cputype'].removeprefix('custom-')))


@route('PUT', r'/cluster/qemu/custom-cpu-models/([^/]+)')
def cpu_model_update(m, query, body):
    _only(body, 'delete digest ' + _CPU_FIELDS)
    if 'reported-model' in body.get('delete', ''):
        raise STATE.PveError(500, "cannot delete required property 'reported-model'\n")
    row = _find(_CPU_MODELS, 'cputype', 'custom-' + m.group(1).removeprefix('custom-'), 'custom CPU model')
    _write('cpu', body)
    _change(row, body)


# ---------------------------------------------------------------- 메트릭 서버
_METRICS = [
    {'id': 'influx1', 'type': 'influxdb', 'server': '10.0.0.5', 'port': 8086, 'influxdbproto': 'https',
     'organization': 'lab', 'bucket': 'pve', 'verify-certificate': 0},
    {'id': 'graphite1', 'type': 'graphite', 'server': '10.0.0.6', 'port': 2003, 'disable': 1},
]
_METRIC_FIELDS = {
    'influxdb': 'api-path-prefix bucket influxdbproto max-body-size mtu organization timeout token verify-certificate ',
    'graphite': 'mtu path proto timeout ',
}


@route('GET', r'/cluster/metrics/server')
def metric_servers(m, query, body):
    return _METRICS


@route('GET', r'/cluster/metrics/server/([^/]+)')
def metric_server(m, query, body):
    return _find(_METRICS, 'id', m.group(1), 'server config')


@route('POST', r'/cluster/metrics/server/([^/]+)')
def metric_server_add(m, query, body):
    _only(body, 'type server port disable ' + _METRIC_FIELDS[body['type']])
    _METRICS.append(dict(body, id=m.group(1)))


@route('PUT', r'/cluster/metrics/server/([^/]+)')
def metric_server_update(m, query, body):
    row = _find(_METRICS, 'id', m.group(1), 'server config')
    _only(body, 'server port disable delete digest ' + _METRIC_FIELDS[row['type']])
    _change(row, body)


# ---------------------------------------------------------------- 옵션
_OPTIONS = {}
_OPTION_OBJECTS = 'migration replication ha crs next-id u2f webauthn tag-style user-tag-access'.split()


@route('GET', r'/cluster/options')
def options(m, query, body):
    merged = {**_others('GET', m, query, body, options), **_OPTIONS}
    return {k: v for k, v in merged.items() if v is not None}


@route('PUT', r'/cluster/options')
def options_update(m, query, body):
    for name in filter(None, body.pop('delete', '').split(',')):
        _OPTIONS[name] = None
    for name, value in body.items():
        _OPTIONS[name] = dict(p.split('=', 1) for p in value.split(',')) if name in _OPTION_OBJECTS else value


# ---------------------------------------------------------------- 일괄 작업
def _bulk_task(node, kind):
    upid = STATE.upid(node, kind, '')
    STATE.PENDING[upid] = dict(start=time.time(), done=time.time() + 0.6, apply=lambda: None, exit='OK')
    return upid


_NODE_BULK = {'startall': 'force', 'stopall': 'timeout force-stop', 'suspendall': '', 'migrateall': 'target with-local-disks maxworkers'}


@route('POST', r'/nodes/([^/]+)/(startall|stopall|suspendall|migrateall)')
def bulk_on_node(m, query, body):
    _only(body, 'vms ' + _NODE_BULK[m.group(2)], {'max-workers': (9, 1)})
    return _bulk_task(m.group(1), m.group(2))


_CLUSTER_BULK = {'start': 'timeout', 'shutdown': 'timeout force-stop', 'suspend': 'to-disk statestorage',
                 'migrate': 'target online with-local-disks'}


@route('POST', r'/cluster/bulk-action/guest/(start|shutdown|suspend|migrate)')
def bulk_on_cluster(m, query, body):
    _only(body, 'vms maxworkers ' + _CLUSTER_BULK[m.group(1)], {'max-workers': (9, 1)})
    return _bulk_task('pve1', 'bulk-' + m.group(1))


@route('GET', r'/cluster/log')
def cluster_log(m, query, body):
    rows = [dict(row, pid=2212) for row in _others('GET', m, query, body, cluster_log)]
    return rows + [
        dict(uid='9', time=NOW - 60, node='pve2', user='root@pam', tag='pmxcfs', pid=981, pri='3', msg='[status] crit: cpg_send_message failed: 6'),
        dict(uid='8', time=NOW - 90, node='pve1', user='root@pam', tag='pve-firewall', pid=1204, pri='4', msg='firewall update time (6.1 seconds)')]


# ---------------------------------------------------------------- 풀
_POOLS = {
    'prod': dict(comment='운영 게스트', members=['100', '200', 'nas', 'vnet/zone1/vnet0']),
    'dev': dict(comment='개발 샌드박스', members=['102', 'nas']),
    'backup': dict(comment='', members=['nas']),
}


def _member(name):
    guest = next((g for g in STATE.GUESTS if str(g['vmid']) == name), None)
    if guest:
        return guest
    if name.startswith('vnet/'):
        zone, vnet, *tag = name.split('/')[1:]
        return {'id': 'network/' + name, 'type': 'network', 'network-type': 'vnet', 'network': name,
                'text': f"{'.'.join([vnet, *tag])} ({zone})"}
    return next(s for s in STATE.STOR if s['storage'] == name)


@route('GET', r'/cluster/status')
def cluster_status(m, query, body):
    rows = _others('GET', m, query, body, cluster_status)
    return [dict(row, **{'cluster-id': '8d3c1f0a6b2e4c5d'}) if row['type'] == 'cluster' and _version() >= (9, 2) else row for row in rows]


@route('GET', r'/cluster/resources')
def cluster_resources(m, query, body):
    rows = _others('GET', m, query, body, cluster_resources)
    node, _, level = FLAGS.get('node_level', '').partition(':')
    rows = [dict(r, level=level) if r['type'] == 'node' and r['node'] == node else r for r in rows]
    if not FLAGS.get('pools'):
        return rows
    pool_of = {name: pool for pool, row in _POOLS.items() for name in row['members']}
    rows = [dict(r, pool=pool_of[str(r['vmid'])]) if str(r.get('vmid')) in pool_of else r for r in rows]
    return rows + [dict(id='/pool/' + pool, type='pool', pool=pool) for pool in _POOLS if 'type' not in query]


@route('GET', r'/pools')
def pools(m, query, body):
    name = query.get('poolid')
    if name is None:
        return [dict(poolid=pool, comment=row['comment']) for pool, row in _POOLS.items()]
    if name not in _POOLS:
        raise STATE.PveError(500, f"no such pool '{name}'\n")
    return [dict(poolid=name, comment=_POOLS[name]['comment'], members=[_member(x) for x in _POOLS[name]['members']])]


@route('POST', r'/pools')
def pool_create(m, query, body):
    _only(body, 'poolid comment')
    name = body['poolid']
    if not re.fullmatch(r'[A-Za-z0-9._-]+(/[A-Za-z0-9._-]+){0,2}', name):
        _invalid(poolid=f"invalid format - value '{name}' does not look like a valid pool name")
    parent = name.rpartition('/')[0]
    if parent and parent not in _POOLS:
        raise STATE.PveError(500, f"create pool failed: parent '{parent}' of pool '{name}' does not exist\n")
    _POOLS[name] = dict(comment=body.get('comment', ''), members=[])


@route('PUT', r'/pools')
def pool_update(m, query, body):
    _only(body, 'poolid comment vms storage delete allow-move', {'network': (9, 2)})
    pool = _POOLS[body['poolid']]
    names = [n for key in ('vms', 'storage', 'network') for n in body.get(key, '').split(',') if n]
    for name in names:
        owner = next((p for p, row in _POOLS.items() if name in row['members'] and name.isdigit()), None)
        if body.get('delete') == '1':
            if name in pool['members']:
                pool['members'].remove(name)
        elif owner and owner != body['poolid'] and body.get('allow-move') != '1':
            raise STATE.PveError(500, f"update pools failed: VM {name} is already a member of pool '{owner}'\n")
        else:
            if owner:
                _POOLS[owner]['members'].remove(name)
            if name not in pool['members']:
                pool['members'].append(name)
    if 'comment' in body:
        pool['comment'] = body['comment']
