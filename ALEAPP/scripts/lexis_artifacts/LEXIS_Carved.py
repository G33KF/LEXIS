"""LEXIS replacement for the message artifacts of the messaging modules below: same keys, names,
columns and conversation views, plus the recovery columns (lexis_carving.RECOVERY). The deleted
records of the SQLite databases each artifact reads are carved (scripts/lexis_artifacts/sqlite_carver.py) and read
with the artifact's own query (lexis_carving.py), so they appear in the same table and chat view,
marked and never twice. Records no single table of an app's database can claim are listed in
'<app> - Unattributed Carved Records', one per app (the name before ' - ' of its artifacts: ALEAPP files them
under generic categories such as Messaging since 2026-11). WhatsApp is handled by
LEXIS_WhatsApp, which also merges its backups. The SMS and MMS artifacts also get the SIM card of
each message (lexis_sms_sim.py)."""
import copy
import inspect
import os
import re

from scripts.ilapfuncs import artifact_processor, logfunc
from scripts.lexis_artifacts.lexis_common import HERE, load, load_base


carving = load(HERE / 'lexis_carving.py', 'lexis_carving_helper_carved')
sms_sim = load(HERE / 'lexis_sms_sim.py', 'lexis_sms_sim_helper_carved')

# Modules whose artifacts declare a conversation view, read from SQLite. Left out: WhatsApp
# (LEXIS_WhatsApp) and weChat (encrypted; LEXIS_WeChatMultiAccount carves a plaintext copy).
_MODULES = ('FacebookMessenger', 'Viber', 'bumble', 'burner', 'burnerMessages', 'discordChats', 'gettr',
            'googleChat', 'googleMessages', 'googleVoice', 'houseparty', 'imo', 'instagram', 'justalk',
            'kikMessenger', 'kleinanzeigen.de', 'knuddels', 'line', 'mewe', 'reddit', 'simplexChat', 'skype',
            'slack', 'smsmms', 'snapchat', 'teleguard', 'tikTok', 'tinder', 'LinkedIn', 'Life360')

# Per artifact key: the chat tables of its query {table: (key column, subject column)}, the cells of
# a row that name its chat, and the columns telling a reused row id from an edit {table: columns}.
# The smsmms query reads sms with no join: no chat table. sms has no AUTOINCREMENT, so a row id is
# reused: a record whose date or address differs from the live row is a deleted SMS, not an edit.
_CHATS = {}
# Carved although they declare no conversation view: they hold the call and thread rows of Threads from Instagram that
# LEXIS_InstagramThreadsApp carved before the public module read that store.
_ALSO = ('instagramDirectCalls', 'instagramDirectThreads')
_IDENTITY = {name: {'sms': ('date', 'address')} for name in ('get_sms_mms', 'get_sms_mms_combined')}

_NOTE = (' LEXIS: deleted records of the SQLite databases this artifact reads are carved (older page versions '
         'in the main file and the write-ahead log, free space of pages, freed pages) and read with the same query. '
         'A record counts as deleted only when the active database holds no row with its row id and none with the '
         'same values in a UNIQUE index; such rows have Record Status Deleted, Recovered Via carving and Recovered '
         'naming each table they need with its reliability: high (older page version, row id kept), medium (free '
         'space, row id kept), low (row id lost or record truncated; a freed page whose record fits one table only; '
         'a row id now holding another record). These columns are empty on live rows. A row id still live with '
         'another text is an older version of that row, never a deletion. Where the artifact reads the write-ahead '
         'log itself (Record Origin), a carved row equal to one it already reports is left out, and the others have '
         'Record Origin Recovered and Recovery Method LEXIS carving. ' + carving.KNOWN_LIMIT)

_RESULTS = {}


def _files(context):
    # telephony.db is only the SIM lookup of the SMS artifacts: never carved
    return [str(f) for f in context.get_files_found() if os.path.basename(str(f)) != 'telephony.db']


def _with_recovered(func, context):
    name, files = func.__name__, _files(context)
    headers, rows, source = func.__wrapped__(context)
    if not isinstance(rows, list):
        return headers, rows, source  # streamed or split HTML rows: left as the standard artifact returns them
    chats, cells = _CHATS.get(name, ({}, ()))
    result = carving.recovered_safe(lambda fs: func.__wrapped__(carving.Files(context, fs)), files, rows, context,
                                    identity=_IDENTITY.get(name), chat_tables=tuple(chats), name=name)
    _RESULTS[(name, tuple(files))] = result
    found = carving.with_origin(headers, rows, result[0])
    headers, rows = carving.marked(headers, rows, found, result.edits, tuple(chats), cells)
    sources = list(result[1])
    if name in sms_sim.ROWS:
        try:
            headers, rows, used = sms_sim.with_sim(name, context.get_files_found(), headers, rows)
            sources += used
        except Exception as ex:  # pylint: disable=broad-exception-caught
            logfunc(f'LEXIS SIM: {name}: {ex}')
            headers, rows = headers + sms_sim.HEADERS, [tuple(r) + ('',) * len(sms_sim.HEADERS) for r in rows]
    source = '\n'.join(dict.fromkeys(s for s in str(source or '').split('\n') + sources if s))
    return headers, rows, source


def _replacement(func):
    def run(context):
        return _with_recovered(func, context)
    run.__name__ = run.__qualname__ = func.__name__   # the name decides the artifact and its LAVA table
    return artifact_processor(run)


def _recovered_chats(func, key):
    """The deleted chat records of the artifact's run (run here when the artifact has not run yet)."""
    def run(context):
        if (func.__name__, tuple(_files(context))) not in _RESULTS:
            _with_recovered(func, context)
        result = _RESULTS.get((func.__name__, tuple(_files(context)))) or carving.Result([], [])
        return (carving.CHATS, carving.chat_rows(result.chats, _CHATS[func.__name__][0]),
                '\n'.join(dict.fromkeys(c['path'] for c in result.chats)))
    run.__name__ = run.__qualname__ = key
    return artifact_processor(run)


def _unattributed(key):
    """The records of the app's databases that no single table can claim."""
    def run(context):
        rows, used = [], []
        for path in carving.databases(_files(context)):
            records = carving.classify(path).unattributed
            rows += carving.unattributed(context.get_relative_path(path), records)
            used += [path] if records else []
        return carving.UNATTRIBUTED, rows, '\n'.join(used)
    run.__name__ = run.__qualname__ = key
    return artifact_processor(run)


def _extra(info, name, description, notes, paths):
    return {'name': name, 'description': description, 'author': '@G33KF, Claude', 'creation_date': '2026-11-03',
            'last_update_date': '2026-11-03', 'requirements': 'none', 'category': info['category'], 'notes': notes,
            'paths': tuple(dict.fromkeys(paths)), 'output_types': 'standard', 'artifact_icon': 'trash-2'}


_UNATTRIBUTED_NOTE = ('Records carved from the SQLite databases of this app that no single table can claim: a '
                      'freed page whose records fit more than one table (Table Candidates lists them), or a record with '
                      'NULL in a NOT NULL column, which was never a row of its table. They are not shown in any chat. '
                      'Values As Stored lists the cells as the carver read them.')
_CHATS_NOTE = ('Chat records carved from the database (Record Status Deleted in the messages artifact): each with '
               'its reliability, where the carver found it, and how many recovered message rows need it '
               '(blank: not counted). A deleted chat with no recovered message is listed too. ' + carving.KNOWN_LIMIT)

__artifacts_v2__ = {}
_APPS = {}  # app -> (category, paths)
# The app each module's carved records are named after: the category it had before LEAPP 2026-11 filed artifacts
# under generic ones (Messaging), so keys and names stay those of earlier reports. A module not listed: its
# artifact names up to ' - ', else its category.
APP_NAMES = {'FacebookMessenger': 'Facebook Messenger', 'Viber': 'Viber', 'bumble': 'Bumble', 'burner': 'Burner',
             'burnerMessages': 'Burner', 'discordChats': 'Discord Chats', 'gettr': 'GETTR',
             'googleChat': 'Google Chat', 'googleMessages': 'Google Messages', 'googleVoice': 'Google Voice',
             'houseparty': 'Houseparty', 'imo': 'IMO', 'instagram': 'Instagram', 'kikMessenger': 'Kik',
             'kleinanzeigen.de': 'kleinanzeigen.de App', 'line': 'Line', 'mewe': 'MeWe', 'reddit': 'Reddit',
             'simplexChat': 'SimpleX Chat', 'skype': 'Skype', 'slack': 'Slack', 'smsmms': 'SMS & MMS',
             'snapchat': 'Snapchat', 'teleguard': 'Teleguard', 'tikTok': 'TikTok', 'tinder': 'Tinder',
             'LinkedIn': 'LinkedIn', 'Life360': 'Life360'}


def _app(module, info):
    """The app an artifact is of: APP_NAMES, else its name up to ' - ' (Telegram - Messages), else its category."""
    return APP_NAMES.get(module) or (info['name'].split(' - ')[0].strip() if ' - ' in info.get('name', '') else info['category'])


for _name in _MODULES:
    try:
        _module = load_base(_name, f'lexis_carved_{_name.replace(".", "_")}')  # base/ or patches/: LEXIS changes
    except Exception:  # pylint: disable=broad-exception-caught
        continue  # a module whose own imports fail is left to the standard loader
    for _key, _info in getattr(_module, '__artifacts_v2__', {}).items():
        _func = getattr(_module, _key, None)
        if (('conversation' not in (_info.get('data_views') or {}) and _key not in _ALSO)
                or not hasattr(_func, '__wrapped__')
                or len(inspect.signature(_func.__wrapped__).parameters) != 1):
            continue
        _info = copy.deepcopy(_info)
        if isinstance(_info['paths'], str):  # one pattern written without a tuple: not a sequence of characters
            _info['paths'] = (_info['paths'],)
        _info['notes'] = (_info.get('notes') or '') + _NOTE
        _APPS.setdefault(_app(_name, _info), (_info['category'], []))[1].extend(_info['paths'])
        if _key in sms_sim.ROWS:
            _info['notes'] += sms_sim.NOTE
            _info['paths'] = tuple(_info['paths']) + (sms_sim.TELEPHONY,)
        _info['author'] = ', '.join(dict.fromkeys(a.strip() for a in f"{_info.get('author', '')}, @G33KF, Claude".split(',') if a.strip()))
        _info['last_update_date'] = '2026-11-03'
        __artifacts_v2__[_key] = _info
        globals()[_key] = _replacement(_func)
        if _key in _CHATS:
            _chats_key = f'{_key}_lexis_recovered_chats'
            __artifacts_v2__[_chats_key] = _extra(_info, f"{_app(_name, _info)} - Recovered Chats",
                                                  'Deleted chat records carved from the messages database.',
                                                  _CHATS_NOTE, _info['paths'])
            globals()[_chats_key] = _recovered_chats(_func, _chats_key)
for _app_name, (_category, _paths) in _APPS.items():
    _key = 'lexis_unattributed_' + re.sub(r'\W+', '_', _app_name).strip('_').lower()
    __artifacts_v2__[_key] = _extra({'category': _category}, f'{_app_name} - Unattributed Carved Records',
                                    'Carved records no single table of the database can claim.', _UNATTRIBUTED_NOTE,
                                    _paths)
    globals()[_key] = _unattributed(_key)
