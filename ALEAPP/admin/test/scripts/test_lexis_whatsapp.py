"""LEXIS_WhatsApp decrypts local WhatsApp backups, runs every WhatsApp artifact once per app data
directory (WhatsApp and WhatsApp Business) and adds the backup messages the active database lost."""
import hashlib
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
from scripts.lexis_artifacts.lexis_common import HERE, load  # pylint: disable=wrong-import-position

# The reserved decryption (LEXIS-LE, docs/le-only.txt) read from its source where this tree has it; without it a
# backup is only listed, and the tests that need it decrypted are skipped.
_CIPHER = HERE / 'lexis_whatsapp_cipher.py'
if lexis.cipher is None and _CIPHER.is_file():
    lexis.cipher = load(_CIPHER, 'lexis_whatsapp_cipher_test')
NO_CIPHER = 'lexis_whatsapp_cipher.py is not in this edition'

SCHEMA = '''
CREATE TABLE jid (_id INTEGER PRIMARY KEY, raw_string TEXT);
CREATE TABLE chat (_id INTEGER PRIMARY KEY, jid_row_id INTEGER, subject TEXT);
CREATE TABLE message (_id INTEGER PRIMARY KEY, chat_row_id INTEGER, from_me INTEGER, key_id TEXT,
    timestamp INTEGER, received_timestamp INTEGER, message_type INTEGER, text_data TEXT,
    sender_jid_row_id INTEGER);
CREATE TABLE message_media (message_row_id INTEGER, file_path TEXT, file_size INTEGER);
CREATE TABLE message_location (message_row_id INTEGER, latitude REAL, longitude REAL,
    live_location_share_duration INTEGER, live_location_final_latitude REAL,
    live_location_final_longitude REAL, live_location_final_timestamp INTEGER);
CREATE TABLE audit (n INTEGER);
CREATE TRIGGER message_bd BEFORE DELETE ON message BEGIN SELECT RAISE(ABORT, 'no deletes'); END;
'''
PEER, CHANNEL, GONE = '111@s.whatsapp.net', '123@newsletter', '222@s.whatsapp.net'
JIDS = {1: PEER, 2: CHANNEL, 3: GONE}   # chat _id = jid _id
# text -> (key_id, from_me, timestamp ms); the chat is 1 unless CHAT_OF says otherwise
MESSAGES = {'A': ('A' * 20, 0, 1_000_000), 'B': ('B' * 20, 1, 2_000_000), 'C': ('C' * 20, 0, 3_000_000),
            'D': ('D' * 20, 1, 4_000_000), 'E': ('E' * 20, 0, 5_000_000), 'F': ('F' * 20, 0, 6_000_000),
            'S1': ('', 0, 7_000_000), 'S2': ('', 0, 8_000_000), 'G': ('G' * 20, 0, 9_000_000),
            'N': ('N' * 20, 0, 10_000_000), 'X': ('X' * 20, 0, 11_000_000), 'Z': ('Z' * 20, 0, 12_000_000)}
CHAT_OF = {'N': 2, 'X': 3}


def msgstore(path, texts):
    path.parent.mkdir(parents=True, exist_ok=True)
    connection = sqlite3.connect(path)
    connection.executescript(SCHEMA)
    connection.executemany('INSERT INTO jid VALUES (?, ?)', JIDS.items())
    for chat in sorted({1} | {CHAT_OF.get(t, 1) for t in texts}):
        connection.execute('INSERT INTO chat VALUES (?, ?, NULL)', (chat, chat))
    for n, text in enumerate(texts, 1):
        key_id, from_me, timestamp = MESSAGES[text]
        connection.execute('INSERT INTO message VALUES (?, ?, ?, ?, ?, 0, 0, ?, NULL)',
                           (n, CHAT_OF.get(text, 1), from_me, key_id, timestamp, text))
    connection.commit()
    connection.close()
    return path.read_bytes()


def legacy_msgstore(path, texts):
    """The legacy schema: a messages table only."""
    path.parent.mkdir(parents=True, exist_ok=True)
    connection = sqlite3.connect(path)
    connection.execute('CREATE TABLE messages (_id INTEGER PRIMARY KEY, key_remote_jid TEXT, key_from_me INTEGER, '
                       'key_id TEXT, timestamp INTEGER, received_timestamp INTEGER, data TEXT, remote_resource TEXT, '
                       'media_url TEXT)')
    for n, text in enumerate(texts, 1):
        key_id, from_me, timestamp = MESSAGES[text]
        connection.execute('INSERT INTO messages VALUES (?, ?, ?, ?, ?, 0, ?, NULL, NULL)',
                           (n, JIDS[CHAT_OF.get(text, 1)], from_me, key_id, timestamp, text))
    connection.commit()
    connection.close()
    return path.read_bytes()


def by_name(headers, rows):
    names = [h if isinstance(h, str) else h[0] for h in headers]
    return [dict(zip(names, r)) for r in rows]


def gcm(key, iv, plain):
    cipher = AES.new(key, AES.MODE_GCM, nonce=iv)
    body, tag = cipher.encrypt_and_digest(zlib.compress(plain))
    return body, tag


def crypt12(key, db):
    iv = b'\x12' * 16
    body, tag = gcm(key, iv, db)
    return b'\x00\x01\x01' + b'S' * 32 + b'G' * 16 + iv + body + tag + b'1234'


def field(number, value):
    return bytes([number << 3 | 2, len(value)]) + value


def crypt14(key, db):
    iv = b'\x14' * 16
    proto = field(2, b'\x08\x01' + field(3, b'S' * 32) + field(4, b'G' * 16) + field(6, iv))
    body, tag = gcm(key, iv, db)
    return bytes([len(proto), 1]) + proto + body + tag + b'M' * 16


def crypt15(root, db):
    iv = b'\x15' * 16
    proto = field(3, field(1, iv))
    body, tag = gcm(lexis.cipher.hkdf(root), iv, db)
    return bytes([len(proto)]) + proto + body + tag + b'M' * 16


def write(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(data)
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


@unittest.skipUnless(lexis.cipher, NO_CIPHER)
class TestCrypto(unittest.TestCase):
    def test_hkdf_is_rfc5869(self):
        # RFC 5869 test case 3 (zero-length salt is a zero salt; info empty) reworked for our info
        prk = bytes.fromhex('19ef24a32c717b167f33a91d6f648bdf96596776afdb6377ac434c1c293ccb04')
        ikm = bytes.fromhex('0b' * 22)
        import hmac  # pylint: disable=import-outside-toplevel
        self.assertEqual(hmac.new(b'\x00' * 32, ikm, hashlib.sha256).digest(), prk)
        self.assertEqual(lexis.cipher.hkdf(ikm, b'')[:16].hex(), '8da4e775a563c18f715f802a063c5a31')

    def test_candidates_skip_salts(self):
        key = b'k' * 32
        data = crypt14(key, b'SQLite format 3\x00' + b'\x00' * 100)
        candidates = lexis.cipher.candidates(data[:1024])
        self.assertIn((b'\x14' * 16, 2 + data[0]), candidates)


class TestWithoutCipher(unittest.TestCase):
    def test_backup_listed_not_decrypted(self):
        """Without the reserved decryption the backup is listed, not decrypted, and the note says why."""
        with tempfile.TemporaryDirectory() as tmp:
            root = pathlib.Path(tmp)
            app = root / 'data/data/com.whatsapp'
            files = [write(app / 'files/key', b'\xac\xed' + b'x' * 124 + b'K' * 32),
                     write(root / 'storage/emulated/0/Android/media/com.whatsapp/WhatsApp/Databases/msgstore.db.crypt14',
                           crypt14(b'K' * 32, msgstore(root / 'tmp/older.db', ['A'])))]
            lexis._PREPARED.clear()  # pylint: disable=protected-access
            with patch.object(lexis, 'cipher', None), patch.object(lexis, 'logfunc'), patch.object(lexis.wa, 'logfunc'):
                headers, rows, _ = lexis.get_whatsapp_backups.__wrapped__(Context(root, files))
            lexis._PREPARED.clear()  # pylint: disable=protected-access
        row = by_name(headers, rows)[0]
        self.assertEqual((row['Decrypted'], row['Decrypted Copy']), ('No', ''))
        self.assertIn('reserved module', row['Note'])
        self.assertTrue(row['Backup'].endswith('not decrypted'))


class TestAccount(unittest.TestCase):
    def test_registration_jid_when_cc_and_ph_are_absent(self):
        with tempfile.TemporaryDirectory() as tmp:
            prefs = pathlib.Path(tmp) / 'data/data/com.whatsapp/shared_prefs'
            light = write(prefs / 'com.whatsapp_preferences_light.xml', b'<map><string name="x">1</string></map>')
            reg = write(prefs / 'reg_prefs.xml', b'<map><string name="registration_jid">393330000000</string></map>')
            self.assertEqual(lexis._account([str(light)], 'com.whatsapp'), 'com.whatsapp')  # pylint: disable=protected-access
            self.assertEqual(lexis._account([str(light), str(reg)], 'com.whatsapp'), '+393330000000')  # pylint: disable=protected-access
            both = write(prefs / 'startup_prefs.xml', b'<map><string name="cc">39</string><string name="ph">3331111111</string></map>')
            self.assertEqual(lexis._account([str(reg), str(both)], 'com.whatsapp'), '+393331111111')  # pylint: disable=protected-access


class TestIdentification(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.root = pathlib.Path(self.tmp.name)

    def tearDown(self):
        self.tmp.cleanup()

    def run_artifact(self, name, files):
        with patch.object(lexis, 'logfunc'), patch.object(lexis.wa, 'check_in_media', side_effect=lambda p, name: 'ref:' + name):
            return getattr(lexis, name).__wrapped__(Context(self.root, files))

    def test_number_sources_and_reasons(self):
        wa = self.root / 'data/data/com.whatsapp'
        biz = self.root / 'data/user/10/com.whatsapp.w4b'
        files = [
            write(wa / 'shared_prefs/com.whatsapp_preferences_light.xml', b'<map><string name="x">1</string></map>'),
            write(wa / 'shared_prefs/register_phone_prefs.xml',
                  b'<map><string name="com.whatsapp.registration.RegisterPhone.country_code">39</string>'
                  b'<string name="com.whatsapp.registration.RegisterPhone.phone_number">3330000000</string></map>'),
            write(wa / 'shared_prefs/startup_prefs.xml', b'<map><string name="push_name">Ann</string></map>'),
            write(biz / 'databases/msgstore.db', b''),
            # backups only: no app data folder of the second user's personal WhatsApp
            write(self.root / 'storage/emulated/11/Android/media/com.whatsapp/WhatsApp/Databases/msgstore.db.crypt15', b'x'),
        ]
        _, rows, _ = self.run_artifact('get_whatsapp_account_identification', files)
        got = {r[0]: r[1:] for r in rows}
        self.assertEqual(got['WhatsApp'], ('+393330000000',
                                           'number typed at registration (RegisterPhone), not confirmed by the app',
                                           'Ann', ''))
        self.assertEqual(got['WhatsApp Business (Android user 10)'],
                         ('com.whatsapp.w4b', '', '', 'app preferences not in the extraction'))
        self.assertEqual(got['WhatsApp (Android user 11)'],
                         ('com.whatsapp', '', '', 'app data folder not in the extraction'))

    def test_preferences_without_number(self):
        prefs = self.root / 'data/data/com.whatsapp/shared_prefs'
        files = [write(prefs / 'reg_prefs.xml', b'<map><string name="registration_jid"></string></map>')]
        _, rows, _ = self.run_artifact('get_whatsapp_account_identification', files)
        self.assertEqual(rows, [('WhatsApp', 'com.whatsapp', '', '', 'preferences present, no number in them')])

    def test_profile_photos(self):
        files = []
        for base in ('data/data/com.whatsapp', 'data/user/0/com.whatsapp'):   # one container, two spellings
            for name in ('me.j', '393330000000@s.whatsapp.net.j', '120363-1@g.us.j', '1203@newsletter.j', '77@lid.j',
                         '13135550000@bot.j', '1700000000@broadcast.j', 'nosuffix.j'):
                files.append(write(self.root / base / 'files/Avatars' / name, b'\xff\xd8'))
        _, rows, _ = self.run_artifact('get_whatsapp_profile_photos', files)
        # the public artifact, run once per app data directory with Account ID and App added; the LEXIS
        # patch names the lid, bot and broadcast suffixes
        self.assertEqual(sorted(r[:4] for r in rows), [
            ('0', '120363-1@g.us', 'Group', 'ref:120363-1@g.us.j'),
            ('0', '1203@newsletter', 'Channel', 'ref:1203@newsletter.j'),
            ('0', '13135550000@bot', 'Bot', 'ref:13135550000@bot.j'),
            ('0', '1700000000@broadcast', 'Broadcast list', 'ref:1700000000@broadcast.j'),
            ('0', '393330000000@s.whatsapp.net', 'Contact', 'ref:393330000000@s.whatsapp.net.j'),
            ('0', '77@lid', 'Contact (LID)', 'ref:77@lid.j'),
            ('0', 'me', 'Own', 'ref:me.j'),
            ('0', 'nosuffix', '', 'ref:nosuffix.j')])
        self.assertEqual({r[4:] for r in rows}, {('com.whatsapp', 'WhatsApp')})


@unittest.skipUnless(lexis.cipher, NO_CIPHER)
class TestBackups(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        root = self.root = pathlib.Path(self.tmp.name)
        app = root / 'data/data/com.whatsapp'
        biz = root / 'data/data/com.whatsapp.w4b'
        sd = root / 'storage/emulated/0/Android/media'
        key, root_key, biz_key = b'K' * 32, b'R' * 32, b'B' * 32
        files = [
            write(app / 'files/key', b'\xac\xed' + b'x' * 124 + key),
            write(app / 'files/encrypted_backup.key', b'\xac\xed\x00\x05ur' + b'x' * 20 + root_key),
            write(biz / 'files/key', b'\xac\xed' + b'y' * 124 + biz_key),
            write(app / 'shared_prefs/com.whatsapp_preferences_light.xml',
                  b'<map><string name="cc">39</string><string name="ph">3330000000</string></map>'),
        ]
        msgstore(app / 'databases/msgstore.db', ['A', 'B', 'S1'])
        msgstore(biz / 'databases/msgstore.db', ['E'])
        files += [app / 'databases/msgstore.db', biz / 'databases/msgstore.db']
        newer = msgstore(root / 'tmp/newer.db', ['A', 'B', 'C', 'S1', 'S2'])
        older = msgstore(root / 'tmp/older.db', ['A', 'C', 'D'])
        bizdb = msgstore(root / 'tmp/biz.db', ['E', 'F'])
        dbs = sd / 'com.whatsapp/WhatsApp/Databases'
        files += [write(dbs / 'msgstore.db.crypt15', crypt15(root_key, newer)),
                  write(dbs / 'msgstore-2026-10-01.1.db.crypt14', crypt14(key, older)),
                  write(dbs / 'msgstore-2026-09-01.1.db.crypt14', crypt14(b'X' * 32, older)),
                  write(sd / 'com.whatsapp.w4b/WhatsApp Business/Databases/msgstore.db.crypt12', crypt12(biz_key, bizdb))]
        # the same backup under a second storage view is read once
        files.append(write(root / 'sdcard/Android/media/com.whatsapp/WhatsApp/Databases/msgstore.db.crypt15',
                           crypt15(root_key, newer)))
        self.context = Context(root, files)
        lexis._PREPARED.clear()  # pylint: disable=protected-access

    def tearDown(self):
        self.tmp.cleanup()

    def run_artifact(self, name):
        with patch.object(lexis, 'logfunc'), patch.object(lexis.wa, 'logfunc'):
            return getattr(lexis, name).__wrapped__(self.context)

    def test_inventory(self):
        headers, rows, source = self.run_artifact('get_whatsapp_backups')
        table = {r[1].rsplit('/', 1)[-1]: dict(zip([h if isinstance(h, str) else h[0] for h in headers], r))
                 for r in rows}
        self.assertEqual(len(rows), 4, rows)
        newer = table['msgstore.db.crypt15']
        self.assertEqual((newer['Decrypted'], newer['GCM Tag Verified'], newer['Messages'],
                          newer['Messages Not In Active Database'], newer['Merged Into WhatsApp Messages']),
                         ('Yes', 'Yes', 5, 2, 2))
        self.assertTrue(newer['Key File'].endswith('encrypted_backup.key'))
        self.assertEqual(newer['Account ID'], '+393330000000')
        older = table['msgstore-2026-10-01.1.db.crypt14']
        self.assertEqual((older['Decrypted'], older['GCM Tag Verified'], older['Messages Not In Active Database'],
                          older['Merged Into WhatsApp Messages']), ('Yes', 'Yes', 2, 1))
        self.assertEqual(table['msgstore-2026-09-01.1.db.crypt14']['Decrypted'], 'No')
        self.assertIn('64-digit', table['msgstore-2026-09-01.1.db.crypt14']['Note'])
        biz = table['msgstore.db.crypt12']
        self.assertEqual((biz['App'], biz['Decrypted'], biz['Merged Into WhatsApp Messages']),
                         ('WhatsApp Business', 'Yes', 1))
        self.assertEqual(newer['Backup'], 'WhatsApp (com.whatsapp) · +393330000000 · msgstore.db.crypt15 · last message 1970-01-01 02:13:20 UTC')
        self.assertEqual(table['msgstore-2026-09-01.1.db.crypt14']['Backup'],
                         'WhatsApp (com.whatsapp) · +393330000000 · msgstore-2026-09-01.1.db.crypt14 · not decrypted')
        copy = self.root / 'report' / newer['Decrypted Copy']
        self.assertTrue(copy.read_bytes().startswith(b'SQLite format 3\x00'))
        self.assertNotIn(str(self.root / 'report'), source)

    def test_messages_merged_once_and_marked(self):
        headers, rows, source = self.run_artifact('get_whatsapp_one_to_one_messages')
        self.assertEqual(headers[-7:], ('Account ID', 'App') + lexis.carving.RECOVERY)
        rows = by_name(headers, rows)
        got = sorted((r['Message'], r['App'], r['Recovered'].split('backup ')[-1]) for r in rows)
        self.assertEqual(got, [('A', 'WhatsApp', ''), ('B', 'WhatsApp', ''),
                               ('C', 'WhatsApp', 'msgstore.db.crypt15'),
                               ('D', 'WhatsApp', 'msgstore-2026-10-01.1.db.crypt14'),
                               ('S1', 'WhatsApp', ''),
                               ('S2', 'WhatsApp', 'msgstore.db.crypt15')])
        self.assertIn('msgstore.db.crypt15', source)
        # WhatsApp Business is a separate app: its messages are in the Business artifact only
        b_headers, b_rows, _ = self.run_artifact('get_whatsapp_business_one_to_one_messages')
        self.assertEqual(sorted((r['Message'], r['App'], r['Recovered'].split('backup ')[-1])
                                for r in by_name(b_headers, b_rows)),
                         [('E', 'WhatsApp Business', ''), ('F', 'WhatsApp Business', 'msgstore.db.crypt12')])
        marks = {r['Message']: (r['Record Status'], r['Recovered Via'], r['Chat In Active Database']) for r in rows}
        self.assertEqual(marks['A'], ('', '', ''))
        self.assertEqual(marks['C'], ('Deleted', 'backup', 'Yes'))
        self.assertTrue(next(r for r in rows if r['Message'] == 'C')['Recovered'].startswith(
            'Deleted: not in the active database; recovered from backup'))

    def test_deleted_messages_carved_once(self):
        db = sqlite3.connect(self.root / 'data/data/com.whatsapp/databases/msgstore.db')
        db.execute('PRAGMA secure_delete = 0')
        db.execute('DROP TRIGGER message_bd')
        for n, text in ((10, 'C'), (11, 'G')):
            key_id, from_me, timestamp = MESSAGES[text]
            db.execute('INSERT INTO message VALUES (?, 1, ?, ?, ?, 0, 0, ?, NULL)', (n, from_me, key_id, timestamp, text))
        db.commit()
        db.execute('DELETE FROM message WHERE _id IN (10, 11)')
        db.commit()
        db.close()
        with patch.object(lexis.carving, 'logfunc'):
            headers, rows, _ = self.run_artifact('get_whatsapp_one_to_one_messages')
        message = headers.index('Message')
        texts = [r[message] for r in rows]
        self.assertEqual(texts.count('C'), 1)                           # a backup already gave it
        carved = [r for r in by_name(headers, rows) if r['Message'] == 'G']
        self.assertEqual(len(carved), 1)
        self.assertIn('carved from msgstore.db', carved[0]['Recovered'])
        self.assertEqual((carved[0]['Record Status'], carved[0]['Recovered Via']), ('Deleted', 'carving'))

    def test_backup_messages(self):
        headers, rows, _ = self.run_artifact('get_whatsapp_backup_one_to_one_messages')
        rows = by_name(headers, rows)
        self.assertEqual({r['Backup'] for r in rows}, {   # app and package, account (none known for Business), file, date
            'WhatsApp (com.whatsapp) · +393330000000 · msgstore.db.crypt15 · last message 1970-01-01 02:13:20 UTC',
            'WhatsApp (com.whatsapp) · +393330000000 · msgstore-2026-10-01.1.db.crypt14 · last message 1970-01-01 01:06:40 UTC',
            'WhatsApp Business (com.whatsapp.w4b) · msgstore.db.crypt12 · last message 1970-01-01 01:40:00 UTC'})
        got = sorted((r['Backup'].split(' · ')[-2], r['Message'], r['In Active Database']) for r in rows)
        self.assertEqual(got, [('msgstore-2026-10-01.1.db.crypt14', 'A', 'Yes'),
                               ('msgstore-2026-10-01.1.db.crypt14', 'C', 'No'),
                               ('msgstore-2026-10-01.1.db.crypt14', 'D', 'No'),
                               ('msgstore.db.crypt12', 'E', 'Yes'), ('msgstore.db.crypt12', 'F', 'No'),
                               ('msgstore.db.crypt15', 'A', 'Yes'), ('msgstore.db.crypt15', 'B', 'Yes'),
                               ('msgstore.db.crypt15', 'C', 'No'), ('msgstore.db.crypt15', 'S1', 'Yes'),
                               ('msgstore.db.crypt15', 'S2', 'No')])

    def damaged(self, packed):
        """The row of a crypt14 backup, the key known, whose compressed stream is packed."""
        key, iv = b'K' * 32, b'\x14' * 16
        proto = field(2, b'\x08\x01' + field(3, b'S' * 32) + field(4, b'G' * 16) + field(6, iv))
        body, tag = AES.new(key, AES.MODE_GCM, nonce=iv).encrypt_and_digest(packed)
        self.context.files.append(str(write(
            self.root / 'storage/emulated/0/Android/media/com.whatsapp/WhatsApp/Databases/msgstore-2026-08-01.1.db.crypt14',
            bytes([len(proto), 1]) + proto + body + tag + b'M' * 16)))
        headers, rows, _ = self.run_artifact('get_whatsapp_backups')
        table = by_name(headers, rows)
        self.assertEqual(sum(r['Decrypted'] == 'Yes' for r in table), 3)   # the other backups are still read
        self.run_artifact('get_whatsapp_backup_one_to_one_messages')        # and their messages
        return next(r for r in table if 'msgstore-2026-08-01' in str(r))

    def test_damaged_stream_noted_and_no_partial_database(self):
        db = msgstore(self.root / 'tmp/damaged.db', ['A', 'C'])
        deflate = zlib.compressobj()
        packed = deflate.compress(db[:100]) + deflate.flush(zlib.Z_FULL_FLUSH) + b'\x07' + b'\x00' * 64  # bad block type
        row = self.damaged(packed)
        self.assertEqual(row['Decrypted'], 'No')
        self.assertIn('damaged', row['Note'])
        self.assertFalse(list((self.root / 'report').rglob('msgstore-2026-08-01*')))

    def test_garbled_database_noted(self):
        packed = bytearray(zlib.compress(msgstore(self.root / 'tmp/damaged.db', ['A', 'C'])))
        packed[len(packed) // 2:] = b'\xff' * (len(packed) - len(packed) // 2)   # inflates, but to no database
        self.assertIn('not a readable database', self.damaged(bytes(packed))['Note'])

    def test_report_write_failure_not_blamed_on_the_backup(self):
        real = lexis.cipher.decrypt

        def disk_full(path, *args):
            if 'msgstore-2026-08-01' in path:
                raise OSError(28, 'No space left on device')
            return real(path, *args)

        with patch.object(lexis.cipher, 'decrypt', disk_full):
            row = self.damaged(zlib.compress(msgstore(self.root / 'tmp/damaged.db', ['A', 'C'])))
        self.assertIn('could not be written to the report folder', row['Note'])
        self.assertNotIn('damaged', row['Note'])

    def test_evidence_read_failure_not_blamed_on_the_report(self):
        real = lexis.cipher.decrypt

        def bad_sector(path, *args):
            if 'msgstore-2026-08-01' in path:
                raise OSError(5, 'Input/output error', path)
            return real(path, *args)

        with patch.object(lexis.cipher, 'decrypt', bad_sector):
            row = self.damaged(zlib.compress(msgstore(self.root / 'tmp/damaged.db', ['A', 'C'])))
        self.assertIn('the backup could not be read', row['Note'])
        self.assertNotIn('report folder', row['Note'])

    def test_other_artifacts_per_app(self):
        headers, rows, _ = self.run_artifact('get_whatsapp_call_logs')
        self.assertEqual(headers[-2:], ('Account ID', 'App'))
        self.assertEqual(rows, [])
        headers, rows, _ = self.run_artifact('get_whatsapp_backup_call_logs')   # the test schema has no call_log
        self.assertEqual((headers[-1], rows), ('Backup', []))


@unittest.skipUnless(lexis.cipher, NO_CIPHER)
class TestRecoveryColumns(unittest.TestCase):
    """One app, one crypt12 backup: Not compared, channel messages, chat gone, legacy backups."""

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        self.root = pathlib.Path(self.tmp.name)
        self.app = self.root / 'data/data/com.whatsapp'
        self.key = b'K' * 32
        lexis._PREPARED.clear()  # pylint: disable=protected-access
        lexis._RESULTS.clear()  # pylint: disable=protected-access

    def tearDown(self):
        self.tmp.cleanup()

    def context(self, active, backup):
        """active: the active msgstore.db's bytes; backup: the plaintext of msgstore.db.crypt12."""
        files = [write(self.app / 'files/key', b'\xac\xed' + b'x' * 124 + self.key),
                 write(self.app / 'databases/msgstore.db', active),
                 write(self.root / 'sdcard/Android/media/com.whatsapp/WhatsApp/Databases/msgstore.db.crypt12',
                       crypt12(self.key, backup))]
        return Context(self.root, files)

    def run_artifact(self, name, context):
        with patch.object(lexis, 'logfunc'), patch.object(lexis.wa, 'logfunc'), patch.object(lexis.carving, 'logfunc'):
            headers, rows, _ = getattr(lexis, name).__wrapped__(context)
        return by_name(headers, rows)

    def test_not_compared_when_the_active_msgstore_cannot_be_read(self):
        backup = msgstore(self.root / 'tmp/backup.db', ['A', 'C', 'X'])
        context = self.context(b'not a database' * 100, backup)
        rows = self.run_artifact('get_whatsapp_one_to_one_messages', context)
        self.assertEqual(sorted(r['Message'] for r in rows), ['A', 'C', 'X'])
        for row in rows:
            self.assertEqual((row['Record Status'], row['Recovered Via'], row['Chat In Active Database']),
                             ('Not compared', 'backup', 'Not compared'))
            self.assertTrue(row['Recovered'].startswith('Not compared: the active msgstore.db could not be read; '
                                                        'recovered from backup msgstore.db.crypt12'), row['Recovered'])
            self.assertNotIn('Deleted', row['Recovered'])
        listing = self.run_artifact('get_whatsapp_backup_one_to_one_messages', context)
        self.assertEqual({(r['In Active Database'], r['Chat In Active Database']) for r in listing},
                         {('Not compared', 'Not compared')})
        inventory = self.run_artifact('get_whatsapp_backups', context)
        self.assertEqual((inventory[0]['Messages'], inventory[0]['Messages Not In Active Database']),
                         (3, 'Not compared'))

    def test_readable_empty_active_msgstore_is_compared(self):
        context = self.context(msgstore(self.root / 'tmp/active.db', []), msgstore(self.root / 'tmp/backup.db', ['A']))
        rows = self.run_artifact('get_whatsapp_one_to_one_messages', context)
        self.assertEqual([(r['Message'], r['Record Status'], r['Chat In Active Database']) for r in rows],
                         [('A', 'Deleted', 'Yes')])   # chat 1 is still in the active database

    def test_chat_gone_only_after_the_jid_lookup(self):
        context = self.context(msgstore(self.root / 'tmp/active.db', ['A']),
                               msgstore(self.root / 'tmp/backup.db', ['A', 'C', 'X']))
        rows = self.run_artifact('get_whatsapp_one_to_one_messages', context)
        self.assertEqual({r['Message']: r['Chat In Active Database'] for r in rows}, {'A': '', 'C': 'Yes', 'X': 'No'})
        listing = self.run_artifact('get_whatsapp_backup_one_to_one_messages', context)
        self.assertEqual({r['Message']: (r['In Active Database'], r['Chat In Active Database']) for r in listing},
                         {'A': ('Yes', 'Yes'), 'C': ('No', 'Yes'), 'X': ('No', 'No')})

    def test_channel_messages_merged_and_listed(self):
        context = self.context(msgstore(self.root / 'tmp/active.db', ['A']),
                               msgstore(self.root / 'tmp/backup.db', ['A', 'N']))
        listing = self.run_artifact('get_whatsapp_backup_channel_messages', context)
        self.assertEqual([(r['Message'], r['Channel JID'], r['In Active Database'], r['Chat In Active Database'])
                          for r in listing], [('N', CHANNEL, 'No', 'No')])
        self.assertEqual(lexis.__artifacts_v2__['get_whatsapp_backup_channel_messages']['name'],
                         'WhatsApp Backups - Channel Messages')
        merged = self.run_artifact('get_whatsapp_channel_messages', context)
        self.assertEqual([(r['Message'], r['Record Status'], r['Recovered Via']) for r in merged],
                         [('N', 'Deleted', 'backup')])

    def test_legacy_backup_listed(self):
        context = self.context(msgstore(self.root / 'tmp/active.db', ['A']),
                               legacy_msgstore(self.root / 'tmp/legacy.db', ['A', 'C', 'X']))
        inventory = self.run_artifact('get_whatsapp_backups', context)
        self.assertEqual((inventory[0]['Decrypted'], inventory[0]['Messages'],
                          inventory[0]['Messages Not In Active Database']), ('Yes', 3, 2))
        listing = self.run_artifact('get_whatsapp_backup_messages', context)
        self.assertEqual(sorted((r['Message'], r['In Active Database'], r['Chat In Active Database']) for r in listing),
                         [('A', 'Yes', 'Yes'), ('C', 'No', 'Yes'), ('X', 'No', 'No')])
        merged = self.run_artifact('get_whatsapp_messages', context)
        self.assertEqual(sorted((r['Message'], r['Record Status']) for r in merged), [('C', 'Deleted'), ('X', 'Deleted')])


class TestCarvingIdentity(unittest.TestCase):
    """The active msgstore.db in write-ahead-log mode: the older page versions keep the row ids."""

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        root = pathlib.Path(self.tmp.name)
        path = root / 'data/data/com.whatsapp/databases/msgstore.db'
        msgstore(path, ['A', 'B', 'X'])
        db = sqlite3.connect(path)
        db.execute('PRAGMA journal_mode = WAL')
        db.execute('PRAGMA wal_autocheckpoint = 0')
        db.execute('PRAGMA secure_delete = 0')
        db.execute('DROP TRIGGER message_bd')
        db.commit()
        db.execute("UPDATE message SET text_data = 'A edited' WHERE _id = 1")             # an edit: same key
        db.execute('DELETE FROM message WHERE _id = 2')                                   # B deleted ...
        key_id, from_me, timestamp = MESSAGES['Z']
        db.execute('INSERT INTO message VALUES (2, 1, ?, ?, ?, 0, 0, ?, NULL)',            # ... its row id reused
                   (from_me, key_id, timestamp, 'Z ' * 40))
        db.execute('DELETE FROM message WHERE _id = 3')                                   # X and its chat deleted
        db.execute('DELETE FROM chat WHERE _id = 3')
        db.commit()
        reader = sqlite3.connect(f'file:{path}?mode=ro', uri=True)
        reader.execute('SELECT count(*) FROM message').fetchone()  # keeps the log on disk past close()
        self.addCleanup(reader.close)
        db.close()
        self.context = Context(root, [path, pathlib.Path(str(path) + '-wal')])
        lexis._PREPARED.clear()  # pylint: disable=protected-access
        lexis._RESULTS.clear()  # pylint: disable=protected-access

    def tearDown(self):
        self.tmp.cleanup()

    def run_artifact(self, name):
        with patch.object(lexis, 'logfunc'), patch.object(lexis.wa, 'logfunc'), patch.object(lexis.carving, 'logfunc'):
            headers, rows, _ = getattr(lexis, name).__wrapped__(self.context)
        return by_name(headers, rows)

    def test_reused_row_id_is_deleted_and_edit_is_history(self):
        rows = self.run_artifact('get_whatsapp_one_to_one_messages')
        by_text = {r['Message']: r for r in rows}
        self.assertEqual(sorted(by_text), ['A edited', 'B', 'X', 'Z ' * 40])
        self.assertEqual(len(rows), 4)                                  # the older text of A is no row
        self.assertRegex(by_text['A edited']['Edit History'], r'^Earlier Message \(.*, reliability [^)]*\): A$')
        self.assertEqual(by_text['A edited']['Record Status'], '')
        reused = by_text['B']
        self.assertEqual((reused['Record Status'], reused['Recovered Via']), ('Deleted', 'carving'))
        self.assertIn(lexis.carving.TIERS['reused'], reused['Recovered'])
        gone = by_text['X']
        self.assertEqual((gone['Record Status'], gone['Chat In Active Database']), ('Deleted', 'No'))
        self.assertEqual(by_text['Z ' * 40]['Record Status'], '')

    @unittest.skipUnless(lexis.cipher, NO_CIPHER)
    def test_edit_history_kept_when_a_backup_adds_rows(self):
        root = pathlib.Path(self.tmp.name)
        key = b'K' * 32
        self.context.files += [str(write(root / 'data/data/com.whatsapp/files/key', b'\xac\xed' + b'x' * 124 + key)),
                               str(write(root / 'sdcard/Android/media/com.whatsapp/WhatsApp/Databases/msgstore.db.crypt12',
                                         crypt12(key, msgstore(root / 'tmp/backup.db', ['C']))))]
        by_text = {r['Message']: r for r in self.run_artifact('get_whatsapp_one_to_one_messages')}
        self.assertEqual(by_text['C']['Recovered Via'], 'backup')
        self.assertRegex(by_text['A edited']['Edit History'], r'^Earlier Message \(.*, reliability [^)]*\): A$')

    def test_recovered_chats(self):
        rows = self.run_artifact('get_whatsapp_recovered_chats')
        self.assertEqual([(r['Chat Key'], r['Messages Recovered With It'], r['App']) for r in rows], [(3, 1, 'WhatsApp')])
        self.assertEqual(lexis.__artifacts_v2__['get_whatsapp_recovered_chats']['name'], 'WhatsApp - Recovered Chats')
        self.assertEqual(self.run_artifact('get_whatsapp_unattributed_carved_records'), [])
        # one artifact that did not count blanks the total instead of giving a partial sum
        group = next(v for k, v in lexis._RESULTS.items() if k[0] == 'get_whatsapp_group_messages')  # pylint: disable=protected-access
        group.chats[0]['messages'] = None
        rows = self.run_artifact('get_whatsapp_recovered_chats')
        self.assertEqual([r['Messages Recovered With It'] for r in rows], [None])


class TestLegacyCarving(unittest.TestCase):
    """Legacy schema (messages, chat_list) in write-ahead-log mode: X and its chat_list row deleted."""

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        root = pathlib.Path(self.tmp.name)
        path = root / 'data/data/com.whatsapp/databases/msgstore.db'
        legacy_msgstore(path, ['A', 'X'])
        db = sqlite3.connect(path)
        db.execute('CREATE TABLE chat_list (_id INTEGER PRIMARY KEY, key_remote_jid TEXT)')
        db.executemany('INSERT INTO chat_list VALUES (?, ?)', ((1, PEER), (3, GONE)))
        db.commit()
        db.execute('PRAGMA journal_mode = WAL')
        db.execute('PRAGMA wal_autocheckpoint = 0')
        db.execute('PRAGMA secure_delete = 0')
        db.execute('DELETE FROM messages WHERE _id = 2')
        db.execute('DELETE FROM chat_list WHERE _id = 3')
        db.commit()
        reader = sqlite3.connect(f'file:{path}?mode=ro', uri=True)
        reader.execute('SELECT count(*) FROM messages').fetchone()  # keeps the log on disk past close()
        self.addCleanup(reader.close)
        db.close()
        self.context = Context(root, [path, pathlib.Path(str(path) + '-wal')])
        lexis._PREPARED.clear()  # pylint: disable=protected-access
        lexis._RESULTS.clear()  # pylint: disable=protected-access

    def tearDown(self):
        self.tmp.cleanup()

    def test_carved_chat_looked_up_in_chat_list(self):
        with patch.object(lexis, 'logfunc'), patch.object(lexis.wa, 'logfunc'), patch.object(lexis.carving, 'logfunc'):
            headers, rows, _ = getattr(lexis, 'get_whatsapp_messages').__wrapped__(self.context)
        got = {r['Message']: (r['Record Status'], r['Recovered Via'], r['Chat In Active Database'])
               for r in by_name(headers, rows)}
        self.assertEqual(got, {'A': ('', '', ''), 'X': ('Deleted', 'carving', 'No')})


class TestUnattributed(unittest.TestCase):
    def test_freed_page_fitting_two_tables(self):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp:
            root = pathlib.Path(tmp)
            path = root / 'data/data/com.whatsapp/databases/msgstore.db'
            msgstore(path, ['A'])
            db = sqlite3.connect(path)
            db.execute('PRAGMA secure_delete = 0')
            for name in ('twin_a', 'twin_b', 'twin_c'):
                db.execute(f'CREATE TABLE {name} (p TEXT, q TEXT, r TEXT, s BLOB)')
            db.executemany('INSERT INTO twin_c VALUES (?, ?, ?, ?)',
                           ((f'p{n}', f'q{n}', f'r{n}', b'\x01' * 8) for n in range(300)))
            db.commit()
            db.execute('DROP TABLE twin_c')
            db.commit()
            db.close()
            with patch.object(lexis, 'logfunc'), patch.object(lexis.carving, 'logfunc'):
                headers, rows, source = lexis.get_whatsapp_unattributed_carved_records.__wrapped__(Context(root, [path]))
            rows = by_name(headers, rows)
            self.assertTrue(rows)
            self.assertEqual({(r['Database'], r['Table Candidates'], r['App']) for r in rows},
                             {('data/data/com.whatsapp/databases/msgstore.db', 'twin_a, twin_b', 'WhatsApp')})
            self.assertEqual(source, str(path))


class TestArtifacts(unittest.TestCase):
    def test_every_standard_key_replaced(self):
        keys = (set(lexis.wa.__artifacts_v2__) | set(lexis.wax.__artifacts_v2__)) - {'get_whatsapp_user_profile'}
        self.assertTrue(keys <= set(lexis.__artifacts_v2__))
        for key in keys:
            self.assertTrue(hasattr(getattr(lexis, key), '__wrapped__'), key)
            self.assertEqual(getattr(lexis, key).__name__, key)
        self.assertTrue(any('com.whatsapp.w4b' in p for p in lexis.__artifacts_v2__['get_whatsapp_contacts']['paths']))

    def test_loader(self):
        from scripts import plugin_loader  # pylint: disable=import-outside-toplevel
        with patch('builtins.print'):
            loader = plugin_loader.PluginLoader([plugin_loader.PLUGINPATH])
        specs = {spec.name: spec for spec in loader.plugins}
        for key in lexis.__artifacts_v2__:
            self.assertEqual(specs[key].module_name, 'LEXIS_WhatsApp', key)
        self.assertIn('get_whatsapp_user_profile', lexis.__artifacts_v2__)  # run from the LEXIS version (patches/)

    def test_user_profile_package_after_the_public_columns(self):
        """patches/WhatsApp.diff applies, and the User Profile ends with Package. Invented values in the real
        startup_prefs.xml layout."""
        self.assertTrue(lexis.wa.lexis_applied)
        with tempfile.TemporaryDirectory() as folder:
            root = pathlib.Path(folder)
            prefs = write(root / 'data/data/com.whatsapp/shared_prefs/startup_prefs.xml',
                          b'<map><string name="version">2.25.1.1</string></map>')
            with patch.object(lexis, 'logfunc'):
                headers, rows, _ = lexis.get_whatsapp_user_profile.__wrapped__(Context(root, [prefs]))
        self.assertEqual(headers[-2:], ('Source Files', 'Package'))
        self.assertEqual(rows[0][-1], 'com.whatsapp')
        self.assertTrue(any('com.whatsapp.w4b' in p for p in lexis.__artifacts_v2__['get_whatsapp_user_profile']['paths']))


class TestGroupSenders(unittest.TestCase):
    """A group call with no message names its caller, and a group message with no sender names nobody. Real
    call_log / message_call_log / jid / chat column names, two invented rows each."""
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.path = pathlib.Path(self.tmp.name) / 'data/data/com.whatsapp/databases/msgstore.db'
        self.path.parent.mkdir(parents=True)
        db = sqlite3.connect(self.path)
        db.executescript(SCHEMA + '''
            CREATE TABLE call_log (_id INTEGER PRIMARY KEY, jid_row_id INTEGER, group_jid_row_id INTEGER,
                from_me INTEGER, timestamp INTEGER, video_call INTEGER, duration INTEGER, call_result INTEGER);
            CREATE TABLE message_call_log (message_row_id INTEGER, call_log_row_id INTEGER);
            INSERT INTO jid VALUES (1, '111@s.whatsapp.net'), (2, '100-200@g.us');
            INSERT INTO chat VALUES (1, 1, NULL), (2, 2, 'Group subject');
            INSERT INTO call_log VALUES (1, 1, 2, 0, 1000000, 0, 30, 5), (2, 1, NULL, 0, 2000000, 0, 10, 5);
            INSERT INTO message VALUES (1, 2, 0, 'K1', 3000000, 0, 0, 'g', NULL),
                                       (2, 1, 0, 'K2', 4000000, 0, 0, 'o', NULL);''')
        db.commit()
        db.close()

    def tearDown(self):
        self.tmp.cleanup()

    def test_group_call_sender_is_the_caller(self):
        headers = ('Message Timestamp', 'Message Direction', 'Sending Party JID', 'Group JID', 'Conversation Name',
                   'Message Type', 'Content')
        rows = lexis._call_rows('get_whatsapp_group_messages', headers, [str(self.path)])  # pylint: disable=protected-access
        self.assertEqual([(r[2], r[3]) for r in rows], [('111@s.whatsapp.net', '100-200@g.us')])

    def test_message_without_sender_not_given_to_the_group(self):
        db = sqlite3.connect(self.path)
        try:
            rows = [lexis._party(r) for r in db.execute(  # pylint: disable=protected-access
                lexis._message_rows('m._id FROM message m') + ' ORDER BY m._id')]  # pylint: disable=protected-access
        finally:
            db.close()
        self.assertEqual([(r[2], r[3]) for r in rows], [('Group subject', None), ('111@s.whatsapp.net', '111@s.whatsapp.net')])


if __name__ == '__main__':
    unittest.main()
