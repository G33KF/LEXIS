"""LEXIS_WeChat (iOS): deleted messages are appended to WeChat - Messages with Record Status Deleted,
earlier versions (same CreateTime and non-zero MesSvrID as the live row) become its Edit History,
and WeChat - Recovered Messages carries Record Status, Recovered Via and the freelist records whose
chat is unknown. Synthetic databases only."""
import contextlib
import hashlib
import importlib.util
import os
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))

_spec = importlib.util.spec_from_file_location('test_lexis_wechat_ios', ROOT / 'scripts' / 'lexis_artifacts' / 'LEXIS_WeChat.py')
wechat = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(wechat)

ACCOUNT = 'a' * 32
FRIEND = 'wxid_friend'
GONE = 'wxid_gone'
SCHEMA = ('(TableVer INTEGER DEFAULT 1, MesLocalID INTEGER PRIMARY KEY AUTOINCREMENT, MesSvrID INTEGER DEFAULT 0, '
          'CreateTime INTEGER DEFAULT 0, Message TEXT, Status INTEGER DEFAULT 0, ImgStatus INTEGER DEFAULT 0, '
          'Type INTEGER DEFAULT 0, Des INTEGER DEFAULT 0)')
T = 1700000000


def chat(user):
    return 'Chat_' + hashlib.md5(user.encode()).hexdigest()


class Context:
    def __init__(self, files):
        self.files = files

    def get_files_found(self):
        return self.files

    @staticmethod
    def get_relative_path(path):
        return path


class WeChatRecovery(unittest.TestCase):
    def setUp(self):
        self.folder = tempfile.mkdtemp()
        db_dir = os.path.join(self.folder, 'Documents', ACCOUNT, 'DB')
        fts_dir = os.path.join(self.folder, 'Documents', ACCOUNT, 'fts')
        os.makedirs(db_dir)
        os.makedirs(fts_dir)
        self.mm = os.path.join(db_dir, 'MM.sqlite')
        self.freed = os.path.join(db_dir, 'message_1.sqlite')
        contact = os.path.join(db_dir, 'WCDB_Contact.sqlite')
        fts = os.path.join(fts_dir, 'fts_message.db')
        with contextlib.closing(sqlite3.connect(contact)) as db:
            db.execute('CREATE TABLE Friend (userName TEXT, dbContactRemark BLOB, type INTEGER)')
            db.execute('INSERT INTO Friend VALUES (?, ?, 0)', (FRIEND, b'\x0a\x05Alice'))
            db.commit()
        with contextlib.closing(sqlite3.connect(fts)) as db:
            db.execute('CREATE TABLE fts_username_id (usernameid INTEGER, UsrName TEXT)')
            db.execute('CREATE TABLE fts5_message_table_0_content (id INTEGER PRIMARY KEY, c0, c1, c2, c3, c4, c5)')
            db.executemany('INSERT INTO fts_username_id VALUES (?, ?)', [(1, FRIEND), (2, GONE)])
            db.executemany('INSERT INTO fts5_message_table_0_content (c0, c1, c2, c5) VALUES (?, ?, ?, ?)',
                           [('hello one', T + 1, 1, 1),        # live: not repeated
                            ('indexed only', T + 9, 9, 1),     # its row is gone, its chat table exists
                            ('chat gone', T + 20, 1, 2)])      # no Chat_ table for this contact
            db.commit()
        # MM.sqlite in WAL mode: the first commit's frames keep the rows before the edits and the delete.
        self.writer = sqlite3.connect(self.mm)
        self.writer.execute('PRAGMA journal_mode = WAL')
        self.writer.execute('PRAGMA wal_autocheckpoint = 0')
        self.writer.execute(f'CREATE TABLE "{chat(FRIEND)}" {SCHEMA}')
        self.writer.executemany(f'INSERT INTO "{chat(FRIEND)}" (MesLocalID, MesSvrID, CreateTime, Message, Type, Des) '
                                'VALUES (?, ?, ?, ?, 1, 0)',
                                [(1, 1001, T + 1, 'hello one'), (2, 0, T + 2, 'draft two'), (3, None, T + 3, 'null three'),
                                 (4, 1004, T + 4, 'to be deleted'), (5, 1005, T + 5, 'original five')])
        self.writer.commit()
        self.writer.execute(f'UPDATE "{chat(FRIEND)}" SET Message = \'edited five\' WHERE MesLocalID = 5')
        self.writer.execute(f'UPDATE "{chat(FRIEND)}" SET Message = \'draft two changed\' WHERE MesLocalID = 2')
        self.writer.execute(f'UPDATE "{chat(FRIEND)}" SET Message = \'null three changed\' WHERE MesLocalID = 3')
        self.writer.execute(f'DELETE FROM "{chat(FRIEND)}" WHERE MesLocalID = 4')
        self.writer.commit()
        # message_1.sqlite: a dropped Chat_ table leaves its pages on the freelist; every Chat_ table fits them.
        with contextlib.closing(sqlite3.connect(self.freed)) as db:
            db.execute('PRAGMA secure_delete = 0')
            for user in ('wxid_x', 'wxid_y', 'wxid_dropped'):
                db.execute(f'CREATE TABLE "{chat(user)}" {SCHEMA}')
            for user in ('wxid_x', 'wxid_y'):
                db.execute(f'INSERT INTO "{chat(user)}" (MesSvrID, CreateTime, Message, Type) VALUES (7, {T}, \'live\', 1)')
            db.executemany(f'INSERT INTO "{chat("wxid_dropped")}" (MesSvrID, CreateTime, Message, Type, Des) '
                           'VALUES (?, ?, ?, 1, 1)', [(5000 + i, T + 100 + i, f'dropped message {i} ' * 4) for i in range(300)])
            db.commit()
            db.execute(f'DROP TABLE "{chat("wxid_dropped")}"')
            db.commit()
        self.context = Context([self.mm, self.mm + '-wal', self.freed, contact, fts])

    def tearDown(self):
        self.writer.close()
        shutil.rmtree(self.folder, ignore_errors=True)

    def messages(self):
        headers, rows, _ = wechat.weChatMessages.__wrapped__(self.context)
        names = [h[0] if isinstance(h, tuple) else h for h in headers]
        return names, [dict(zip(names, r)) for r in rows]

    def recovered(self):
        headers, rows, _ = wechat.weChatRecoveredMessages.__wrapped__(self.context)
        names = [h[0] if isinstance(h, tuple) else h for h in headers]
        return names, [dict(zip(names, r)) for r in rows]

    def test_deleted_rows_appended(self):
        names, rows = self.messages()
        self.assertEqual(names[-5:], ['Recovered', 'Record Status', 'Recovered Via', 'Chat In Active Database',
                                      'Edit History'])
        deleted = [r for r in rows if r['Record Status'] == 'Deleted']
        self.assertEqual(sorted(r['Message'] for r in deleted), ['indexed only', 'to be deleted'])
        for row in deleted:
            self.assertEqual(row['Edit History'], '')
            self.assertEqual(row['Recovered Via'], 'carving')
            self.assertEqual(row['Chat In Active Database'], 'Yes')
            self.assertEqual(row['Chat Partner'], FRIEND)
            self.assertTrue(row['Recovered'].startswith('Deleted:'))
        carved = next(r for r in deleted if r['Message'] == 'to be deleted')
        self.assertIn(f'table {chat(FRIEND)}', carved['Recovered'])
        index = next(r for r in deleted if r['Message'] == 'indexed only')
        self.assertEqual(index['Message Source'], 'search index')
        live = [r for r in rows if r['Record Status'] == '']
        self.assertEqual(len(live), 6)  # four of the friend's chat, one in each live table of message_1.sqlite
        self.assertTrue(all(r['Recovered'] == '' and r['Recovered Via'] == '' for r in live))
        # freelist records (chat unknown) and the index entry of a chat with no table stay out
        self.assertFalse([r for r in rows if 'dropped message' in r['Message'] or r['Message'] == 'chat gone'])

    def test_edit_history_on_live_row(self):
        _, rows = self.messages()
        self.assertFalse([r for r in rows if r['Message'] == 'original five'])
        five = next(r for r in rows if r['Message'] == 'edited five')
        self.assertRegex(five['Edit History'], r'^Earlier Message \(WAL frame \d+ page \d+, reliability high\): original five$')
        self.assertEqual(five['Record Status'], '')

    def test_zero_or_null_server_id_never_an_earlier_version(self):
        _, rows = self.messages()
        for text in ('draft two changed', 'null three changed'):
            self.assertEqual(next(r for r in rows if r['Message'] == text)['Edit History'], '')
        _, rec = self.recovered()
        for text in ('draft two', 'null three'):
            row = next(r for r in rec if r['Message'] == text)
            self.assertNotEqual(row['Record Status'], 'Earlier version')
            self.assertNotEqual(row['Record Status'], 'Deleted')

    def test_recovered_messages_record_status(self):
        names, rows = self.recovered()
        self.assertIn('Record Status', names)
        self.assertIn('Recovered Via', names)
        status = {r['Message']: r['Record Status'] for r in rows if 'dropped message' not in r['Message']}
        self.assertEqual(status['original five'], 'Earlier version')
        self.assertEqual(status['to be deleted'], 'Deleted')
        self.assertEqual(status['indexed only'], 'Deleted')
        self.assertEqual(status['chat gone'], 'Deleted')
        earlier = next(r for r in rows if r['Message'] == 'original five')
        self.assertEqual(earlier['Recovered As'], 'earlier version of a live row')

    def test_freelist_record_chat_unknown(self):
        _, rows = self.recovered()
        freed = [r for r in rows if 'dropped message' in r['Message']]
        self.assertTrue(freed)
        for row in freed:
            self.assertEqual(row['Recovered As'], 'freelist page, chat unknown')
            self.assertEqual(row['Record Status'], 'Deleted')
            self.assertEqual(row['Recovered Via'], 'carving')
            self.assertEqual(row['Chat Partner'], '')

    def add_db(self, name, *statements, wal=False):
        """Another message database of the account; with wal the connection stays open so the log is kept."""
        path = os.path.join(os.path.dirname(self.mm), name)
        db = sqlite3.connect(path)
        db.execute('PRAGMA secure_delete = 0')
        if wal:
            db.execute('PRAGMA journal_mode = WAL')
            db.execute('PRAGMA wal_autocheckpoint = 0')
        for statement in statements:
            db.execute(statement)
            db.commit()
        if wal:
            self.addCleanup(db.close)
            self.context.files += [path, path + '-wal']
        else:
            db.close()
            self.context.files.append(path)

    def test_edited_then_deleted_is_one_deleted_row(self):
        table = chat(FRIEND)
        self.add_db('message_2.sqlite', f'CREATE TABLE "{table}" {SCHEMA}',
                    f'INSERT INTO "{table}" (MesLocalID, MesSvrID, CreateTime, Message, Type) VALUES (2, 2002, {T + 50}, \'first text\', 1)',
                    f'UPDATE "{table}" SET Message = \'second text\' WHERE MesLocalID = 2',
                    f'DELETE FROM "{table}" WHERE MesLocalID = 2',
                    # a Chat_ table no Friend row names: its deleted row states nothing about its chat
                    f'CREATE TABLE "{chat("wxid_unknown")}" {SCHEMA}',
                    f'INSERT INTO "{chat("wxid_unknown")}" (MesSvrID, CreateTime, Message, Type) VALUES (3003, {T + 70}, \'nobody knows\', 1)',
                    f'DELETE FROM "{chat("wxid_unknown")}"', wal=True)
        _, rows = self.messages()
        unknown = next(r for r in rows if r['Message'] == 'nobody knows')
        self.assertEqual((unknown['Record Status'], unknown['Chat Partner'], unknown['Chat In Active Database']),
                         ('Deleted', '', ''))
        texts = [r for r in rows if r['Message'] in ('first text', 'second text')]
        self.assertEqual(len(texts), 1)
        self.assertEqual(texts[0]['Message'], 'second text')
        self.assertEqual(texts[0]['Record Status'], 'Deleted')
        self.assertRegex(texts[0]['Edit History'], r'^Earlier Message \(.*\): first text$')
        _, rec = self.recovered()
        status = {r['Message']: (r['Recovered As'], r['Record Status']) for r in rec}
        self.assertEqual(status['first text'], ('earlier version of a deleted row', 'Earlier version'))
        self.assertEqual(status['second text'][1], 'Deleted')

    def test_unreadable_table_not_compared(self):
        # MesSvrID missing: the module's live query fails on this table, the carver still reads its free space.
        table = chat('wxid_odd')
        self.add_db('message_3.sqlite',
                    f'CREATE TABLE "{table}" (MesLocalID INTEGER PRIMARY KEY, CreateTime INTEGER, Message TEXT, '
                    'Type INTEGER, Des INTEGER)',
                    f'INSERT INTO "{table}" VALUES (1, {T + 60}, \'kept odd\', 1, 0)',
                    f'INSERT INTO "{table}" VALUES (2, {T + 61}, \'removed odd message\', 1, 0)',
                    f'INSERT INTO "{table}" VALUES (3, {T + 62}, \'kept odd too\', 1, 0)',
                    f'DELETE FROM "{table}" WHERE MesLocalID = 2')
        _, rec = self.recovered()
        odd = [r for r in rec if r['Message'] == 'removed odd message']
        self.assertTrue(odd)
        self.assertTrue(all(r['Record Status'] == 'Not compared' for r in odd))
        self.assertEqual(next(r for r in rec if r['Message'] == 'indexed only')['Record Status'], 'Not compared')
        _, rows = self.messages()
        self.assertFalse([r for r in rows if r['Message'] in ('removed odd message', 'indexed only')])
        # carved rows of tables that were read are still appended
        self.assertTrue([r for r in rows if r['Message'] == 'to be deleted' and r['Record Status'] == 'Deleted'])

    def test_no_message_id_header(self):
        for names, _ in (self.messages(), self.recovered()):
            self.assertNotIn('Message ID', names)
        self.assertIn('Local ID', self.recovered()[0])


if __name__ == '__main__':
    unittest.main()
