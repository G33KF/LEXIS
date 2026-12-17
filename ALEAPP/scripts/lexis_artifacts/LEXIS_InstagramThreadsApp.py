"""LEXIS: Threads from Instagram, com.instagram.threadsapp: the account of the session table of its direct.db (the
layout of Instagram's direct.db). Deleted records are carved (lexis_tables). Its direct messages, call events and threads
are read by the public scripts/artifacts/instagram.py (Instagram - Direct Messages, Direct Call Events and Direct
Threads, App com.instagram.threadsapp) and get the LEXIS columns and carving there (patches/instagram.diff,
LEXIS_Carved); this module no longer reports them."""

_PATHS = ('*/com.instagram.threadsapp/databases/direct.db*',)
_STORE = ('direct.db of com.instagram.threadsapp keeps each thread as columns and a JSON document (threads.thread_info); '
          'the session table holds the account. Only direct.db of the package was probed. ')
_TESTED = (' Real data (tier 1): the public Android 12 image (Pixel 3), one direct.db: 1 account row, no carved record.')


def _entry(name, description, notes, icon, **more):
    return {'name': name, 'description': description, 'author': '@G33KF, Claude', 'creation_date': '2026-11-14',
            'last_update_date': '2026-12-14', 'requirements': 'none', 'category': 'Threads from Instagram',
            'notes': _STORE + notes + _TESTED, 'paths': _PATHS, 'output_types': 'standard', 'artifact_icon': icon,
            **more}


__artifacts_v2__ = {
    'instagram_threadsapp_account': _entry(
        'Threads from Instagram - Account',
        'The account of the Threads from Instagram direct store: user id, username and the inbox snapshot time',
        'One row per session record (1 on the tested image). Account ID is session.user_id; Username and '
        'Full Name are those of the thread participant with that id (the inviter on the tested image), blank when no '
        'thread names it. Inbox Snapshot Time is the session JSON snapshot_at_ms (milliseconds, 13 digits) and App '
        'Version its snapshot_app_version. The rest of the session JSON (sequence ids, inbox paging keys, experiment '
        'values) is app state and is not reported.',
        'user', sample_data={'public_android_12': 'Android 12 | 1 row'}),
}

from scripts.lexis_artifacts.lexis_common import HERE, load, load_base  # pylint: disable=wrong-import-position

tables = load(HERE / 'lexis_tables.py', 'lexis_tables_helper_instagram_threadsapp')
instagram = load_base('instagram', 'lexis_instagram_base_threadsapp')
_utc, _blank, _json = tables.exact, tables.blank, tables.json_of  # times keep their sub-second part


def _str(value):
    return '' if value is None else str(value)


def _people(info):
    """user id -> (username, full name) of every participant of a thread_info, the inviter included."""
    people = {}
    for user in instagram._participants(info):  # pylint: disable=protected-access
        pk = instagram._participant_id(user)  # pylint: disable=protected-access
        if pk and pk not in people:
            people[pk] = (_str(user.get('username')), _str(user.get('full_name')))
    return people


def _account(_context, row):
    account, raw, infos = _str(row[0]), row[1], row[2]
    value = _json(raw)
    name = full = ''
    if isinstance(infos, bytes):
        infos = infos.decode('utf-8', 'replace')
    for info in (infos or '').split('\x01'):
        found = _people(_json(info)).get(account)
        if found and found[0]:
            name, full = found
            break
    return (_utc(value.get('snapshot_at_ms'), 1000), account, name, full, _blank(value.get('snapshot_app_version')))


_ACCOUNT = ("SELECT s.user_id, s.value, (SELECT group_concat(t.thread_info, char(1)) FROM threads t "
            "WHERE t.user_id IS s.user_id) FROM session s")

tables.table_artifact(globals(), 'instagram_threadsapp_account', 'direct.db',
                      (('Inbox Snapshot Time', 'datetime'), 'Account ID', 'Username', 'Full Name',
                       'App Version (snapshot)'), _ACCOUNT, _account, 'Threads from Instagram')
