"""LEXIS_Session (sessionMessages extension): the public Session - Messages rows with Source File, the database's path
in the extraction, after the public columns; the patch applies to the live public file, and when it does not the public
module runs. The database is built with the sms, mms, part, thread, groups, community and contact tables of the
Session-Android schema (format only) and invented values; decryption is replaced by a stand-in returning the plaintext
file (sqlcipher_decrypt and the public test cover the keys and settings)."""
import json
import pathlib
import sqlite3
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_Session as lexis  # pylint: disable=wrong-import-position
from scripts.lexis_artifacts import lexis_common  # pylint: disable=wrong-import-position

ME_IN, ME_OUT = 0xA00014, 0xA00017      # received / sent as stored (SECURE | PUSH | base type)
ALICE, BOB = '05' + 'a' * 64, '05' + 'b' * 64
GROUP = '__textsecure_group__!' + '00' * 16
COMMUNITY = '__loki_public_chat_group__!' + 'ab' * 8
SCHEMA = '''
CREATE TABLE thread (_id INTEGER PRIMARY KEY, recipient_ids TEXT);
CREATE TABLE sms (_id INTEGER PRIMARY KEY, thread_id INTEGER, address TEXT, date INTEGER, date_sent INTEGER,
    read INTEGER, type INTEGER, body TEXT, expires_in INTEGER);
CREATE TABLE mms (_id INTEGER PRIMARY KEY, thread_id INTEGER, date INTEGER, date_received INTEGER, msg_box INTEGER,
    read INTEGER, body TEXT, address TEXT, expires_in INTEGER, quote_id INTEGER, quote_author TEXT, quote_body TEXT);
CREATE TABLE part (_id INTEGER PRIMARY KEY, mid INTEGER, ct TEXT);
CREATE TABLE groups (_id INTEGER PRIMARY KEY, group_id TEXT, title TEXT);
CREATE TABLE loki_public_chat_database (thread_id INTEGER PRIMARY KEY, public_chat TEXT);
CREATE TABLE recipient_settings (address TEXT PRIMARY KEY, name TEXT);
'''


def build(root, prefix='data/data', name='session.db'):
    path = pathlib.Path(root) / prefix / 'network.loki.messenger/databases' / name
    path.parent.mkdir(parents=True)
    db = sqlite3.connect(path)
    db.executescript(SCHEMA)
    db.execute('INSERT INTO recipient_settings VALUES (?, ?)', (ALICE, 'Alice'))
    db.executemany('INSERT INTO thread VALUES (?, ?)', [(1, ALICE), (2, GROUP), (3, COMMUNITY)])
    db.execute('INSERT INTO groups VALUES (1, ?, ?)', (GROUP, 'Family'))
    db.execute('INSERT INTO loki_public_chat_database VALUES (3, ?)',
               ('{"room": "lobby", "server": "https://example.org", "displayName": "Lobby"}',))
    db.executemany('INSERT INTO sms VALUES (?, ?, ?, ?, ?, 1, ?, ?, ?)', [
        (1, 1, ALICE, 1700000002000, 1700000001000, ME_IN, 'hi', 0),
        (2, 1, ALICE, 1700000003000, 1700000003000, ME_OUT, 'hello back', 60000),
        (3, 1, ALICE, 1700000004000, 1700000004000, 0xA00000 | 19, None, 0),     # deleted incoming
        (4, 2, GROUP, 1700000005000, 1700000005000, 0x80000 | 23, None, 0),      # group update, sent
        (5, 3, BOB, 1700000006000, 1700000006000, ME_IN, 'community post', 0)])
    db.execute('INSERT INTO mms VALUES (1, 2, 1700000007000, 1700000007500, ?, 1, ?, ?, 0, 1000, ?, ?)',
               (ME_IN, 'photo', ALICE, ALICE, 'hi'))
    db.executemany('INSERT INTO part VALUES (?, 1, ?)', [(1, 'image/jpeg'), (2, 'image/jpeg')])
    db.commit()
    db.close()
    return path


class Context:
    def __init__(self, root, files):
        self.root, self.files = root, [str(f) for f in files]

    def get_files_found(self):
        return self.files

    def get_relative_path(self, path):
        return pathlib.Path(path).relative_to(self.root).as_posix()

    def get_report_folder(self):
        return str(self.root / 'report')


class TestLexisSession(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        self.root = pathlib.Path(self.tmp.name)
        self.secrets = self.root / 'extra/Secrets/secrets.json'
        self.secrets.parent.mkdir(parents=True)
        self.secrets.write_text(json.dumps([{'app': 'network.loki.messenger',
                                             'script_output': [{'payload': {'sqlite db key': 'ab' * 32}}]}]),
                                encoding='utf-8')

    def tearDown(self):
        self.tmp.cleanup()

    def run_on(self, *databases):
        with patch.object(lexis.base, '_decrypted', side_effect=lambda _c, path, _k: path), \
                patch.object(lexis.base, 'logfunc'):
            headers, rows, _ = lexis.get_sessionMessages.__wrapped__(  # pylint: disable=no-member
                Context(self.root, [*databases, self.secrets]))
        names = [h if isinstance(h, str) else h[0] for h in headers]
        return names, [dict(zip(names, r)) for r in rows]

    def test_source_file_after_the_public_columns(self):
        names, rows = self.run_on(build(self.root))
        self.assertEqual(names[-3:], ['Table', 'Database', 'Source File'])
        self.assertEqual(len(rows), 6)
        by_id = {(r['Table'], r['Message ID']): r for r in rows}
        hi = by_id[('sms', 1)]
        self.assertEqual((hi['Chat'], hi['Sender'], hi['Sender ID'], hi['Direction'], hi['Message']),
                         ('Alice', 'Alice', ALICE, 'Incoming', 'hi'))
        self.assertEqual(by_id[('sms', 2)]['Expires In (seconds)'], 60)
        self.assertEqual(by_id[('sms', 3)]['Deleted'], 'Yes')
        self.assertEqual((by_id[('sms', 4)]['Chat'], by_id[('sms', 4)]['Event']), ('Family', 'Group update'))
        self.assertEqual((by_id[('sms', 5)]['Chat'], by_id[('sms', 5)]['Sender']), ('Lobby', BOB))
        photo = by_id[('mms', 1)]
        self.assertEqual((photo['Chat'], photo['Attachments'], photo['Quote']), ('Family', 2, 'Alice: hi'))
        self.assertEqual({r['Source File'] for r in rows}, {'data/data/network.loki.messenger/databases/session.db'})

    def test_each_database_names_its_own_path(self):
        _, rows = self.run_on(build(self.root), build(self.root, 'data/user/10', 'signal_v4.db'))
        self.assertEqual({(r['Android User'], r['Database'], r['Source File']) for r in rows}, {
            ('0', 'session.db', 'data/data/network.loki.messenger/databases/session.db'),
            ('10', 'signal_v4.db', 'data/user/10/network.loki.messenger/databases/signal_v4.db')})

    def test_the_patch_applies_and_a_failing_one_falls_back_to_the_public_module(self):
        self.assertTrue(lexis.base.lexis_applied)
        self.assertEqual(list(lexis.__artifacts_v2__), ['get_sessionMessages'])
        namespace = {'__name__': 'probe'}
        with patch.object(lexis_common, 'apply_patch', side_effect=ValueError('changed')), \
                patch.object(lexis_common, 'notice') as notice:
            module = lexis_common.extend(namespace, 'sessionMessages')
        self.assertFalse(getattr(module, 'lexis_applied', False))
        self.assertEqual(namespace['__artifacts_v2__'], {})
        self.assertIn('not applied', str(notice.call_args))


if __name__ == '__main__':
    unittest.main()
