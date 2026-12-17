"""LEXIS_WhatsApp names the message types the standard artifacts show as numbers, describes in a
Content column what a row without text was (deleted, view once, poll, contact card, edited), and
lists contact cards and view-once media."""
import importlib
import pathlib
import sqlite3
import sys
import tempfile
import unittest
import zlib
from unittest.mock import patch

from Crypto.Cipher import AES

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_WhatsApp as lexis  # pylint: disable=wrong-import-position
from scripts.lexis_artifacts import lexis_common  # pylint: disable=wrong-import-position

# The backup twins need the reserved decryption (WAdec_LE): its source where this tree has it, else the sealed module
# an LE key opened at import; without either (the public copy) they are skipped.
_CIPHER = lexis_common.HERE / 'lexis_whatsapp_cipher.py'
if lexis.cipher is None and _CIPHER.is_file():
    lexis.cipher = lexis_common.load(_CIPHER, 'lexis_whatsapp_cipher_test')

SCHEMA = '''
CREATE TABLE jid (_id INTEGER PRIMARY KEY, raw_string TEXT);
CREATE TABLE chat (_id INTEGER PRIMARY KEY, jid_row_id INTEGER, subject TEXT);
CREATE TABLE message (_id INTEGER PRIMARY KEY, chat_row_id INTEGER, from_me INTEGER, key_id TEXT,
    timestamp INTEGER, received_timestamp INTEGER, message_type INTEGER, text_data TEXT,
    sender_jid_row_id INTEGER);
CREATE TABLE message_media (message_row_id INTEGER, file_path TEXT, file_size INTEGER, file_hash);
CREATE TABLE message_location (message_row_id INTEGER, latitude REAL, longitude REAL,
    live_location_share_duration INTEGER, live_location_final_latitude REAL,
    live_location_final_longitude REAL, live_location_final_timestamp INTEGER);
CREATE TABLE message_revoked (message_row_id INTEGER, revoked_key_id TEXT, admin_jid_row_id INTEGER,
    revoke_timestamp INTEGER);
CREATE TABLE message_poll (message_row_id INTEGER, selectable_options_count INTEGER);
CREATE TABLE message_poll_option (_id INTEGER PRIMARY KEY, message_row_id INTEGER, option_name TEXT,
    vote_total INTEGER);
CREATE TABLE message_vcard (_id INTEGER PRIMARY KEY, message_row_id INTEGER, vcard TEXT);
CREATE TABLE message_edit_info (message_row_id INTEGER, original_key_id TEXT, edited_timestamp INTEGER,
    sender_timestamp INTEGER);
CREATE TABLE message_quoted (message_row_id INTEGER PRIMARY KEY, chat_row_id INTEGER, from_me INTEGER,
    sender_jid_row_id INTEGER, key_id TEXT, timestamp INTEGER, message_type INTEGER, text_data TEXT);
CREATE TABLE message_add_on (_id INTEGER PRIMARY KEY, chat_row_id INTEGER, from_me INTEGER, key_id TEXT,
    sender_jid_row_id INTEGER, parent_message_row_id INTEGER, timestamp INTEGER);
CREATE TABLE message_add_on_reaction (message_add_on_row_id INTEGER PRIMARY KEY, reaction TEXT,
    sender_timestamp INTEGER);
CREATE TABLE message_system (message_row_id INTEGER PRIMARY KEY, action_type INTEGER);
CREATE TABLE message_system_chat_participant (message_row_id INTEGER, user_jid_row_id INTEGER);
CREATE TABLE message_system_group (message_row_id INTEGER PRIMARY KEY, is_me_joined INTEGER);
CREATE TABLE message_system_number_change (message_row_id INTEGER PRIMARY KEY, old_jid_row_id INTEGER,
    new_jid_row_id INTEGER);
CREATE TABLE message_system_photo_change (message_row_id INTEGER PRIMARY KEY, new_photo_id TEXT, old_photo BLOB,
    new_photo BLOB);
CREATE TABLE message_system_value_change (message_row_id INTEGER PRIMARY KEY, old_data TEXT);
CREATE TABLE call_log (_id INTEGER PRIMARY KEY, jid_row_id INTEGER, from_me INTEGER, timestamp INTEGER,
    video_call INTEGER, duration INTEGER, call_result INTEGER, group_jid_row_id INTEGER);
CREATE TABLE message_call_log (message_row_id INTEGER PRIMARY KEY, call_log_row_id INTEGER);
CREATE TABLE message_ephemeral_setting (message_row_id INTEGER PRIMARY KEY, setting_duration INTEGER);
'''
VCARD = 'BEGIN:VCARD\nVERSION:3.0\nFN:Jane Roe\nTEL;type=CELL:+1 555 0100\nTEL:+1 555 0101\nEND:VCARD'
# _id: (message_type, text_data, from_me)
ROWS = {1: (15, None, 0), 2: (64, None, 0), 3: (42, None, 0), 4: (66, 'Lunch?', 1), 5: (4, None, 0),
        6: (0, 'fixed text', 1), 7: (15, None, 1), 8: (82, None, 0), 9: (7, None, 0), 10: (90, None, 1),
        11: (90, None, 0), 12: (36, None, 0), 13: (7, None, 1)}


def build(root, drop=()):
    path = root / 'data/data/com.whatsapp/databases/msgstore.db'
    path.parent.mkdir(parents=True, exist_ok=True)
    db = sqlite3.connect(path)
    db.executescript(SCHEMA)
    db.executemany('INSERT INTO jid VALUES (?, ?)', [(1, '111@s.whatsapp.net'), (2, '999@s.whatsapp.net'),
                                                    (3, '123-456@g.us')])
    db.executemany('INSERT INTO chat VALUES (?, ?, ?)', [(1, 1, None), (2, 3, 'Team')])
    for n, (kind, text, from_me) in ROWS.items():
        db.execute('INSERT INTO message VALUES (?, 1, ?, ?, ?, 0, ?, ?, NULL)',
                   (n, from_me, f'K{n:019d}', n * 1_000_000, kind, text))
    db.execute('INSERT INTO message_revoked VALUES (1, ?, NULL, 1700000000000)', ('K' + '1' * 19,))
    db.execute('INSERT INTO message_revoked VALUES (2, ?, 2, 1700000001000)', ('K' + '2' * 19,))
    db.execute('INSERT INTO message_poll VALUES (4, 1)')
    db.execute("INSERT INTO message_media VALUES (3, NULL, 10, 'q83vEjRWeJA=')")   # view once: the file is gone
    db.execute("INSERT INTO message_media VALUES (8, NULL, 10, x'0102')")          # a BLOB value
    db.executemany('INSERT INTO message_poll_option VALUES (?, 4, ?, ?)', [(1, 'Yes', 2), (2, 'No', 0)])
    db.execute('INSERT INTO message_vcard VALUES (1, 5, ?)', (VCARD,))
    db.execute('INSERT INTO message_edit_info VALUES (6, ?, 1700000002000, 0)', ('K' + '6' * 19,))
    db.execute("INSERT INTO message_quoted VALUES (6, 1, 0, 2, 'Q1', 1, 0, 'Lunch?')")      # a reply to a text
    db.execute("INSERT INTO message_quoted VALUES (8, 1, 1, NULL, 'Q2', 1, 4, NULL)")      # to a contact card of mine
    db.executemany('INSERT INTO message_add_on VALUES (?, 1, ?, ?, ?, 4, ?)',          # on the poll, out of time order
                   [(1, 0, 'A1', None, 30), (2, 1, 'A2', None, 10), (3, 0, 'A3', 2, 20)])  # 1: no sender, one-to-one
    db.executemany('INSERT INTO message_add_on_reaction VALUES (?, ?, 0)',
                   [(1, '❤'), (2, '👍'), (3, '')])                            # 3: a removed reaction
    db.execute('INSERT INTO message_system VALUES (9, 67)')
    db.execute('INSERT INTO message_system VALUES (13, 185)')                 # in neither catalog
    db.execute('INSERT INTO message_ephemeral_setting VALUES (12, 604800)')   # disappearing messages on, 7 days
    # every companion table at once, so the test covers each rendering: several rows, a jid lookup and a jid row
    # that is gone, NULL and BLOB columns
    db.executemany('INSERT INTO message_system_chat_participant VALUES (9, ?)', [(1,), (2,)])
    db.execute('INSERT INTO message_system_group VALUES (9, 1)')
    db.execute('INSERT INTO message_system_number_change VALUES (9, 1, 42)')
    db.execute("INSERT INTO message_system_photo_change VALUES (9, 'P1', NULL, x'FFD8FF')")
    db.execute("INSERT INTO message_system_value_change VALUES (9, 'Old name')")
    db.executemany('INSERT INTO call_log VALUES (?, ?, ?, ?, ?, ?, ?, ?)', [
        (5, 1, 1, 10000000, 1, 3725, 5, None),   # 10: a video call of 1 h 2 min 5 s
        (7, 1, 0, 20000000, 0, 61, 2, None),     # no message: joins chat 1
        (8, 2, 0, 21000000, 0, 0, 3, None),      # no message, and 999 has no chat: Call Logs only
        (9, 2, 1, 22000000, 1, 10, 1, 3)])       # a group call with no message: joins Team
    db.executemany('INSERT INTO message_call_log VALUES (?, ?)', [(10, 5), (11, 6)])  # 11: its call record is gone
    for table in drop:
        db.execute(f'DROP TABLE {table}')
    db.commit()
    db.close()
    return path


class Context:
    def __init__(self, root, files):
        self.root, self.files = root, [str(f) for f in files]

    def get_files_found(self):
        return self.files

    def get_relative_path(self, path):
        return str(pathlib.Path(path).relative_to(self.root)).replace('\\', '/')

    def get_report_folder(self):
        return str(self.root / 'report' / '_HTML' / 'WhatsApp')


def crypt12(key, plain):
    """A crypt12 backup of plain, laid out as test_lexis_whatsapp.py writes one."""
    iv = b'\x12' * 16
    body, tag = AES.new(key, AES.MODE_GCM, nonce=iv).encrypt_and_digest(zlib.compress(plain))
    return b'\x00\x01\x01' + b'S' * 32 + b'G' * 16 + iv + body + tag + b'1234'


@unittest.skipUnless(lexis.cipher, 'the reserved WhatsApp decryption is not in this tree (public copy)')
class TestBackupTwins(unittest.TestCase):
    """Spec 2026-11-09: every artifact that reads msgstore.db has a twin over each decrypted backup. A backup holding
    the active database itself makes each twin give exactly the live artifact's rows, with Backup naming it."""

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        self.root = pathlib.Path(self.tmp.name)
        active, key = build(self.root), b'K' * 32
        key_file = self.root / 'data/data/com.whatsapp/files/key'
        key_file.parent.mkdir(parents=True)
        key_file.write_bytes(b'\xac\xed' + b'x' * 124 + key)
        backup = self.root / 'sdcard/Android/media/com.whatsapp/WhatsApp/Databases/msgstore.db.crypt12'
        backup.parent.mkdir(parents=True)
        backup.write_bytes(crypt12(key, active.read_bytes()))
        self.context = Context(self.root, [active, key_file, backup])
        lexis._PREPARED.clear()  # pylint: disable=protected-access
        lexis._RESULTS.clear()  # pylint: disable=protected-access

    def tearDown(self):
        self.tmp.cleanup()

    def rows_of(self, name):
        with patch.object(lexis, 'logfunc'), patch.object(lexis.wa, 'logfunc'), patch.object(lexis.carving, 'logfunc'):
            headers, rows, source = getattr(lexis, name).__wrapped__(self.context)
        return [h if isinstance(h, str) else h[0] for h in headers], rows, source

    def test_every_twin_gives_the_live_rows_with_the_backup(self):
        label = 'WhatsApp (com.whatsapp) \u00b7 msgstore.db.crypt12 \u00b7 last message 1970-01-01 03:36:40 UTC'
        counts = {}
        for base in lexis._BACKUP_BASES:  # pylint: disable=protected-access
            if base in lexis._CHAT_JID:  # pylint: disable=protected-access
                continue                 # the message twins: TestBackups and TestRecoveryColumns
            names, rows, source = self.rows_of(lexis._backup_key(base))  # pylint: disable=protected-access
            live_names, live, _ = self.rows_of(base)
            width = len(names) - 1
            self.assertEqual(names[-1], 'Backup', base)
            self.assertEqual(names[:width], live_names[:width], base)
            self.assertEqual(sorted(repr(r[:width]) for r in rows), sorted(repr(r[:width]) for r in live), base)
            self.assertEqual({r[-1] for r in rows}, {label} if rows else set(), base)
            self.assertTrue(source.endswith('msgstore.db.crypt12'), base)
            counts[base] = len(rows)
        for base in ('get_whatsapp_call_logs', 'get_whatsapp_reactions', 'get_whatsapp_message_edits',
                     'get_whatsapp_revoked_messages', 'get_whatsapp_polls', 'get_whatsapp_system_events',
                     'get_whatsapp_contact_cards', 'get_whatsapp_view_once'):
            self.assertGreater(counts[base], 0, base)
        # the backup adds nothing to the live list: the active database holds every message it holds
        names, rows, _ = self.rows_of('get_whatsapp_one_to_one_messages')
        self.assertNotIn('backup', {r[names.index('Recovered Via')] for r in rows})

    def test_fifteen_twins_registered(self):
        keys = [lexis._backup_key(b) for b in lexis._BACKUP_BASES]  # pylint: disable=protected-access
        self.assertEqual(len(set(keys)), 15)
        names = [info['name'] for info in lexis.__artifacts_v2__.values()]
        self.assertEqual(len(names), len(set(names)))
        for key in keys:
            info = lexis.__artifacts_v2__[key]
            self.assertTrue(info['name'].startswith('WhatsApp Backups - '), key)
            self.assertLessEqual(set(lexis._BACKUP_PATHS), set(info['paths']), key)  # pylint: disable=protected-access
        self.assertNotIn('get_whatsapp_backup_contacts', lexis.__artifacts_v2__)   # wa.db is not in a backup


class TestTypes(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        self.root = pathlib.Path(self.tmp.name)
        lexis._PREPARED.clear()  # pylint: disable=protected-access

    def tearDown(self):
        self.tmp.cleanup()

    def run_artifact(self, name, drop=()):
        context = Context(self.root, [build(self.root, drop)])
        with patch.object(lexis, 'logfunc'), patch.object(lexis.wa, 'logfunc'), patch.object(lexis.carving, 'logfunc'):
            return getattr(lexis, name).__wrapped__(context)

    def table(self, name, drop=()):
        headers, rows, _ = self.run_artifact(name, drop)
        names = [h if isinstance(h, str) else h[0] for h in headers]
        return names, [dict(zip(names, r)) for r in rows]

    def test_labels_and_content(self):
        names, rows = self.table('get_whatsapp_one_to_one_messages')
        i = names.index('Message Type')
        self.assertEqual(names[i + 1:i + 6], ['Content', 'Quoted Sender', 'Quoted Message', 'Reactions',
                                              'Media File Hash (as stored)'])   # the public columns in their order
        # LEXIS extras after the public columns: Edited At, then Account ID, App and the recovery columns
        self.assertEqual(names[names.index('Other Participant JID'):],
                         ['Other Participant JID', 'Edited At', 'Account ID', 'App'] + list(lexis.carving.RECOVERY))
        by_ts = {r['Message Timestamp'].timestamp() // 1000: r for r in rows}
        got = {n: (by_ts[n]['Message Type'], by_ts[n]['Content'], by_ts[n]['Message']) for n in ROWS}
        self.assertEqual(got[1], ('Deleted For Everyone', 'Deleted for everyone at 2023-11-14 22:13:20 UTC', None))
        self.assertEqual(got[2], ('Deleted By Admin',
                                  'Deleted by admin 999@s.whatsapp.net at 2023-11-14 22:13:21 UTC', None))
        self.assertEqual(got[3], ('View Once Picture', 'View once picture', None))
        self.assertEqual(got[4], ('Poll', 'Poll: Yes (2), No (0)', 'Lunch?'))
        self.assertEqual(got[5], ('Contact Card', 'Contact card: Jane Roe +1 555 0100, +1 555 0101', None))
        self.assertEqual(got[6], ('Text', '', 'fixed text'))      # the edit is in Edited At, not in Content
        self.assertEqual(by_ts[6]['Edited At'].strftime('%Y-%m-%d %H:%M:%S %Z'), '2023-11-14 22:13:22 UTC')
        self.assertEqual({by_ts[n]['Edited At'] for n in ROWS if n != 6}, {''})
        self.assertEqual(got[7], ('Deleted For Everyone', 'Deleted for everyone', None))   # no message_revoked row
        self.assertEqual(got[8], ('View Once Audio', 'View once audio', None))
        self.assertEqual(got[9][1], 'System event: end-to-end encryption notice (start of the chat) (action type 67); '
                                    'chat_participant: user_jid 111@s.whatsapp.net, 999@s.whatsapp.net; '
                                    'group: is_me_joined 1; '
                                    'number_change: old_jid 111@s.whatsapp.net, new_jid 42 (not in jid); '
                                    'photo_change: new_photo_id P1, new_photo 3 bytes; '
                                    'value_change: old_data Old name')
        self.assertEqual(got[10], ('Call', 'Video call, duration 01:02:05, answered (call result 5)', None))
        self.assertEqual(got[11], ('Call', 'Call: call_log holds no row with its call_log_row_id', None))
        self.assertEqual(got[12], ('Disappearing Messages On Or Off',
                                   'Disappearing messages timer: 7 days (setting_duration 604800)', None))
        self.assertEqual(got[13][1], 'System event, action type 185 (as stored)')

    def test_calls_with_no_message(self):
        _, rows = self.table('get_whatsapp_one_to_one_messages')
        calls = [r for r in rows if r['Message Type'] == 'Call' and 'call_log only' in r['Content']]
        self.assertEqual([(r['Other Participant JID'], r['Message Direction'], r['Content']) for r in calls],
                         [('111@s.whatsapp.net', 'Incoming',
                           'Voice call, duration 00:01:01, not answered (call result 2) (in call_log only: no message in the chat)')])
        self.assertEqual(sum(r['Message Type'] == 'Call' for r in rows), 3)   # 10, 11 and the one above, none twice

    def test_group_call_with_no_message(self):
        _, group = self.table('get_whatsapp_group_messages')
        calls = [r for r in group if r['Message Type'] == 'Call']
        self.assertEqual([(r['Group JID'], r['Message Direction']) for r in calls], [('123-456@g.us', 'Outgoing')])

    def test_quotes_and_reactions(self):
        names, rows = self.table('get_whatsapp_one_to_one_messages')
        i = names.index('Content')
        self.assertEqual(names[i + 1:i + 4], ['Quoted Sender', 'Quoted Message', 'Reactions'])
        by_ts = {r['Message Timestamp'].timestamp() // 1000: r for r in rows}
        self.assertEqual((by_ts[6]['Quoted Sender'], by_ts[6]['Quoted Message']), ('999@s.whatsapp.net', 'Lunch?'))
        self.assertEqual((by_ts[8]['Quoted Sender'], by_ts[8]['Quoted Message']), ('Self', '[Contact Card]'))
        self.assertEqual(by_ts[4]['Reactions'], '👍 Self; ❤ 111@s.whatsapp.net')   # time order, chat jid, no empty
        self.assertEqual({by_ts[n]['Reactions'] for n in ROWS if n != 4}, {''})
        self.assertEqual({by_ts[n]['Quoted Message'] for n in ROWS if n not in (6, 8)}, {''})

    def test_media_file_hash_as_stored(self):
        names, rows = self.table('get_whatsapp_one_to_one_messages')
        self.assertEqual(names[names.index('Reactions') + 1], 'Media File Hash (as stored)')
        by_ts = {r['Message Timestamp'].timestamp() // 1000: r for r in rows}
        self.assertEqual((by_ts[3]['Media File Hash (as stored)'], by_ts[8]['Media File Hash (as stored)']),
                         ('q83vEjRWeJA=', 'AQI='))
        self.assertEqual({by_ts[n]['Media File Hash (as stored)'] for n in ROWS if n not in (3, 8)}, {''})
        self.assertEqual(by_ts[3]['Content'], 'View once picture')   # the other pieces stay in place

    def test_missing_tables_leave_content_blank(self):
        _, rows = self.table('get_whatsapp_one_to_one_messages',
                             drop=('message_vcard', 'message_revoked', 'message_poll', 'message_poll_option',
                                   'message_edit_info', 'message_quoted', 'message_add_on', 'message_add_on_reaction',
                                   'message_system', 'message_call_log'))
        by_ts = {r['Message Timestamp'].timestamp() // 1000: r for r in rows}
        self.assertEqual(by_ts[5]['Content'], '')
        self.assertEqual(by_ts[1]['Content'], 'Deleted for everyone')    # still known from the type
        self.assertEqual(len(rows), len(ROWS))
        self.assertEqual({(r['Quoted Message'], r['Reactions']) for r in rows}, {('', '')})

    def changed(self, name, sql):
        """The artifact on the fixture database changed by sql (invented values, the real schema altered)."""
        path = build(self.root)
        db = sqlite3.connect(path)
        db.executescript(sql)
        db.close()
        with patch.object(lexis, 'logfunc'), patch.object(lexis.wa, 'logfunc'), patch.object(lexis.carving, 'logfunc'):
            headers, rows, _ = getattr(lexis, name).__wrapped__(Context(self.root, [path]))
        names = [h if isinstance(h, str) else h[0] for h in headers]
        return names, [dict(zip(names, r)) for r in rows]

    def test_missing_column_leaves_out_only_its_part(self):
        """A message_system_<name> table without message_row_id and a poll option table without vote_total: the
        public reader would lose every content column; LEXIS loses only that table's part."""
        _, rows = self.changed('get_whatsapp_one_to_one_messages',
                               'CREATE TABLE message_system_extra (other INTEGER); INSERT INTO message_system_extra '
                               'VALUES (1); ALTER TABLE message_poll_option DROP COLUMN vote_total;')
        by_ts = {r['Message Timestamp'].timestamp() // 1000: r for r in rows}
        self.assertEqual(by_ts[4]['Content'], 'Poll: Yes, No')
        self.assertEqual(by_ts[6]['Quoted Message'], 'Lunch?')
        self.assertTrue(by_ts[9]['Content'].startswith('System event: end-to-end encryption notice'))

    def test_calls_without_call_log_table(self):
        _, rows = self.table('get_whatsapp_one_to_one_messages', drop=('call_log',))
        by_ts = {r['Message Timestamp'].timestamp() // 1000: r for r in rows}
        self.assertEqual({by_ts[n]['Content'] for n in (10, 11)}, {'Call: call_log holds no row with its call_log_row_id'})

    def test_channel_messages_get_the_content_columns(self):
        names, rows = self.changed('get_whatsapp_channel_messages', '''
            INSERT INTO jid VALUES (4, '120363000000000000@newsletter');
            INSERT INTO chat VALUES (3, 4, 'News');
            INSERT INTO message VALUES (14, 3, 0, 'K0000000000000000014', 14000000, 0, 15, NULL, NULL);
            INSERT INTO message_edit_info VALUES (14, 'K0000000000000000014', 1700000003000, 0);''')
        i = names.index('Media File Size')   # the last public column, then the LEXIS extras
        self.assertEqual(names[i + 1:i + 9], ['Content', 'Quoted Sender', 'Quoted Message', 'Reactions',
                                              'Media File Hash (as stored)', 'Edited At', 'Account ID', 'App'])
        self.assertEqual(len(rows), 1)
        self.assertEqual((rows[0]['Message Type'], rows[0]['Content']), ('Deleted For Everyone', 'Deleted for everyone'))
        self.assertEqual(rows[0]['Edited At'].strftime('%Y-%m-%d %H:%M:%S %Z'), '2023-11-14 22:13:23 UTC')

    def test_contact_cards(self):
        _, rows = self.table('get_whatsapp_contact_cards')
        self.assertEqual([(r['Name'], r['Phone Numbers'], r['Direction'], r['Chat']) for r in rows],
                         [('Jane Roe', '+1 555 0100, +1 555 0101', 'Incoming', '111@s.whatsapp.net')])
        self.assertEqual(rows[0]['App'], 'WhatsApp')

    def test_view_once(self):
        _, rows = self.table('get_whatsapp_view_once')
        self.assertEqual(sorted(r['Type'] for r in rows), ['View Once Audio', 'View Once Picture'])

    def test_lexis_artifacts_without_the_patch(self):
        # the public WhatsApp module changed so that patches/WhatsApp.diff no longer applies: the LEXIS-only
        # artifacts keep their own labels and vCard reader
        try:
            with patch.object(lexis_common, 'apply_patch', side_effect=ValueError('no longer applies')), \
                    patch.object(lexis_common, 'notice'):
                importlib.reload(lexis)
            self.assertFalse(getattr(lexis.wa, 'lexis_applied', False))
            _, rows = self.table('get_whatsapp_view_once')
            self.assertEqual(sorted(r['Type'] for r in rows), ['View Once Audio', 'View Once Picture'])
            self.root = self.root / 'second'   # a fresh msgstore.db for the second artifact
            _, rows = self.table('get_whatsapp_contact_cards')
            self.assertEqual([(r['Name'], r['Phone Numbers']) for r in rows], [('Jane Roe', '+1 555 0100, +1 555 0101')])
        finally:
            importlib.reload(lexis)
        self.assertTrue(lexis.wa.lexis_applied)

    def test_new_artifacts_registered(self):
        for key in ('get_whatsapp_contact_cards', 'get_whatsapp_view_once'):
            self.assertIn(key, lexis.__artifacts_v2__)
            self.assertEqual(getattr(lexis, key).__name__, key)


if __name__ == '__main__':
    unittest.main()
