"""LEXIS_WeChat (iOS): an undecoded body takes the search index text only from the document with the row's CreateTime
(none when two documents differ), the documents LEXIS reads for deleted rows keep every one (a MesLocalID used again
stays listed) and skip a username that is not text, every row names its Source File, and a Moments post gets a location
only when both coordinates are stored and a cut attachment is not counted. Synthetic databases with the client's table
and column names, every value invented."""
import contextlib
import hashlib
import importlib.util
import os
import pathlib
import sqlite3
import struct
import sys
import tempfile
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))

_spec = importlib.util.spec_from_file_location('test_lexis_wechat_index_ios', ROOT / 'scripts' / 'lexis_artifacts' / 'LEXIS_WeChat.py')
wechat = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(wechat)

ACCOUNT = 'b' * 32
FRIEND = 'wxid_friend'
T = 1700000000
# a zstd frame made with dictionary 3: never decompressed, so the row is a placeholder
DICT_FRAME = bytes.fromhex('28b52ffd') + bytes([0x01, 0x00, 0x03]) + b'\x00' * 4


def md5(user):
    return hashlib.md5(user.encode()).hexdigest()


def field(number, wire, payload):
    key = bytes([number << 3 | wire]) if number < 16 else bytes([(number << 3 | wire) & 0x7f | 0x80, number >> 4])
    if wire == 2:
        return key + bytes([len(payload)]) + payload
    return key + payload


class Context:
    def __init__(self, files):
        self.files = files

    def get_files_found(self):
        return self.files

    @staticmethod
    def get_relative_path(path):
        return path


class WeChatIndex(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()  # pylint: disable=consider-using-with
        self.addCleanup(folder.cleanup)
        base = os.path.join(folder.name, 'Documents', ACCOUNT)
        for sub in ('DB', 'fts', 'wc'):
            os.makedirs(os.path.join(base, sub))
        self.mm = os.path.join(base, 'DB', 'MM.sqlite')
        self.contact = os.path.join(base, 'DB', 'WCDB_Contact.sqlite')
        self.fts = os.path.join(base, 'fts', 'fts_message.db')
        self.wc = os.path.join(base, 'wc', 'wc005_008.db')
        with contextlib.closing(sqlite3.connect(self.contact)) as db:
            db.execute('CREATE TABLE Friend (userName, dbContactRemark BLOB, type INTEGER)')
            db.executemany('INSERT INTO Friend VALUES (?, ?, 0)', [(FRIEND, b'\x0a\x05Alice'), (b'wxid_bytes', b'')])
            db.commit()
        with contextlib.closing(sqlite3.connect(self.fts)) as db:
            db.execute('CREATE TABLE fts_username_id (usernameid INTEGER, UsrName)')
            db.execute('CREATE TABLE fts5_message_table_0_content (id INTEGER PRIMARY KEY, c0, c1, c2, c3, c4, c5)')
            db.executemany('INSERT INTO fts_username_id VALUES (?, ?)', [(1, FRIEND), (2, b'wxid_bytes')])
            db.executemany('INSERT INTO fts5_message_table_0_content (c0, c1, c2, c5) VALUES (?, ?, ?, ?)',
                           [('older text, same id', T, 1, 1),     # MesLocalID 1 used before, another CreateTime
                            ('text of row 2', T + 2, 2, 1),       # the document of live row 2
                            ('bytes user', T + 3, 3, 2)])         # username stored as a BLOB
            db.commit()
        with contextlib.closing(sqlite3.connect(self.mm)) as db:
            db.execute(f'CREATE TABLE "Chat_{md5(FRIEND)}" (MesLocalID INTEGER PRIMARY KEY, MesSvrID INTEGER, '
                       'CreateTime INTEGER, Message, Type INTEGER, Des INTEGER)')
            db.executemany(f'INSERT INTO "Chat_{md5(FRIEND)}" VALUES (?, ?, ?, ?, 1, 1)',
                           [(1, 11, T + 1, DICT_FRAME), (2, 12, T + 2, DICT_FRAME)])
            db.commit()
        lon_only = field(2, 2, b'p1') + field(39, 2, field(2, 1, struct.pack('<d', 12.5)))
        both = field(2, 2, b'p2') + field(39, 2, field(2, 1, struct.pack('<d', 12.5)) + field(3, 1, struct.pack('<d', 41.9)))
        cut = field(11, 2, bytes([10]) + field(1, 2, b'u'))                 # one attachment claiming 10 bytes, 3 there
        media = field(2, 2, b'p3') + field(18, 2, cut)
        with contextlib.closing(sqlite3.connect(self.wc)) as db:
            db.execute('CREATE TABLE MyWC_Timeline01 (Buffer BLOB)')
            db.executemany('INSERT INTO MyWC_Timeline01 VALUES (?)', [(lon_only,), (both,), (media,)])
            db.commit()
        self.context = Context([self.mm, self.contact, self.fts, self.wc])

    def table(self, func):
        headers, rows, _ = func.__wrapped__(self.context)
        names = [h[0] if isinstance(h, tuple) else h for h in headers]
        return [dict(zip(names, r)) for r in rows]

    def test_index_text_only_for_the_row_createtime(self):
        rows = {r['Message Source'] + ':' + str(r['Message']): r for r in self.table(wechat.weChatMessages)}
        self.assertIn('search index:text of row 2', rows)
        self.assertNotIn('search index:older text, same id', [k for k, r in rows.items() if r['Record Status'] == ''])
        row1 = [r for r in rows.values() if r['Record Status'] == '' and r['Message'].startswith(wechat.UNDECODED)]
        self.assertEqual(len(row1), 1)  # row 1 keeps its placeholder

    def test_index_text_differing_documents_give_none(self):
        with contextlib.closing(sqlite3.connect(self.fts)) as db:
            db.execute('INSERT INTO fts5_message_table_0_content (c0, c1, c2, c5) VALUES (?, ?, 2, 1)', ('other text', T + 2))
            db.commit()
        live2 = [r for r in self.table(wechat.weChatMessages) if r['Record Status'] == '' and r['Message Source'] == 'search index']
        self.assertEqual(live2, [])  # two texts under one key: row 2 keeps its placeholder, no text of another message

    def test_source_file_per_row(self):
        with contextlib.closing(sqlite3.connect(self.fts)) as db:  # MesLocalID 5: no row in the Chat_ table
            db.execute('INSERT INTO fts5_message_table_0_content (c0, c1, c2, c5) VALUES (?, ?, 5, 1)', ('gone text', T + 5))
            db.commit()
        rows = self.table(wechat.weChatMessages)
        self.assertEqual({r['Source File'] for r in rows if r['Record Status'] == ''}, {self.mm})
        self.assertEqual({r['Source File'] for r in rows if r['Record Status'] == 'Deleted'}, {self.fts})

    def test_moments_location_needs_both_coordinates(self):
        posts = {r['Post ID']: r for r in self.table(wechat.weChatMoments)}
        self.assertEqual((posts['p1']['Latitude'], posts['p1']['Longitude']), ('', ''))
        self.assertEqual((posts['p2']['Latitude'], posts['p2']['Longitude']), (41.9, 12.5))
        self.assertEqual(posts['p3']['Media Count'], 0)
        self.assertEqual({r['Source File'] for r in posts.values()}, {self.wc})

    def test_every_index_document_kept_and_bytes_user_skipped(self):
        docs = wechat._index_docs(self.fts)  # pylint: disable=protected-access
        self.assertEqual([d for d in docs if d[0] == (md5(FRIEND), 1)], [((md5(FRIEND), 1), ('older text, same id', T, FRIEND))])
        self.assertEqual(len(docs), 2)  # the BLOB username gives no document
        self.assertNotIn(b'wxid_bytes', [u for u, _ in wechat._friends_by_md5(self.contact).values()])  # pylint: disable=protected-access


if __name__ == '__main__':
    unittest.main()
