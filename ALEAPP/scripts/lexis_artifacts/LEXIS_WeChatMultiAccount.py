"""LEXIS replacement for the WeChat artifacts of weChat.py: same keys, names and columns,
every account database read. weChat.py finds an account's uin only in the shared
preferences, which hold the signed-in account; this module also reads it from the cdninfo
caches in each account's own MicroMsg directory. A database stored as plain SQLite is read as it is;
an encrypted one only with the reserved decryption module WCdec_LE, opened by an LE licence (lexis_common.protected). The deleted
messages of each database are carved from a working copy kept in a temporary folder (lexis_carving.py)."""
import copy
import hashlib
import os
import pathlib
import shutil
import sqlite3
import struct
import tempfile

from scripts.ilapfuncs import artifact_processor, logfunc
from scripts.lexis_artifacts.lexis_common import HERE, load, load_base, protected

# A private copy of the LEXIS weChat (base/weChat.py), so replacing its _connections below changes nothing else.
base = load_base('weChat', 'lexis_wechat_base')
carving = load(HERE / 'lexis_carving.py', 'lexis_carving_helper_wechat')
cipher = protected('WCdec_LE')  # the decryption, reserved: WCdec_LE, sealed inside an LE licence

_CDNINFO = ('cdninfo_new.cache', 'cdninfo_mobile_net_new.cache')
_CDNINFO_MAX = 256 << 10
_SQLITE_MAGIC = b'SQLite format 3\x00'


def _account_dir(uin):
    """The MicroMsg directory name of an account: md5 of mm joined to the uin."""
    return hashlib.md5(f'mm{uin}'.encode()).hexdigest()


def _cdninfo_uin(paths, directory):
    """The uin, signed or unsigned, of the 4-byte big-endian integer in the cdninfo caches
    that reproduces the account directory name, or None."""
    for path in paths:
        try:
            with open(path, 'rb') as handle:
                data = handle.read(_CDNINFO_MAX)
        except OSError as error:
            base._log_once(f'WeChat: could not read {path}: {error}')  # pylint: disable=protected-access
            continue
        tried = set()
        for offset in range(len(data) - 3):
            (signed,) = struct.unpack_from('>i', data, offset)
            if signed in tried:
                continue
            tried.add(signed)
            for uin in (str(signed), str(signed & 0xFFFFFFFF)):
                if _account_dir(uin) == directory:
                    return uin
    return None


def _encrypted(context, db_path, uin, home, prefs, files_found):
    """(connection, key) for an encrypted database, opened with the key derived for its account where
    reserved module WCdec_LE is unlocked, else (None, None) with the reason logged once."""
    if cipher is None:
        base._log_once(f'WeChat: {db_path} is encrypted and was not read: decrypting it needs an LE '  # pylint: disable=protected-access
                       f'licence (Tools > LE plugins)')
        return None, None
    if not cipher.AVAILABLE:
        base._log_once(f'WeChat: {db_path} is encrypted and was not read because the sqlcipher3 '  # pylint: disable=protected-access
                       f'package is not installed; no rows are reported for it')
        return None, None
    if uin is None:
        base._log_once(f'WeChat: {db_path} belongs to an account whose uin is in neither the '  # pylint: disable=protected-access
                       f'preference files nor its cdninfo caches, so its key cannot be derived; skipping')
        return None, None
    imei = next((v for f in prefs if os.path.basename(f) == 'WLOGIN_DEVICE_INFO.xml'
                 for n, v in base._prefs(f) if n == 'imei'), '')  # pylint: disable=protected-access
    cfgs = [f for f in files_found if base._home(context, f) == home  # pylint: disable=protected-access
            and os.path.basename(f) in cipher.CFG]
    # the stored IMEI first, then the others, each also hex decoded; every key is derived and tried,
    # none guessed. ponytail: one SQLCipher open per candidate, a few ms each.
    imeis = cipher.imei_candidates(imei)
    for value in cipher.imei_fallbacks(prefs, cfgs, base._prefs, base._log_once):  # pylint: disable=protected-access
        imeis += [c for c in cipher.imei_candidates(value) if c not in imeis]
    return cipher.open_account(db_path, uin, imeis, base._log_once)  # pylint: disable=protected-access


def _connections(context):
    """Yield (connection, uin, db path) for each account database read.

    The uin is taken from the shared preferences as in weChat.py and, where none of them
    reproduces the account directory name, from the cdninfo caches of that directory. A plain
    database whose uin is found nowhere is read with an empty uin.
    """
    files_found = [str(f) for f in base.unique_files(context)]
    for db_path in files_found:
        if os.path.basename(db_path) != 'EnMicroMsg.db':
            continue
        home = base._home(context, db_path)  # pylint: disable=protected-access
        directory = os.path.basename(os.path.dirname(db_path))
        prefs = [f for f in files_found if base._home(context, f) == home  # pylint: disable=protected-access
                 and os.path.basename(os.path.dirname(f)) == 'shared_prefs' and f.endswith('.xml')]
        caches = [f for f in files_found if base._home(context, f) == home  # pylint: disable=protected-access
                  and os.path.basename(os.path.dirname(f)) == directory
                  and os.path.basename(f) in _CDNINFO]
        uin = next((u for u in base._uin_candidates(prefs)  # pylint: disable=protected-access
                    if _account_dir(u) == directory), None) or _cdninfo_uin(caches, directory)
        if db_path in _PLAIN:
            # a carving run: the working copy of the database is read in its place
            yield sqlite3.connect(_PLAIN[db_path]), uin or '', db_path
            continue
        if base._read_head(db_path) == _SQLITE_MAGIC:  # pylint: disable=protected-access
            _KEYS[db_path] = ''
            yield base.open_sqlite_db_readonly(db_path), uin or '', db_path
            continue
        connection, key = _encrypted(context, db_path, uin, home, prefs, files_found)
        if connection is not None:
            _KEYS[db_path] = key
            yield connection, uin, db_path


base._connections = _connections  # pylint: disable=protected-access

_KEYS = {}      # {database path: the key that opened it, '' for a plain database}
_PLAIN = {}     # {database path: the file a carving run reads in its place}
_IDENTITY = {'message': ('msgSvrId', 'talker', 'createTime')}
_COPIES = {}    # {(database path, key, size): (copy or None, rconversation usernames or None)}
_USERS = {}     # {copy: the usernames of its rconversation table, or None when it has none}
_CHATS = {'rconversation': ('username', None)}   # {chat table: (key column, subject column)}
_RESULTS = {}   # {files found: (the messages artifact's carving result, its copies)}


def _plain_copy(db_path, key):
    """(path of a plain copy of db_path in the carving temporary folder, the usernames of its
    rconversation table or None), or (None, None) with the reason logged. A plain database is copied
    as it is, an encrypted one decrypted with the key that opened it (WCdec_LE); the copy
    is kept only when plain sqlite3 opens it and quick_check is ok."""
    wal = db_path + '-wal'
    if os.path.exists(wal) and os.path.getsize(wal) > 0:
        logfunc(f'WeChat: {db_path} not carved: a non-empty -wal is beside it')
        return None, None
    target = os.path.join(tempfile.mkdtemp(dir=carving.temp()), 'EnMicroMsg.db')
    reason, users = None, None
    try:
        if key:
            reason = cipher.decrypt_copy(db_path, key, target)
        else:
            shutil.copyfile(db_path, target)
        if not reason:
            plain = sqlite3.connect(f'{pathlib.Path(target).as_uri()}?immutable=1', uri=True)
            try:
                check = plain.execute('PRAGMA quick_check').fetchone()[0]
                if check != 'ok':
                    reason = f'quick_check of the copy: {check}'
                else:
                    try:
                        users = {u for (u,) in plain.execute('SELECT username FROM rconversation') if u}
                    except sqlite3.Error:
                        users = None
                    count = plain.execute('SELECT count(*) FROM message').fetchone()[0]
                    logfunc(f'WeChat: {db_path} {"decrypted" if key else "copied"} to a temporary copy '
                            f'for carving ({count} messages)')
            finally:
                plain.close()
    except Exception as error:  # pylint: disable=broad-exception-caught
        reason = str(error)
    if reason:
        logfunc(f'WeChat: {db_path} not carved: {reason}')
        try:
            os.remove(target)
        except OSError:
            pass
        return None, None
    return target, users


def _plain_copies(context):
    """{plaintext copy: database path} for every account database opened, built once per database."""
    copies = {}
    for connection, _, db_path in _connections(context):
        connection.close()
        # a cache key within the run, never reported: the staged copy does not change during a run
        key = (db_path, _KEYS.get(db_path), os.path.getsize(db_path))
        if key[1] is None:
            continue
        if key not in _COPIES:
            _COPIES[key] = _plain_copy(db_path, key[1])
        plain, users = _COPIES[key]
        if plain:
            copies[plain], _USERS[plain] = db_path, users
    return copies


class _Copies:
    """The run's context, giving each copy the relative path of its database."""

    def __init__(self, context, copies):
        self._context, self._copies = context, copies

    def get_relative_path(self, path):
        return self._context.get_relative_path(self._copies.get(path, path))

    def __getattr__(self, name):
        return getattr(self._context, name)


def _carved(context, headers, rows, source):
    """The messages artifact with the recovery columns and the deleted messages carved from the
    working copies (lexis_carving), each read by base.wechat_messages in its database's place."""
    result, copies = carving.Result([], []), {}
    try:
        copies = _plain_copies(context)

        def run(files):
            # recovered() swaps one copy for its working copy: that database reads it, the others are read as usual
            _PLAIN.update(zip([db for c, db in copies.items() if c not in files], [f for f in files if f not in copies]))
            try:
                return base.wechat_messages.__wrapped__(context)
            finally:
                _PLAIN.clear()
        if copies:
            result = carving.recovered(run, list(copies), rows, _Copies(context, copies),
                                       identity=_IDENTITY, chat_tables=tuple(_CHATS), name='wechat_messages')
        _RESULTS[tuple(context.get_files_found())] = result, copies
    except Exception as error:  # pylint: disable=broad-exception-caught
        logfunc(f'LEXIS carving: wechat_messages: {error}')
    headers, out = carving.marked(headers, rows, result[0], result.edits)
    names = carving.header_names(headers)
    state = names.index('Chat In Active Database')
    talker, msg_id = (names.index(n) if n in names else None for n in ('Talker', 'Message ID'))
    for at, item in enumerate(result[0], len(rows)):
        known, row = _USERS.get(item[2]), out[at]
        if msg_id is not None and isinstance(row[msg_id], int) and row[msg_id] < 0:
            # a row id lost or held by a live row: the negative one it was read under exists only in the copy
            row = row[:msg_id] + ('',) + row[msg_id + 1:]
        if talker is not None and known is not None and row[talker]:
            # Chat In Active Database: the chat key (talker) looked up in the active rconversation table
            row = row[:state] + ('Yes' if row[talker] in known else 'No',) + row[state + 1:]
        out[at] = row
    used = [context.get_relative_path(copies[p]) for p in result[1] if p in copies]
    return headers, out, '\n'.join(dict.fromkeys(s for s in str(source or '').split('\n') + used if s))


_NOTE = (' LEXIS: this module replaces the weChat.py artifacts with the same keys and names. '
         'Where no preference value reproduces an account directory name, the uin is read from '
         'the 4-byte big-endian integers in cdninfo_new.cache and cdninfo_mobile_net_new.cache '
         'of that directory, and used only if it reproduces the name. Account directories without an '
         'EnMicroMsg.db are not read.')

__artifacts_v2__ = copy.deepcopy(base.__artifacts_v2__)
for _info in __artifacts_v2__.values():
    _info['paths'] = (tuple(_info['paths']) + tuple(f'*/com.tencent.mm/MicroMsg/*/{c}' for c in _CDNINFO)
                      + (cipher.PATHS if cipher else ()))
    if cipher:
        _info['notes'] = _info.get('notes', '').replace(base.OPEN_NOTE, cipher.KEY_NOTE) + _NOTE + cipher.NOTE
        _info['requirements'] = 'sqlcipher3'
    else:
        _info['notes'] = _info.get('notes', '') + _NOTE
    _info['author'] = ', '.join(dict.fromkeys(a.strip() for a in f"{_info['author']}, @G33KF, Claude".split(',') if a.strip()))
    _info['last_update_date'] = '2026-12-05'


_CALL_NOTE = (' On a type 50 row the call text the application shows (Message here, Call Summary in '
              'WeChat - Calls) is the msg element of VoIPBubbleMsg, else, where the content column holds '
              'only a short string such as voip_content_voice, the third field of the lvbuffer column: a { '
              'byte, a four-byte integer, then two strings each preceded by a two-byte big-endian length. '
              'That layout is read as observed, not from a published source; on every row examined that '
              'held both, the lvbuffer string equalled the msg element. An lvbuffer of any other shape '
              'leaves the stored value in place.')
for _key in ('wechat_messages', 'wechat_calls'):
    __artifacts_v2__[_key]['notes'] += _CALL_NOTE

_ACCOUNT_NOTE = (' Account ID and Account Name are userinfo ids 2 and 4 of the EnMicroMsg.db in the row\'s own account '
                 'folder, as on WeChat - Messages, and every contact name (remark, else nickname) is read from that '
                 'same account\'s rcontact: a remark is the account\'s own, so another account\'s is never shown. '
                 'Tested on synthetic databases (two accounts knowing one contact under two remarks).')
for _key in ('wechat_messages', 'wechat_contacts', 'wechat_conversations', 'wechat_calls', 'wechat_payments',
             'wechat_locations', 'wechat_moments', 'wechat_moments_reactions', 'wechat_group_members'):
    __artifacts_v2__[_key]['notes'] += _ACCOUNT_NOTE

_CARVING_NOTE = (
    ' Deleted messages: each EnMicroMsg.db read is copied, freed pages included, to a temporary folder, and the copy '
    'is used only when plain SQLite opens it and its quick_check is ok; a database with a non-empty -wal beside it is '
    'not carved (logged).' + (cipher.CARVING_NOTE if cipher else '') + ' Its carved records are read with this '
    'artifact\'s query. A record with the same values in a UNIQUE '
    'index as a live row is left out. A record with its row id is deleted when no live row has that row id, or the '
    'live row there has another msgSvrId, talker or createTime (unless message is AUTOINCREMENT, which never reuses '
    'a row id); with the same three values and another text it is an earlier version. A record whose row id was lost '
    'is an earlier version when exactly one live row has the same msgSvrId, talker and createTime, otherwise deleted. '
    'A record of a freed page matched to message by its shape alone (column count, declared types, NOT NULL) is only '
    'ever deleted, reliability low (freelist). Deleted rows have Record Status Deleted, Recovered Via carving and '
    'Recovered naming the table and its reliability; their Message ID is empty where the row id was lost or is held '
    'by a live row. An earlier version is the live row\'s Edit History, never a row of its own. '
    'Chat In Active Database: Yes or No as the row\'s Talker is or is not a username of '
    'the active rconversation table, empty when that table cannot be read. The copy is deleted at exit. Tested on '
    'synthetic databases only.')
__artifacts_v2__['wechat_messages']['notes'] += _CARVING_NOTE
__artifacts_v2__['wechat_recovered_chats'] = {
    'name': 'WeChat - Recovered Chats',
    'description': 'Deleted conversation records carved from the WeChat database.',
    'author': '@G33KF, Claude', 'creation_date': '2026-11-04', 'last_update_date': '2026-12-05',
    'requirements': 'none', 'category': __artifacts_v2__['wechat_messages']['category'],
    'notes': ('Records of the rconversation table carved from the working copy of each EnMicroMsg.db (see WeChat - '
              'Messages) that the active table no longer holds, one row per record, with its reliability and where '
              'the carver found it. Chat Key is rconversation.username as stored, the Talker of its messages; '
              'rconversation has no subject column. Messages Recovered With It is blank: the messages query does not '
              'read rconversation, so no message needs the record to come back; the messages of that chat are the '
              'rows of WeChat - Messages with that Talker and Chat In Active Database No. Database is the path of '
              'the database in the extraction. Tested on synthetic databases only. ' + carving.KNOWN_LIMIT),
    'paths': __artifacts_v2__['wechat_messages']['paths'], 'output_types': 'standard', 'artifact_icon': 'trash-2'}
__artifacts_v2__['wechat_unattributed_carved_records'] = {
    'name': 'WeChat - Unattributed Carved Records',
    'description': 'Carved records no single table of the WeChat database can claim.',
    'author': '@G33KF, Claude', 'creation_date': '2026-11-03', 'last_update_date': '2026-12-05',
    'requirements': 'none', 'category': __artifacts_v2__['wechat_messages']['category'],
    'notes': ('Records carved from the working copy of each EnMicroMsg.db (see WeChat - Messages) that no single '
              'table can claim: a freed page whose records fit more than one table (Table Candidates lists them), or '
              'a record with NULL in a NOT NULL column, which was never a row of its table. They are not shown in '
              'any chat. Database is the path of the database in the extraction. Tested on synthetic '
              'databases only.'),
    'paths': __artifacts_v2__['wechat_messages']['paths'], 'output_types': 'standard', 'artifact_icon': 'trash-2'}


def _lvbuffer_text(blob):
    """The third field of a call row's lvbuffer, or '' when it does not have the observed shape."""
    if not isinstance(blob, bytes) or blob[:1] != b'{':
        return ''
    fields, at = [], 5
    for _ in range(2):
        if at + 2 > len(blob):
            return ''
        (length,) = struct.unpack('>H', blob[at:at + 2])
        fields.append(blob[at + 2:at + 2 + length])
        at += 2 + length
    if at > len(blob):
        return ''
    try:
        return fields[1].decode('utf-8').strip()
    except UnicodeDecodeError:
        return ''


def _call_texts(context):
    """{(time, talker, msg id): call text} for the type 50 rows of every account database."""
    rows, _ = base._query(context, 'SELECT createTime, talker, msgId, content, lvbuffer FROM message WHERE type = 50')  # pylint: disable=protected-access
    texts = {}
    for (created, talker, msg_id, content, lvbuffer), _ in rows:
        root = base._xml_root(base._split_sender(talker, 0, content)[1])  # pylint: disable=protected-access
        text = base._find_text(root, './VoIPBubbleMsg/msg') or _lvbuffer_text(lvbuffer)  # pylint: disable=protected-access
        if text:
            texts[(base._ms_time(created), talker or '', msg_id if msg_id is not None else '')] = text  # pylint: disable=protected-access
    return texts


@artifact_processor
def wechat_messages(context):
    headers, rows, sources = _carved(context, *base.wechat_messages.__wrapped__(context))
    texts = _call_texts(context)
    # columns: 0 time, 4 Message, 6 Talker, 9 type, 17 Message ID
    rows = [row[:4] + (texts.get((row[0], row[6], row[17]), row[4]),) + row[5:] if row[9] == 50 else row
            for row in rows]
    return headers, rows, sources


@artifact_processor
def wechat_contacts(context):
    return base.wechat_contacts.__wrapped__(context)


@artifact_processor
def wechat_conversations(context):
    return base.wechat_conversations.__wrapped__(context)


@artifact_processor
def wechat_account(context):
    return base.wechat_account.__wrapped__(context)


@artifact_processor
def wechat_calls(context):
    headers, rows, sources = base.wechat_calls.__wrapped__(context)
    texts = _call_texts(context)
    # columns: 0 time, 4 Talker, 5 Call Summary, 9 Message ID
    rows = [row[:5] + (texts.get((row[0], row[4], row[9]), row[5]),) + row[6:] for row in rows]
    return headers, rows, sources


@artifact_processor
def wechat_payments(context):
    return base.wechat_payments.__wrapped__(context)


@artifact_processor
def wechat_locations(context):
    return base.wechat_locations.__wrapped__(context)


@artifact_processor
def wechat_moments(context):
    return base.wechat_moments.__wrapped__(context)


@artifact_processor
def wechat_moments_reactions(context):
    return base.wechat_moments_reactions.__wrapped__(context)


@artifact_processor
def wechat_group_members(context):
    return base.wechat_group_members.__wrapped__(context)


@artifact_processor
def wechat_recovered_chats(context):
    if tuple(context.get_files_found()) not in _RESULTS:   # the messages artifact has not run yet: run order is not guaranteed
        wechat_messages.__wrapped__(context)
    result, copies = _RESULTS.get(tuple(context.get_files_found()), (carving.Result([], []), {}))
    rows, used = [], []
    for chat, row in zip(result.chats, carving.chat_rows(result.chats, _CHATS)):
        # Database: the database in the extraction, never the temporary copy the carver read
        database = context.get_relative_path(copies.get(chat['path'], chat['path']))
        rows.append(row[:-1] + (database,))
        used.append(database)
    return carving.CHATS, rows, '\n'.join(dict.fromkeys(used))


@artifact_processor
def wechat_unattributed_carved_records(context):
    rows, used = [], []
    for plain, db_path in _plain_copies(context).items():
        records = carving.classify(plain, identity=_IDENTITY).unattributed
        rows += carving.unattributed(context.get_relative_path(db_path), records)
        used += [context.get_relative_path(db_path)] if records else []
    return carving.UNATTRIBUTED, rows, '\n'.join(used)
