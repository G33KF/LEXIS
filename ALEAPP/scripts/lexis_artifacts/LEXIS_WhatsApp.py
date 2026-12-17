"""LEXIS replacement for the WhatsApp artifacts of WhatsApp.py and whatsAppExtended.py: same keys,
names and columns, run once per app data directory of WhatsApp and of WhatsApp Business, with
Account ID and App columns added. The message artifacts also report the messages of the local
backups (msgstore*.db.crypt12/14/15) that the active database no longer holds and the deleted
records carved from the active database, marked in the recovery columns (lexis_carving.RECOVERY).
One artifact lists the backups, and every artifact that reads msgstore.db has a twin that reads each
decrypted backup ("WhatsApp Backups - ..."); two list the carved chat records and the carved records
no single table can claim."""
import copy
import hashlib
import os
import pathlib
import re
import shutil
import sqlite3
import xml.etree.ElementTree as ET
import zlib

from scripts.ilapfuncs import artifact_processor, logfunc, open_sqlite_db_readonly
from scripts.lexis_artifacts.lexis_common import HERE, load, load_base, owned, protected


wa = load_base('WhatsApp', 'lexis_WhatsApp_base')
wax = load_base('whatsAppExtended', 'lexis_whatsAppExtended_base')
# WhatsApp Business artifacts of the public LEAPP: each runs a WhatsApp reader on com.whatsapp.w4b only
wab = (load_base('whatsAppBusiness', 'lexis_whatsAppBusiness_base')
       if (HERE.parent / 'artifacts' / 'whatsAppBusiness.py').is_file() else None)
carving = load(HERE / 'lexis_carving.py', 'lexis_carving_helper_whatsapp')
cipher = protected('WAdec_LE')  # the decryption, reserved: WAdec_LE, sealed inside an LE licence

_APPS = {'com.whatsapp': 'WhatsApp', 'com.whatsapp.w4b': 'WhatsApp Business'}
_PREFS = ('com.whatsapp_preferences_light.xml', 'com.whatsapp.w4b_preferences_light.xml', 'startup_prefs.xml',
          'reg_prefs.xml', 'register_phone_prefs.xml', 'registration.phonenumberentry.RegisterPhone.xml')
_TYPED_NUMBER = ('com.whatsapp.registration.RegisterPhone.country_code', 'com.whatsapp.registration.RegisterPhone.phone_number')
_KEYS = ('key', 'encrypted_backup.key')
_BACKUP = re.compile(r'^msgstore.*\.db\.(crypt1[245])$')
_TENANT = re.compile(r'/(?:user(?:_de)?|emulated|media|null)/(\d+)/')
_OUT = 'LEXIS_WhatsApp_Backups'
_BACKUP_PATHS = (tuple(f'*/{folder}/Databases/msgstore*.crypt1*' for folder in _APPS.values())
                 + tuple(f'*/{package}/files/{name}' for package in _APPS for name in _KEYS))
_PREFS_PATHS = tuple(f'*/{package}/shared_prefs/{name}' for package in _APPS for name in _PREFS)


# -- app data directories ------------------------------------------------------------------

def _container(relative):
    """(Android user, package) of a WhatsApp or WhatsApp Business file, or None."""
    path = '/' + str(relative).replace('\\', '/')
    parts = path.split('/')
    if 'com.whatsapp.w4b' in parts or 'WhatsApp Business' in parts:
        package = 'com.whatsapp.w4b'
    elif 'com.whatsapp' in parts or 'WhatsApp' in parts:
        package = 'com.whatsapp'
    else:
        return None
    tenant = _TENANT.search(path)
    return (tenant.group(1) if tenant else '0', package)


def _groups(context):
    """[((user, package), files)] of the run's files, sorted."""
    groups = {}
    for file_found in context.get_files_found():
        file_found = str(file_found)
        key = _container(context.get_relative_path(file_found))
        if key:
            groups.setdefault(key, []).append(file_found)
    return sorted(groups.items())


def _label(tenant, package):
    return _APPS[package] + ('' if tenant == '0' else f' (Android user {tenant})')


def _prefs(files):
    """The string values of the app's preference files among files, first file first."""
    values = {}
    for path in files:
        if os.path.basename(path) not in _PREFS:
            continue
        try:
            root = ET.parse(path).getroot()
        except (OSError, ET.ParseError):
            continue
        for entry in root.iter('string'):
            values.setdefault(entry.get('name'), (entry.text or '').strip())
    return values


def _identify(files, package):
    """(account, source, reason) of an app data directory. The account is '+<cc><ph>' from the preferences, else '+'
    and the digits of registration_jid (reg_prefs.xml), else the number typed at registration (RegisterPhone country
    code and phone number), else the package name; on four real images all three equal one another where present.
    The reason, only when no number is found, says what the extraction lacks."""
    values = _prefs(files)
    cc, ph = values.get('cc', ''), values.get('ph', '')
    if cc and ph:
        return f'+{cc}{ph}', 'cc and ph (app preferences)', ''
    jid = values.get('registration_jid', '').split('@')[0]
    if jid.isdigit():
        return f'+{jid}', 'registration_jid (reg_prefs.xml)', ''
    typed = ''.join(values.get(k, '') for k in _TYPED_NUMBER)
    if all(values.get(k, '').isdigit() for k in _TYPED_NUMBER):
        return f'+{typed}', 'number typed at registration (RegisterPhone), not confirmed by the app', ''
    if ph:
        return ph, 'ph (app preferences), without cc', ''
    own = [f for f in files if re.search(rf'/(?:data|user(?:_de)?/\d+)/{re.escape(package)}/', f.replace('\\', '/'))]
    if not own:
        reason = 'app data folder not in the extraction'
    elif not any(os.path.basename(f) in _PREFS for f in own):
        reason = 'app preferences not in the extraction'
    else:
        reason = 'preferences present, no number in them'
    return package, '', reason


def _account(files, package):
    """The account of _identify."""
    return _identify(files, package)[0]


def _schema(connection):
    """('message', chat expression joins) for the modern schema, ('messages', ...) for the legacy
    one, else None."""
    tables = {r[0] for r in connection.execute("SELECT name FROM sqlite_master WHERE type='table'")}
    if 'message' in tables and 'chat' in tables and 'jid' in tables:
        return 'message'
    if 'messages' in tables:
        return 'messages'
    return None


def _identities(db_path):
    """{message _id: identity}, or None when the database cannot be read or holds no message
    table ({} when it can and holds none). The identity is (key_id, from_me) for a key_id of 16 or
    more characters, else (chat jid, key_id, from_me, timestamp); a LID chat jid is mapped through
    jid_map when present."""
    connection = open_sqlite_db_readonly(db_path)
    if not connection:
        return None
    try:
        table = _schema(connection)
        if table == 'message':
            tables = {r[0] for r in connection.execute("SELECT name FROM sqlite_master WHERE type='table'")}
            mapped, joins = 'jid.raw_string', ''
            if 'jid_map' in tables:
                mapped = 'COALESCE(mapped.raw_string, jid.raw_string)'
                joins = ('LEFT JOIN jid_map ON jid_map.lid_row_id=jid._id '
                         'LEFT JOIN jid AS mapped ON mapped._id=jid_map.jid_row_id')
            rows = connection.execute(f'''SELECT message._id, {mapped}, message.key_id, message.from_me,
                message.timestamp FROM message LEFT JOIN chat ON chat._id=message.chat_row_id
                LEFT JOIN jid ON jid._id=chat.jid_row_id {joins}''').fetchall()
        elif table == 'messages':
            rows = connection.execute('''SELECT _id, key_remote_jid, key_id, key_from_me, timestamp
                FROM messages''').fetchall()
        else:
            return None
    except sqlite3.Error as error:
        logfunc(f'WhatsApp backups: messages of {db_path} not read: {error}')
        return None
    finally:
        connection.close()
    out = {}
    for row_id, chat, key_id, from_me, timestamp in rows:
        key_id = str(key_id or '')
        out[row_id] = (key_id, from_me) if len(key_id) >= 16 else (chat, key_id, from_me, timestamp)
    return out


def _last_message(db_path):
    connection = open_sqlite_db_readonly(db_path)
    try:
        table = _schema(connection)
        return connection.execute(f'SELECT MAX(timestamp) FROM {table}').fetchone()[0] if table else None
    except sqlite3.Error:
        return None
    finally:
        connection.close()


def _chat_jids(db_path):
    """The jids of the chats a database holds (chat joined to jid, a LID jid also as jid_map maps
    it; chat_list.key_remote_jid in the legacy schema), or None when they cannot be read."""
    connection = open_sqlite_db_readonly(db_path) if db_path else None
    if not connection:
        return None
    try:
        tables = {r[0] for r in connection.execute("SELECT name FROM sqlite_master WHERE type='table'")}
        if _schema(connection) == 'message':
            jids = {r[0] for r in connection.execute('SELECT jid.raw_string FROM chat JOIN jid ON jid._id=chat.jid_row_id')}
            if 'jid_map' in tables:
                jids |= {r[0] for r in connection.execute(
                    'SELECT mapped.raw_string FROM chat JOIN jid_map ON jid_map.lid_row_id=chat.jid_row_id '
                    'JOIN jid AS mapped ON mapped._id=jid_map.jid_row_id')}
        elif 'chat_list' in tables:
            jids = {r[0] for r in connection.execute('SELECT key_remote_jid FROM chat_list')}
        else:
            return None
    except sqlite3.Error as error:
        logfunc(f'WhatsApp backups: chats of {db_path} not read: {error}')
        return None
    finally:
        connection.close()
    return jids - {None, ''}


def _shadow(source, name, drop):
    """A temporary copy of a decrypted backup without the messages whose _id is in drop, named
    msgstore.db so the standard functions open it. Triggers are dropped first so deleting
    touches nothing else."""
    folder = os.path.join(carving.temp(), name)
    os.makedirs(folder, exist_ok=True)
    target = os.path.join(folder, 'msgstore.db')
    shutil.copyfile(source, target)
    connection = sqlite3.connect(target)
    try:
        table = _schema(connection)
        for (trigger,) in connection.execute("SELECT name FROM sqlite_master WHERE type='trigger'").fetchall():
            connection.execute('DROP TRIGGER "{}"'.format(trigger.replace('"', '""')))
        if table and drop:
            connection.execute('CREATE TEMP TABLE gone (id INTEGER PRIMARY KEY)')
            connection.executemany('INSERT INTO gone VALUES (?)', ((i,) for i in drop))
            connection.execute(f'DELETE FROM {table} WHERE _id IN (SELECT id FROM gone)')
        connection.commit()
    finally:
        connection.close()
    return target


# -- backups of one app data directory -----------------------------------------------------

_PREPARED = {}


def _out_base(context):
    return pathlib.Path(context.get_report_folder()).parents[1] / _OUT


def _prepared(context, tenant, package, files):
    """The backups of one app data directory, newest first, each a dict with the decryption
    outcome and, when decrypted, the shadow databases 'present', 'missing' (not in the active
    database), 'new' (not in the active database nor in a newer backup) and 'all' (the whole backup). When the active
    database is absent or cannot be read, 'compared' is False, 'reason' says why and every
    message counts as missing; 'chats' holds the active chat jids (None: not read)."""
    out_base = _out_base(context)
    backups = [f for f in files if _BACKUP.match(os.path.basename(f))]
    cache_key = (str(out_base), tenant, package, tuple(sorted(backups)))
    if cache_key in _PREPARED:
        return _PREPARED[cache_key]
    every_key_file = [str(f) for f in context.get_files_found() if os.path.basename(str(f)) in _KEYS
                      and _container(context.get_relative_path(str(f)))]
    own = [f for f in every_key_file if f in files]
    keys = cipher.keys(own + [f for f in every_key_file if f not in own]) if cipher else []
    active = wa._find([f for f in files if not _BACKUP.match(os.path.basename(f))], 'msgstore.db')  # pylint: disable=protected-access
    active_ids = _identities(active) if active else None
    compared = active_ids is not None
    reason = ('' if compared else 'the active msgstore.db could not be read' if active
              else 'no active msgstore.db in the extraction')
    active_ids = set(active_ids.values()) if compared else set()
    chats = _chat_jids(active) if compared else None

    records, seen_content = [], set()
    for path in backups:
        try:
            size = os.path.getsize(path)
            with open(path, 'rb') as handle:
                head = handle.read(1024)
        except OSError as error:
            logfunc(f'WhatsApp backups: could not read {path}: {error}')
            continue
        if (size, head) in seen_content:     # another storage view of the same backup
            continue
        seen_content.add((size, head))
        name = os.path.basename(path)
        record = {'path': path, 'name': name, 'format': _BACKUP.match(name).group(1), 'size': size,
                  'decrypted': 'No', 'key': '', 'tag': '', 'db': None, 'copy': '', 'note': '', 'last': None,
                  'messages': '', 'missing': '', 'merged': '', 'compared': compared, 'reason': reason,
                  'chats': chats}
        records.append(record)
        if not cipher:
            record['note'] = ('Not decrypted: the decryption of WhatsApp backups is a reserved module, '
                              'unlocked by an LE licence')
            continue
        if not keys:
            record['note'] = 'No WhatsApp key file (files/key, files/encrypted_backup.key) in the extraction'
            continue
        found = next(((k, c) for k in keys for c in cipher.candidates(head) if cipher.opens(path, k[1], *c)), None)
        if not found:
            record['note'] = ('No key in the extraction opens it; an end-to-end encrypted backup needs '
                              'its password or 64-digit key')
            continue
        (key_file, key), (iv, offset) = found
        digest = hashlib.sha1(path.encode('utf-8', 'surrogatepass')).hexdigest()[:8]
        folder = out_base / f'{package}_{tenant}'
        folder.mkdir(parents=True, exist_ok=True)
        target = folder / f'{name}_{digest}.db'
        try:
            complete, verified = cipher.decrypt(path, key, iv, offset, target)
        except (zlib.error, ValueError, OSError) as ex:
            try:
                target.unlink(missing_ok=True)   # no half-written database left in the report
            except OSError:
                pass
            if not isinstance(ex, OSError):
                record['note'] = f'Not decrypted: the backup is damaged ({ex})'
            elif ex.filename is not None and str(ex.filename) == str(path):
                record['note'] = f'Not decrypted: the backup could not be read ({ex})'
            else:   # a write into the report (disk full, access denied): no fault of the evidence
                record['note'] = f'Not decrypted: the decrypted copy could not be written to the report folder ({ex})'
            continue
        record.update(decrypted='Yes' if complete else 'Yes, truncated', key=key_file,
                      tag='Yes' if verified else 'No', db=str(target),
                      copy=f'{_OUT}/{folder.name}/{target.name}', last=_last_message(str(target)))
        if not complete:
            record['note'] = 'The compressed stream ends early: the backup file is incomplete'

    seen = set(active_ids)
    decrypted = sorted((r for r in records if r['db']), key=lambda r: r['last'] or 0, reverse=True)
    for index, record in enumerate(decrypted):
        identities = _identities(record['db']) or {}
        missing = {i for i, k in identities.items() if k not in active_ids}
        new = {i for i in missing if identities[i] not in seen}
        seen |= set(identities.values())
        stem = f'{package}_{tenant}_{index}'
        record.update(messages=len(identities), missing=len(missing) if compared else 'Not compared',
                      merged=len(new))
        try:
            record['shadows'] = {
                'present': _shadow(record['db'], stem + '_present', missing),
                'missing': _shadow(record['db'], stem + '_missing', set(identities) - missing),
                'new': _shadow(record['db'], stem + '_new', set(identities) - new),
                'all': _shadow(record['db'], stem + '_all', set())}
        except sqlite3.Error as ex:   # a damaged backup decrypted into a malformed database: no rows from it
            record['note'] = f'The decrypted copy is not a readable database ({ex}); no message read from it'
            continue
        if not compared:
            record['note'] = (f'Not compared: {reason}; every backup message counts as not in it and '
                              'none is called deleted')
    records.sort(key=lambda r: (r['db'] is None, -(r['last'] or 0), r['name']))
    _PREPARED[cache_key] = records
    return records


# -- the replaced artifacts ----------------------------------------------------------------

_APP_COLUMNS = ('Account ID', 'App')   # after the standard columns of every artifact
# The chat jid column of each message artifact: backup rows look it up among the active chats.
_CHAT_JID = {'get_whatsapp_messages': 'Key Remote JID', 'get_whatsapp_one_to_one_messages': 'Other Participant JID',
             'get_whatsapp_group_messages': 'Group JID', 'get_whatsapp_channel_messages': 'Channel JID'}
# Artifacts whose chat jid is a cell of the message itself (messages.key_remote_jid), not of a chat
# row: a carved row's chat is looked up among the active chats, as a backup row's is.
_OWN_JID = ('get_whatsapp_messages',)
# Columns telling a reused row id from an edit: an edit keeps the message's key, direction and chat.
_IDENTITY = {'message': ('key_id', 'from_me', 'chat_row_id'), 'messages': ('key_id', 'key_from_me', 'key_remote_jid')}
_CHAT_TABLES = {'chat': ('jid_row_id', 'subject')}   # {chat table: (key column, subject column)}
_RESULTS = {}


def _chat_state(row, column, chats):
    """Chat In Active Database of a backup row: its chat jid looked up among the active chats."""
    if chats is None:
        return 'Not compared'
    if column is None or row[column] in (None, ''):
        return ''
    return 'Yes' if row[column] in chats else 'No'


def _backup_marks(record):
    """(Recovered, Record Status) of the rows a backup adds."""
    if record['compared']:
        return f"Deleted: not in the active database; recovered from backup {record['name']}", 'Deleted'
    return f"Not compared: {record['reason']}; recovered from backup {record['name']}", 'Not compared'


def _carved(func, context, files, rows, backups):
    """lexis_carving.recovered() of one app data directory, kept for the Recovered Chats artifact."""
    result = carving.recovered_safe(lambda fs: _read(func, carving.Files(context, fs)), files, rows, context,
                                    others=backups, identity=_IDENTITY, chat_tables=tuple(_CHAT_TABLES),
                                    name=func.__name__)
    _RESULTS[(func.__name__, tuple(files))] = result
    return result


def _per_app(func, context, recovered, package=None):
    """Run a standard function once per app data directory (of package only, when given); with recovered, add the messages
    of that directory's backups absent from its active database and from newer backups, then the
    deleted records carved from the active database that no backup holds (RECOVERY columns)."""
    headers, rows, sources = None, [], []
    only = package
    for (tenant, package), files in _groups(context):
        if only and package != only:
            continue
        headers, live, source = _read(func, carving.Files(context, files))
        extra = (_account(files, package), _label(tenant, package))
        sources += str(source or '').split('\n')
        if not recovered:
            rows += [tuple(row) + extra for row in live]
            continue
        names = carving.header_names(headers)
        jid = names.index(_CHAT_JID[func.__name__]) if _CHAT_JID.get(func.__name__) in names else None
        records = _prepared(context, tenant, package, files)
        backup = []
        for record in records:
            if not record.get('shadows'):
                continue
            _, found, _ = _read(func, carving.Files(context, [record['shadows']['new']] + files))
            backup += [(tuple(row), _backup_marks(record) + ('backup', _chat_state(row, jid, record['chats']), ''))
                       for row in found]
            if found:
                sources.append(record['path'])
        # Deleted records still in the active database's pages, unless a backup already gave them.
        # live_rows is the active run alone: the edit pass places earlier texts only in a run of
        # the same rows.
        result = _carved(func, context, files, live, [r['db'] for r in records if r.get('db')])
        live = list(live) + _call_rows(func.__name__, headers, files)   # after carving: they are no table rows
        given = {carving._row_key(row) for row, _ in backup}  # pylint: disable=protected-access
        found = [f for f in result[0] if carving._row_key(f[0]) not in given]  # pylint: disable=protected-access
        own = func.__name__ in _OWN_JID
        _, marked = carving.marked(headers, live, found, result.edits, tuple(_CHAT_TABLES),
                                   (names[jid],) if jid is not None and not own else ())
        carved = marked[len(live):]
        if carved and own:   # the jid is the message's own cell: look it up among the active chats
            chats = _chat_jids(wa._find([f for f in files if not _BACKUP.match(os.path.basename(f))], 'msgstore.db'))  # pylint: disable=protected-access
            state = len(headers) + carving.RECOVERY.index('Chat In Active Database')
            carved = [row[:state] + (_chat_state(row, jid, chats),) + row[state + 1:] for row in carved]
        marked = marked[:len(live)] + [row + marks for row, marks in backup] + carved
        width = len(headers)   # the standard columns, then Account ID and App, then RECOVERY
        rows += [row[:width] + extra + row[width:] for row in marked]
        sources += result[1]
    if headers is None:
        headers = _read(func, carving.Files(context, []))[0]
    headers = tuple(headers) + _APP_COLUMNS + (carving.RECOVERY if recovered else ())
    return headers, rows, '\n'.join(dict.fromkeys(s for s in sources if s))


# -- calls with no message -----------------------------------------------------------------

# The messages artifact a call with no message joins, and the call_log column naming its chat.
_CALL_CHAT = {'get_whatsapp_one_to_one_messages': 'jid_row_id', 'get_whatsapp_group_messages': 'group_jid_row_id'}


def _call_rows(func_name, headers, files):
    """The calls call_log keeps with no message pointing to them (message_call_log), as rows of the chat whose jid
    is the call's (jid_row_id; group_jid_row_id for a group call): time, direction, chat jid and subject, Message Type
    Call and Content; every other column empty. A call whose jid has no chat stays in Call Logs only."""
    column = _CALL_CHAT.get(func_name)
    path = wa._find([f for f in files if not _BACKUP.match(os.path.basename(f))], 'msgstore.db')  # pylint: disable=protected-access
    if not column or not path:
        return []
    names = carving.header_names(headers)
    db = open_sqlite_db_readonly(path)
    if not db:
        return []
    try:
        logged = {c[1] for c in db.execute('PRAGMA table_info(call_log)')}
        if not {'_id', column, 'from_me', 'timestamp'} <= logged or not {'message_row_id', 'call_log_row_id'} <= {
                c[1] for c in db.execute('PRAGMA table_info(message_call_log)')}:
            return []
        def col(name):
            return f'c.{name}' if name in logged else 'NULL'
        found = db.execute(
            f"SELECT c.timestamp, c.from_me, j.raw_string, ch.subject, {col('video_call')}, {col('duration')}, "
            f"{col('call_result')}, {'caller.raw_string' if 'jid_row_id' in logged else 'NULL'} "
            f"FROM call_log c JOIN chat ch ON ch.jid_row_id = c.{column} "
            f"JOIN jid j ON j._id = c.{column} "
            f"{'LEFT JOIN jid caller ON caller._id = c.jid_row_id ' if 'jid_row_id' in logged else ''}"
            'WHERE c._id NOT IN (SELECT call_log_row_id FROM message_call_log WHERE call_log_row_id IS NOT NULL) '
            f"{'AND (c.group_jid_row_id IS NULL OR c.group_jid_row_id <= 0) ' if column == 'jid_row_id' and 'group_jid_row_id' in logged else ''}"
            'ORDER BY c.timestamp, c._id').fetchall()
    except sqlite3.Error as ex:
        logfunc(f'LEXIS WhatsApp: calls with no message not read: {ex}')
        return []
    finally:
        db.close()
    rows = []
    for timestamp, from_me, jid, subject, video, duration, result, caller in found:
        values = {'Message Timestamp': wa._ms_to_utc(timestamp),  # pylint: disable=protected-access
                  'Message Direction': 'Outgoing' if from_me == 1 else 'Incoming',
                  'Message Type': 'Call',
                  'Content': wa._call_text(video, duration, result) + ' (in call_log only: no message in the chat)',  # pylint: disable=protected-access
                  'Sending Party JID': None if from_me == 1 else caller,   # who called (jid_row_id), never the group
                  _CHAT_JID[func_name]: jid, 'Conversation Name': subject}
        rows.append(tuple(values.get(n) for n in names))
    return rows


def _read(func, files):
    """A standard (or LEXIS) reader on files."""
    return func.__wrapped__(files)



def _message_rows(where):
    """Timestamp, direction, chat, sender of the messages a join selects (aliases m, ch, cj, sj)."""
    return f'''SELECT m.timestamp, m.from_me, COALESCE(NULLIF(ch.subject, ''), cj.raw_string),
        COALESCE(sj.raw_string, CASE WHEN cj.raw_string NOT LIKE '%@g.us' THEN COALESCE(NULLIF(ch.subject, ''), cj.raw_string) END),
        {where}
        LEFT JOIN chat ch ON ch._id = m.chat_row_id
        LEFT JOIN jid cj ON cj._id = ch.jid_row_id
        LEFT JOIN jid sj ON sj._id = m.sender_jid_row_id'''


def _party(row):
    return (wa._ms_to_utc(row[0]), 'Outgoing' if row[1] == 1 else 'Incoming', row[2],  # pylint: disable=protected-access
            'Self' if row[1] == 1 else row[3])


# Own copies (the patch has them too, for Content), so these LEXIS artifacts work when the patch does not apply.
_VIEW_ONCE_TYPES = {42: 'View Once Picture', 43: 'View Once Video', 82: 'View Once Audio'}


def _vcard(text):
    """(name, phone numbers) of a vCard: its FN and TEL values, folded lines joined."""
    lines = re.sub(r'\r?\n[ \t]', '', str(text or '')).splitlines()
    name = next((l.split(':', 1)[1].strip() for l in lines if re.match(r'(?i)^(?:[\w-]+\.)?FN[;:]', l) and ':' in l), '')
    tels = [l.split(':', 1)[1].strip() for l in lines if re.match(r'(?i)^(?:[\w-]+\.)?TEL[;:]', l) and ':' in l]
    return name, [t for t in tels if t]


def get_whatsapp_contact_cards(context):
    db, cursor, source, _ = wa._open_msgstore(context.get_files_found())  # pylint: disable=protected-access
    rows = []
    if db:
        try:
            if {'message_row_id', 'vcard'} <= {c[1] for c in cursor.execute('PRAGMA table_info(message_vcard)')}:
                for row in cursor.execute(_message_rows('v.vcard FROM message_vcard v JOIN message m ON '
                                                        'm._id = v.message_row_id') + ' ORDER BY m.timestamp, v.rowid'):
                    name, tels = _vcard(row[4])
                    rows.append(_party(row) + (name, ', '.join(tels), row[4]))
        except sqlite3.Error as ex:
            logfunc(f'LEXIS WhatsApp: contact cards not read past row {len(rows)}: {ex}')
        finally:
            db.close()
    return ((('Message Timestamp', 'datetime'), 'Direction', 'Chat', 'Sender', 'Name', 'Phone Numbers', 'vCard'),
            rows, source)


def get_whatsapp_view_once(context):
    db, cursor, source, _ = wa._open_msgstore(context.get_files_found())  # pylint: disable=protected-access
    rows = []
    if db:
        try:
            media = {c[1] for c in cursor.execute('PRAGMA table_info(message_media)')} >= {'message_row_id', 'file_path'}
            sql = _message_rows(('mm.file_path' if media else 'NULL') + ', m.message_type FROM message m'
                                + (' LEFT JOIN message_media mm ON mm.message_row_id = m._id' if media else ''))
            for row in cursor.execute(sql + f' WHERE m.message_type IN ({", ".join(map(str, _VIEW_ONCE_TYPES))}) '
                                            'ORDER BY m.timestamp'):
                rows.append(_party(row) + (_VIEW_ONCE_TYPES[row[5]], wa._media(row[4]), row[4] or ''))  # pylint: disable=protected-access
        except sqlite3.Error as ex:
            logfunc(f'LEXIS WhatsApp: view-once messages not read past row {len(rows)}: {ex}')
        finally:
            db.close()
    return ((('Message Timestamp', 'datetime'), 'Direction', 'Chat', 'Sender', 'Type', ('Media', 'media'),
             'Local Path To Media'), rows, source)


for _func in (get_whatsapp_contact_cards, get_whatsapp_view_once):
    _func.__wrapped__ = _func   # _per_app runs func.__wrapped__, as for the standard artifacts


def _paths(paths, backups):
    out = list(paths)
    for path in paths:
        business = path.replace('/com.whatsapp/', '/com.whatsapp.w4b/').replace('/WhatsApp/', '/WhatsApp Business/')
        if business != path:
            out.append(business)
    return tuple(dict.fromkeys(out + list(_PREFS_PATHS) + (list(_BACKUP_PATHS) if backups else [])))


_MERGED = ('get_whatsapp_messages', 'get_whatsapp_one_to_one_messages', 'get_whatsapp_group_messages',
           'get_whatsapp_channel_messages')
_NOTE = (' LEXIS: this module replaces the artifact with the same key and name. It runs once per app '
         'data directory of WhatsApp (com.whatsapp) and WhatsApp Business (com.whatsapp.w4b), per Android '
         'user, and adds Account ID (+ the cc and ph values of the app preferences, else the package '
         'name) and App.')
# WhatsApp Business key of the public LEAPP -> the WhatsApp key whose reader it runs on com.whatsapp.w4b
_TWINS = {_key: _key.replace('get_whatsapp_business_', 'get_whatsapp_', 1)
          for _key in (wab.__artifacts_v2__ if wab else ()) if _key.startswith('get_whatsapp_business_')}
_TWINS = {k: v for k, v in _TWINS.items() if v in wa.__artifacts_v2__}


def _app_note(package):
    """The note of an artifact run on one app only: WhatsApp and WhatsApp Business are separate artifacts."""
    return (' LEXIS: this module replaces the artifact with the same key and name. It runs once per Android user on '
            f'the app data directory of {_APPS[package]} ({package}) only, the other app having artifacts of its '
            'own, and adds Account ID (+ the cc and ph values of the app preferences, else the package name) and '
            'App.')
_MERGE_NOTE = (' Messages of the local backups (msgstore*.db.crypt12/14/15) decrypted with a key file of '
               'the extraction are added when neither the active msgstore.db nor a newer backup holds them, '
               'with Recovered naming the backup, Recovered Via backup and Record Status Deleted. A message is '
               'matched by key_id and from_me when key_id has 16 or more characters, else by chat jid, key_id, '
               'from_me and timestamp, so a weak match counts as present and is never called deleted. When the '
               'active msgstore.db is absent or cannot be read nothing is compared: Record Status, Chat In Active '
               'Database and Recovered say Not compared. Chat In Active Database of a backup row is Yes or No '
               'from its chat jid looked up among the chats of the active msgstore.db (a LID jid also as '
               'jid_map maps it), empty when the artifact has no chat jid column or the jid of the row is empty. Deleted records still in the pages of '
               'the active msgstore.db are then carved (lexis_carving) and added when no backup holds them, with '
               'Recovered Via carving and Recovered naming each table the row needs with its reliability. A '
               'carved record whose row id is live counts as an edit of that row when key_id, from_me and the '
               'chat (key_id, key_from_me and key_remote_jid in the legacy schema) are equal, and its older '
               'text goes to Edit History; when they differ the row id was reused and the record is deleted. '
               'Chat In Active Database of a carved row is No when its chat record was carved too (in the '
               'legacy schema, where the jid is the message\'s own key_remote_jid, it is looked up among the '
               'chat_list jids of the active msgstore.db like a backup row\'s); a live '
               'message whose chat alone was carved has Record Status Chat deleted. The recovery columns are '
               'empty on live rows, Edit History aside. Verified on synthetic databases only. '
               + carving.KNOWN_LIMIT)
_TYPED = ('get_whatsapp_one_to_one_messages', 'get_whatsapp_group_messages', 'get_whatsapp_channel_messages')
_LEXIS_TYPES = {k: v for k, v in wa._TYPE_LABELS.items() if k != 90}  # pylint: disable=protected-access
_SOURCES_NOTE = ('The labels for message_type ' + ', '.join(map(str, _LEXIS_TYPES)) + ' come from third-party '
                 'catalogs (whacodes.py of b16f00t/whapa, utility.py of KnugiHK/Whatsapp-Chat-Exporter), not from a '
                 'WhatsApp source, and were verified on synthetic databases only.')
_TYPES_NOTE = (' LEXIS also labels message_type ' + ', '.join(f'{k} ({v})' for k, v in _LEXIS_TYPES.items())
               + '. ' + _SOURCES_NOTE + ' Content also gives the other action types and call results of the same '
               'catalogs (both readings where they differ), and says what the row was from message_revoked (deleted '
               'for everyone, or by an admin, and when), types 15 and 64 without such a row, view-once types 42, 43 '
               'and 82, message_poll_option (options and vote totals), message_vcard (name and numbers of each '
               'contact card) and message_ephemeral_setting ("Disappearing messages timer: <days or hours> '
               '(setting_duration N)", 0 being off). A table or column the database lacks leaves out only its own '
               'part of the content columns. Edited At, after the public columns, is the latest edited_timestamp of '
               'message_edit_info (Yes when the table records the edit without a time). Channel messages get the '
               'content columns of the one-to-one and group messages and Edited At, after their public columns. '
               'A call that call_log keeps with no message is added to the one-to-one or group chat whose jid is the '
               'call\'s, with Message Type Call and Content ending "(in call_log only: no message in the chat)".')

_KINDS_NOTE = ' LEXIS names three of the other suffixes: lid Contact (LID), bot Bot, broadcast Broadcast list.'

__artifacts_v2__ = {}
for _module in (wa, wax):
    for _key, _info in _module.__artifacts_v2__.items():
        if _key == 'get_whatsapp_user_profile':
            continue
        _info = copy.deepcopy(_info)
        _info['paths'] = _paths(_info['paths'], _key in _MERGED)
        _info['notes'] = (_info.get('notes', '') + (_app_note('com.whatsapp') if _key in _TWINS.values() else _NOTE)
                          + (_MERGE_NOTE if _key in _MERGED else '')
                          + (_TYPES_NOTE if _key in _TYPED else '')
                          + (_KINDS_NOTE if _key == 'get_whatsapp_profile_photos' else ''))
        _info['author'] = ', '.join(dict.fromkeys(a.strip() for a in f"{_info['author']}, @G33KF, Claude".split(',') if a.strip()))
        _info['last_update_date'] = max(_info.get('last_update_date', ''), '2026-11-23' if _key in _TYPED else '2026-10-22')
        __artifacts_v2__[_key] = _info


def _replacement(func, recovered, package=None, name=None):
    def run(context):
        return _per_app(func, context, recovered, package)
    run.__name__ = run.__qualname__ = name or func.__name__   # the name decides the artifact and its LAVA table
    return artifact_processor(run)


for _module in (wa, wax):
    for _key in _module.__artifacts_v2__:
        if _key in __artifacts_v2__:
            globals()[_key] = _replacement(getattr(_module, _key), _key in _MERGED,
                                           'com.whatsapp' if _key in _TWINS.values() else None)


def _one_app(func, package, name):
    """func on the files of one app (the user profile, which adds no Account ID or App)."""
    def run(context):
        files = [f for (_, found), group in _groups(context) if found == package for f in group]
        return _read(func, carving.Files(context, files))
    run.__name__ = run.__qualname__ = name
    return artifact_processor(run)


_PACKAGE_NOTE = (' LEXIS adds Package, after the public columns: the app folder the row was read from (com.whatsapp or '
                 'com.whatsapp.w4b).')
_info = wa.__artifacts_v2__['get_whatsapp_user_profile']
__artifacts_v2__['get_whatsapp_user_profile'] = dict(_info, paths=_paths(_info['paths'], False))
if 'get_whatsapp_user_profile' in _TWINS.values():
    __artifacts_v2__['get_whatsapp_user_profile']['notes'] = (_info['notes'] + _PACKAGE_NOTE + ' LEXIS: only '
                                                              'com.whatsapp is read here; WhatsApp Business has its '
                                                              'own User Profile artifact.')
    get_whatsapp_user_profile = _one_app(wa.get_whatsapp_user_profile, 'com.whatsapp', 'get_whatsapp_user_profile')
else:
    __artifacts_v2__['get_whatsapp_user_profile']['notes'] = (_info['notes'] + _PACKAGE_NOTE + ' WhatsApp Business '
                                                              '(com.whatsapp.w4b) is read here the same way, from '
                                                              'com.whatsapp.w4b_preferences_light.xml.')
    get_whatsapp_user_profile = owned(globals(), wa.get_whatsapp_user_profile)

# The WhatsApp Business artifacts run the same LEXIS readers on com.whatsapp.w4b, under their own keys and names.
_REGISTRATION_NOTE = (' LEXIS runs the WhatsApp - User Profile reader here, so the three Registration Screen columns '
                      'are kept, read from the register_phone_prefs.xml of com.whatsapp.w4b as for com.whatsapp.')
for _key, _twin in _TWINS.items():
    _info = copy.deepcopy(wab.__artifacts_v2__[_key])
    _info['paths'] = _paths(_info['paths'], _twin in _MERGED)
    _info['notes'] = (_info.get('notes', '') + _app_note('com.whatsapp.w4b') + (_MERGE_NOTE if _twin in _MERGED else '')
                      + (_TYPES_NOTE if _twin in _TYPED else '')
                      + (_REGISTRATION_NOTE + _PACKAGE_NOTE if _twin == 'get_whatsapp_user_profile' else ''))
    if _twin == 'get_whatsapp_user_profile':
        _info['description'] = _info['description'].replace('five keys', 'eight keys')
    _info['author'] = ', '.join(dict.fromkeys(a.strip() for a in f"{_info['author']}, @G33KF, Claude".split(',') if a.strip()))
    _info['last_update_date'] = max(_info.get('last_update_date', ''), '2026-11-26')
    __artifacts_v2__[_key] = _info
    globals()[_key] = (_one_app(wa.get_whatsapp_user_profile, 'com.whatsapp.w4b', _key)
                       if _twin == 'get_whatsapp_user_profile'
                       else _replacement(getattr(wa, _twin), _twin in _MERGED, 'com.whatsapp.w4b', _key))

_NEW_INFO = {'author': '@G33KF, Claude', 'creation_date': '2026-10-22', 'last_update_date': '2026-10-22',
             'requirements': 'none', 'category': 'WhatsApp', 'output_types': 'standard',
             'paths': _paths(('*/com.whatsapp/databases/msgstore.db*',), True)}
__artifacts_v2__['get_whatsapp_contact_cards'] = dict(
    _NEW_INFO, name='WhatsApp - Contact Cards', artifact_icon='user',
    description='Contact cards (vCards) shared in WhatsApp chats: name and phone numbers of each card, with the '
                'chat, the sender and the time of the message',
    notes='One row per message_vcard row, joined to its message. Name is the vCard FN value and Phone Numbers '
          'its TEL values; vCard is the stored text. Verified on synthetic databases only.' + _NOTE + _MERGE_NOTE)
__artifacts_v2__['get_whatsapp_view_once'] = dict(
    _NEW_INFO, name='WhatsApp - View Once Media', artifact_icon='eye',
    paths=_paths(('*/com.whatsapp/databases/msgstore.db*', '*/WhatsApp/Media/*', '*/com.whatsapp/files/Media/*'), True),
    description='View-once pictures, videos and voice messages: chat, sender, time and the media file when the '
                'extraction still holds it',
    notes='Messages of message_type 42, 43 and 82. ' + _SOURCES_NOTE + _NOTE + _MERGE_NOTE)
_OWN_BASES = {f.__name__: f for f in (get_whatsapp_contact_cards, get_whatsapp_view_once)}   # before replacement
for _func in _OWN_BASES.values():
    globals()[_func.__name__] = _replacement(_func, True)


# -- account identification -------------------------------------------------------------------

def _push_name(files, values):
    """push_name of startup_prefs.xml, else user_push_name of msgstore.db's props table."""
    if values.get('push_name'):
        return values['push_name']
    path = wa._find([f for f in files if not _BACKUP.match(os.path.basename(f))], 'msgstore.db')  # pylint: disable=protected-access
    db = open_sqlite_db_readonly(path) if path else None
    if not db:
        return ''
    try:
        row = db.execute("SELECT value FROM props WHERE key = 'user_push_name'").fetchone()
    except sqlite3.Error:
        row = None
    finally:
        db.close()
    return str(row[0]) if row and row[0] else ''


@artifact_processor
def get_whatsapp_account_identification(context):
    rows, sources = [], []
    for (tenant, package), files in _groups(context):
        account, source, reason = _identify(files, package)
        rows.append((_label(tenant, package), account, source, _push_name(files, _prefs(files)), reason))
        sources += [f for f in files if os.path.basename(f) in _PREFS]
    return (('App', 'Account ID', 'Number Source', 'Push Name', 'Reason Number Not Found'), rows,
            '\n'.join(dict.fromkeys(sources)))


__artifacts_v2__['get_whatsapp_account_identification'] = dict(
    _NEW_INFO, creation_date='2026-11-06', last_update_date='2026-11-06', name='WhatsApp - Account Identification', artifact_icon='user-check',
    paths=_PREFS_PATHS + tuple(f'*/{p}/databases/msgstore.db*' for p in _APPS) + _BACKUP_PATHS,
    description='The local account of each WhatsApp and WhatsApp Business app data folder: the number, where it '
                'was read, the profile name, and why no number was found when none was',
    notes='Number Source, in order: cc and ph of the app preferences; registration_jid of reg_prefs.xml; the '
          'country code and phone number typed at registration (RegisterPhone preferences), which the app may not '
          'have confirmed. On the real Android extractions read all three were '
          'equal wherever present. Push Name is push_name of startup_prefs.xml, else user_push_name of the props '
          'table of msgstore.db. Reason Number Not Found is one of: app data folder not in the extraction (the chats '
          'can then come only from backups); app preferences not in the extraction; preferences present, no number '
          'in them. Account ID is then the package name.')


# -- the backup artifacts ------------------------------------------------------------------

_BACKUP_INFO = {'author': '@G33KF, Claude', 'creation_date': '2026-10-22', 'last_update_date': '2026-11-09',
                'requirements': 'pycryptodome', 'category': 'WhatsApp', 'output_types': 'standard'}
_LABEL_NOTE = (' Backup names the backup: the app with its package (and the Android user other than 0), the Account '
               'ID of its app data directory (left out when only the package name is known), the backup file name and '
               'the time of its newest message in UTC, "no message" when it holds none, "not decrypted" when no key '
               'opened it.')
_DECRYPT_NOTE = ('Backups are decrypted only where an LE licence unlocks the reserved decryption module; otherwise '
                 'each is listed as not decrypted, with that reason. Backups are msgstore*.db.crypt12, .crypt14 '
                 'and .crypt15 files in the WhatsApp and WhatsApp Business Databases folders. Keys are the last 32 bytes of files/key (crypt12, crypt14) and of '
                 'files/encrypted_backup.key through HKDF-SHA256 (crypt15). Every key is tried with each IV the '
                 'backup header holds; a backup counts as decrypted only when the result inflates to an SQLite '
                 'database, and the AES-GCM tag after the compressed data is then checked (GCM Tag Verified). '
                 'A backup protected by a password or by a 64-digit key absent from the extraction is listed '
                 'as not decrypted. The decrypted copy is written to the report folder, never to the evidence.')

__artifacts_v2__['get_whatsapp_backups'] = dict(
    _BACKUP_INFO, name='WhatsApp Backups', artifact_icon='archive',
    description='Local WhatsApp and WhatsApp Business backups (msgstore*.db.crypt12/14/15), decrypted when a key '
                'file of the extraction opens them',
    notes=_DECRYPT_NOTE + ' Messages Not In Active Database counts the backup messages the active msgstore.db '
                          'does not hold (Not compared when it is absent or cannot be read); Merged counts those '
                          'added to the WhatsApp message artifacts, i.e. also absent from every newer backup.'
                          + _LABEL_NOTE,
    paths=('*/com.whatsapp/databases/msgstore.db*', '*/com.whatsapp.w4b/databases/msgstore.db*')
    + _PREFS_PATHS + _BACKUP_PATHS)

# Decision 6 of the recovered-chats design: the backup node shows exactly what is in the backup. Every artifact that
# reads msgstore.db has a twin over each decrypted backup (spec 2026-11-09 WhatsApp backup analysis); a local backup
# holds neither wa.db nor the preferences, so Contacts and User Profile have none.
_BACKUP_BASES = ('get_whatsapp_messages', 'get_whatsapp_one_to_one_messages', 'get_whatsapp_group_messages',
                 'get_whatsapp_channel_messages', 'get_whatsapp_call_logs', 'get_whatsapp_group_details',
                 'get_whatsapp_channels', 'get_whatsapp_reactions', 'get_whatsapp_message_edits',
                 'get_whatsapp_revoked_messages', 'get_whatsapp_polls', 'get_whatsapp_message_receipts',
                 'get_whatsapp_system_events', 'get_whatsapp_contact_cards', 'get_whatsapp_view_once')
_IN_ACTIVE_NOTE = (' In Active Database is No when the active msgstore.db holds no message with the same identity '
                   '(key_id and from_me, or chat jid, key_id, from_me and timestamp for a key_id shorter than 16 '
                   'characters), Not compared when the active msgstore.db is absent or cannot be read. Chat In Active '
                   'Database is Yes or No from the chat jid looked up among the chats of the active msgstore.db, Not '
                   'compared likewise, empty when the row names no chat jid.')
_WHOLE_NOTE = (' The standard function reads a copy of the whole decrypted backup, named msgstore.db, ahead of the '
               "extraction's files: what it reads from msgstore.db is the backup's, while contact names come from the "
               "active wa.db and media files from the extraction's Media folders, which a backup does not hold. There "
               'is no In Active Database column: these rows carry no message identity of their own to compare. '
               'Verified on synthetic databases, and on one real Android extraction by row counts only: each of its '
               'three decrypted backups gave rows in every twin whose live artifact has rows.')


def _backup_key(base):
    return 'get_whatsapp_backup_' + base[len('get_whatsapp_'):]


for _base in _BACKUP_BASES:
    _info, _messages = __artifacts_v2__[_base], _base in _CHAT_JID
    __artifacts_v2__[_backup_key(_base)] = dict(
        _BACKUP_INFO, name='WhatsApp Backups - ' + _info['name'].removeprefix('WhatsApp - '),
        creation_date='2026-10-22' if _messages else '2026-11-09',
        artifact_icon='message' if _messages else _info.get('artifact_icon', 'archive'),
        description=(f'Every message of each decrypted WhatsApp backup, as {_info["name"]} reports them, with the '
                     'backup and whether the active database still holds it' if _messages else
                     f'Every row of {_info["name"]} read from each decrypted WhatsApp backup, with the backup'),
        notes=_DECRYPT_NOTE + _LABEL_NOTE + (_IN_ACTIVE_NOTE if _messages else _WHOLE_NOTE)
        + (' The legacy schema (a messages table) is read here; a backup of the current schema gives no row.'
           if _base == 'get_whatsapp_messages' else ''),
        paths=tuple(dict.fromkeys(tuple(_info['paths']) + _BACKUP_PATHS)),
        data_views=copy.deepcopy(_info.get('data_views', {})))


def _backup_label(tenant, package, account, record):
    """The Backup value: app and package, account, file name and newest message, so a backup reads apart from every
    other wherever it is shown (spec 2026-11-09: a backup raised in the tree still says which backup it is)."""
    app = f'{_APPS[package]} ({package})' + ('' if tenant == '0' else f' (Android user {tenant})')
    last = wa._ms_to_utc(record['last'])  # pylint: disable=protected-access
    when = ('not decrypted' if not record['db'] else f'last message {last:%Y-%m-%d %H:%M:%S} UTC' if last
            else 'no message')
    return ' · '.join(p for p in (app, '' if account == package else account, record['name'], when) if p)


@artifact_processor
def get_whatsapp_backups(context):
    rows, sources = [], []
    for (tenant, package), files in _groups(context):
        account, label = _account(files, package), _label(tenant, package)
        for record in _prepared(context, tenant, package, files):
            rows.append((wa._ms_to_utc(record['last']), context.get_relative_path(record['path']),  # pylint: disable=protected-access
                         label, account, record['format'], record['size'], record['decrypted'],
                         context.get_relative_path(record['key']) if record['key'] else '', record['tag'],
                         record['messages'], record['missing'], record['merged'], record['copy'], record['note'],
                         _backup_label(tenant, package, account, record)))
            sources.append(record['path'])
    headers = (('Last Message In Backup', 'datetime'), 'Backup File', 'App', 'Account ID', 'Format',
               'Size (bytes)', 'Decrypted', 'Key File', 'GCM Tag Verified', 'Messages',
               'Messages Not In Active Database', 'Merged Into WhatsApp Messages', 'Decrypted Copy', 'Note', 'Backup')
    return headers, rows, '\n'.join(sources)


def _backup_rows(func, context):
    """The rows of a standard function over each decrypted backup, with Backup. The four message artifacts run on the
    backup's messages the active database holds and on the others apart, adding In Active Database and Chat In Active
    Database; the others run once on the whole backup."""
    messages = func.__name__ in _CHAT_JID
    headers, rows, sources = None, [], []
    for (tenant, package), files in _groups(context):
        account = _account(files, package)
        for record in _prepared(context, tenant, package, files):
            if not record.get('shadows'):
                continue
            backup = _backup_label(tenant, package, account, record)
            runs = ((('present', 'Yes'), ('missing', 'No' if record['compared'] else 'Not compared')) if messages
                    else (('all', None),))
            for kind, in_active in runs:
                headers, found, _ = _read(func, carving.Files(context, [record['shadows'][kind]] + files))
                if not messages:
                    rows += [tuple(row) + (backup,) for row in found]
                    continue
                names = carving.header_names(headers)
                jid = names.index(_CHAT_JID[func.__name__]) if _CHAT_JID[func.__name__] in names else None
                rows += [tuple(row) + (backup, in_active, _chat_state(row, jid, record['chats'])) for row in found]
            sources.append(record['path'])
    if headers is None:
        headers = _read(func, carving.Files(context, []))[0]
    added = ('Backup', 'In Active Database', 'Chat In Active Database') if messages else ('Backup',)
    return tuple(headers) + added, rows, '\n'.join(sources)


def _backup_listing(key, func):
    def run(context):
        return _backup_rows(func, context)
    run.__name__ = run.__qualname__ = key   # the name decides the artifact and its LAVA table
    return artifact_processor(run)


for _base in _BACKUP_BASES:
    globals()[_backup_key(_base)] = _backup_listing(
        _backup_key(_base), getattr(wa, _base, None) or getattr(wax, _base, None) or _OWN_BASES[_base])


# -- carved chat records and unattributed records ------------------------------------------

_CHAT_ARTIFACTS = ('get_whatsapp_one_to_one_messages', 'get_whatsapp_group_messages', 'get_whatsapp_channel_messages')
_CARVED_INFO = {'author': '@G33KF, Claude', 'creation_date': '2026-11-03', 'last_update_date': '2026-11-03',
                'requirements': 'none', 'category': 'WhatsApp', 'output_types': 'standard', 'artifact_icon': 'trash-2',
                'paths': tuple(dict.fromkeys(p for k in _CHAT_ARTIFACTS for p in __artifacts_v2__[k]['paths']))}
__artifacts_v2__['get_whatsapp_recovered_chats'] = dict(
    _CARVED_INFO, name='WhatsApp - Recovered Chats',
    description='Deleted chat records carved from msgstore.db',
    notes='Records of the chat table carved from the active msgstore.db that it no longer holds (Record Status '
          'Deleted in the message artifacts), one row per record, with its reliability and where the carver found '
          'it. Chat Key is chat.jid_row_id as stored (a row of the jid table), Subject chat.subject. Messages '
          'Recovered With It adds up the carved message rows of the one-to-one, group and channel message '
          'artifacts that need it (blank: not counted by at least one of them). A deleted chat with no recovered message is listed too. '
          'Verified on synthetic databases only. ' + carving.KNOWN_LIMIT)
__artifacts_v2__['get_whatsapp_unattributed_carved_records'] = dict(
    _CARVED_INFO, name='WhatsApp - Unattributed Carved Records',
    description='Records carved from the WhatsApp databases that no single table can claim',
    notes='Records carved from the SQLite databases of the WhatsApp app data directories that no single table '
          'can claim: a freed page whose records fit more than one table (Table Candidates lists them), or a '
          'record with NULL in a NOT NULL column, which was never a row of its table. They are not shown in any '
          'chat. Values As Stored lists the cells as the carver read them. Verified on synthetic databases only.')


@artifact_processor
def get_whatsapp_recovered_chats(context):
    rows, sources = [], []
    for (tenant, package), files in _groups(context):
        chats = {}
        for key in _CHAT_ARTIFACTS:
            if (key, tuple(files)) not in _RESULTS:   # the artifact has not run yet: run order is not guaranteed
                _per_app(getattr(wa, key), carving.Files(context, files), True)
            for chat in _RESULTS.get((key, tuple(files)), carving.Result([], [])).chats:
                record = chat['record']
                ident = (chat['path'], chat['table'], record['rowid'], record['page'], record['offset'])
                if ident not in chats:
                    chats[ident] = dict(chat)
                elif None in (chats[ident]['messages'], chat['messages']):
                    chats[ident]['messages'] = None   # one artifact did not count: no partial sum
                else:
                    chats[ident]['messages'] += chat['messages']
        extra = (_account(files, package), _label(tenant, package))
        rows += [row + extra for row in carving.chat_rows(list(chats.values()), _CHAT_TABLES)]
        sources += [c['path'] for c in chats.values()]
    return carving.CHATS + _APP_COLUMNS, rows, '\n'.join(dict.fromkeys(sources))


@artifact_processor
def get_whatsapp_unattributed_carved_records(context):
    rows, sources = [], []
    for (tenant, package), files in _groups(context):
        extra = (_account(files, package), _label(tenant, package))
        for path in carving.databases(files):
            records = carving.classify(path).unattributed
            rows += [row + extra for row in carving.unattributed(context.get_relative_path(path), records)]
            sources += [path] if records else []
    return carving.UNATTRIBUTED + _APP_COLUMNS, rows, '\n'.join(sources)
