"""LEXIS: SMS Messages - Recovered Records gets a conversation view, so its messages read as chats
too (one chat per thread; Type 2 is a sent message in the telephony provider's sms table), plus
Record Status and In SMS Messages (lexis_carving, LEXIS_Carved's call). SMS Backup and Restore
Messages is no longer wrapped: the public artifact declares the same conversation view.
recoveredSms is a LEXIS module kept in wrapped/, which the plugin loader does not read, so that its key is
published only from here (Call Logs - Recovered Records is its own module, recoveredCalls)."""
import copy
import functools

from scripts.ilapfuncs import artifact_processor, logfunc
from scripts.lexis_artifacts.lexis_common import HERE, load


_VIEWS = {
    ('recoveredSms', 'recoveredSms'): {
        "conversationDiscriminatorColumn": "Thread ID",
        "textColumn": "Body",
        "directionColumn": "Type",
        "directionSentValue": "2",
        "timeColumn": "Date",
        "senderColumn": "Address",
        "sentMessageStaticLabel": "Local User",
    },
}
# LEXIS modules that the plugin loader does not load on their own: their artifacts are published from here
_FOLDER = {'recoveredSms': f'{HERE.name}/wrapped'}


@functools.lru_cache(maxsize=None)
def _load(name, folder='artifacts'):
    return load(HERE.parent / folder / f'{name}.py', f'lexis_smsviews_{name}')


_COMBINED = 'get_sms_mms_combined'   # 'SMS and MMS Messages'
_MATCH = ('Date', 'Address', 'Body', 'Thread ID')
# Tells a reused row id from an edit: the sms table has no AUTOINCREMENT, so after the newest SMS is
# deleted the next one takes its _id; an update of a row keeps its date and address.
_IDENTITY = {'sms': ('date', 'address')}


def _in_sms(carved, smsmms, context, files):
    """{(database fingerprint, Date, Address, Body, Thread ID)} of the SMS rows LEXIS_Carved's
    recovered() adds to 'SMS and MMS Messages' for these databases: the same call (its identity and
    chat tables, without the SIM columns), run here because the plugin loader's LEXIS_Carved and its
    results are not reachable from this module. None when it cannot be run."""
    # pylint: disable=protected-access
    func, carving = smsmms.get_sms_mms_combined.__wrapped__, carved.carving
    try:
        headers, rows, _ = func(carving.Files(context, files))
        if not isinstance(rows, list):
            return set()  # LEXIS_Carved leaves streamed rows uncarved
        result = carving.recovered(lambda fs: func(carving.Files(context, fs)), files, rows, context,
                                   identity=carved._IDENTITY.get(_COMBINED),
                                   chat_tables=tuple(carved._CHATS.get(_COMBINED, ({}, ()))[0]),
                                   name=f'{_COMBINED} (In SMS Messages)')
        names = carving.header_names(headers)
        cells, kind, table = [names.index(c) for c in _MATCH], names.index('Message Type'), names.index('Source Table')
    except Exception as ex:  # pylint: disable=broad-exception-caught
        logfunc(f'LEXIS SMS Recovered Records: SMS and MMS Messages not carved: {ex}')
        return None
    # one storage view of a database is read once there: matched by fingerprint, not by path
    return {(carving._fingerprint(f[2]),) + tuple(f[0][i] for i in cells) for f in result[0]
            if f[0][kind] == 'SMS' and f[0][table] == 'sms'}


def _with_status(context, headers, rows):
    """recoveredSms rows + Record Status (lexis_carving's classification of the same carver record,
    matched by origin, page and offset) and In SMS Messages."""
    headers = tuple(headers) + ('Record Status', 'In SMS Messages')
    try:
        carved, smsmms = _load('LEXIS_Carved', HERE.name), _load('smsmms')
    except Exception as ex:  # pylint: disable=broad-exception-caught
        logfunc(f'LEXIS SMS Recovered Records: records not classified: {ex}')
        return headers, [tuple(r) + ('', '') for r in rows]
    names = carved.carving.header_names(headers)
    at = [names.index(c) for c in ('Source File', 'Origin', 'Page', 'Offset')]
    files = [str(f) for f in context.get_files_found()]
    in_sms = _in_sms(carved, smsmms, context, files)
    no = '' if in_sms is None else 'No'
    default, status = {}, {}
    for path in (f for f in files if f.endswith('mmssms.db')):
        rel = context.get_relative_path(path)
        try:
            found = carved.carving.classify(path, identity=_IDENTITY)
            print_ = carved.carving._fingerprint(path)  # pylint: disable=protected-access
        except Exception as ex:  # pylint: disable=broad-exception-caught
            logfunc(f'LEXIS SMS Recovered Records: {rel} not compared with the active database: {ex}')
            default[rel] = ('Not compared', no)
            continue
        # the sms table is compared only when the active database could be read
        default[rel] = ('' if 'sms' in found.live else 'Not compared', no)
        for record, _ in found.earlier.get('sms', ()):
            status[(rel, record['origin'], record['page'], record['offset'])] = ('Earlier version', no)
        for record in found.deleted.get('sms', ()):
            v = record['values']
            row = (print_, smsmms._ms_to_utc(v.get('date')), v.get('address'), v.get('body'), v.get('thread_id'))  # pylint: disable=protected-access
            status[(rel, record['origin'], record['page'], record['offset'])] = (
                'Deleted', 'Yes' if in_sms and row in in_sms else no)
    return headers, [tuple(r) + status.get(tuple(r[i] for i in at), default.get(r[at[0]], ('', ''))) for r in rows]


def _replacement(func):
    def run(context):
        headers, rows, source = func.__wrapped__(context)
        if func.__name__ == 'recoveredSms':
            headers, rows = _with_status(context, headers, rows)
        return headers, rows, source
    run.__name__ = run.__qualname__ = func.__name__   # the name decides the artifact and its LAVA table
    return artifact_processor(run)


_STATUS_NOTE = (' Record Status: Deleted when lexis_carving finds no row of the active mmssms.db with the record\'s '
                'row id or UNIQUE values, or when its row id now holds another message with a different date or '
                'address (the sms table lets a row id be reused; reliability low); Earlier version when its row id is '
                'still live with the same date and address and another text (an edit); blank otherwise (the row is '
                'live with the same text, a better copy of the same record is classified, or the record cannot be a '
                'row of the table); Not compared when the active database could not be read or compared. '
                'In SMS Messages: Yes when the record is one of the rows LEXIS carving adds to SMS and MMS Messages '
                '(the same call, computed again here for these databases, so the value does not depend on that '
                'artifact being run): a row from the same database file, or another storage view of it, with the '
                'record\'s Date, Address, Body and Thread ID; No otherwise; blank when that carving could not be run. '
                'All records stay listed here. Tested on synthetic databases only (tier 3).')


__artifacts_v2__ = {}
for (_module_name, _key), _view in _VIEWS.items():
    try:
        _module = _load(_module_name, _FOLDER.get(_module_name, 'artifacts'))
    except Exception:  # pylint: disable=broad-exception-caught
        continue  # a module whose own imports fail is left to the standard loader
    _func = getattr(_module, _key, None)
    if _key not in getattr(_module, '__artifacts_v2__', {}) or not hasattr(_func, '__wrapped__'):
        continue
    _info = copy.deepcopy(_module.__artifacts_v2__[_key])
    _info['data_views'] = {'conversation': _view}
    _info['notes'] = (_info.get('notes') or '') + ' LEXIS: a conversation view is added; rows and columns are unchanged.'
    if _key == 'recoveredSms':
        _info['notes'] = _info['notes'].replace('rows and columns are unchanged.', 'rows are unchanged.') + _STATUS_NOTE
    _info['author'] = ', '.join(dict.fromkeys(a.strip() for a in f"{_info.get('author', '')}, @G33KF, Claude".split(',') if a.strip()))
    _info['last_update_date'] = '2026-11-03'
    __artifacts_v2__[_key] = _info
    globals()[_key] = _replacement(_func)
