"""LEXIS_WeChat (iOS): the files under Documents/<account>/(Img|Audio|Video|OpenData)/<chat MD5>/<MesLocalID>.<suffix>
are linked to the WeChat - Messages row of that Chat_ table and MesLocalID (the message's own file before its
thumbnail), and WeChat - Media Files lists every such file with the row it belongs to or why it has none.
Synthetic files only."""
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

_spec = importlib.util.spec_from_file_location('test_lexis_wechat_media_ios', ROOT / 'scripts' / 'lexis_artifacts' / 'LEXIS_WeChat.py')
wechat = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(wechat)

ACCOUNT = 'a' * 32
FRIEND, GROUP = 'wxid_friend', '123@chatroom'
SCHEMA = ('(TableVer INTEGER DEFAULT 1, MesLocalID INTEGER PRIMARY KEY AUTOINCREMENT, MesSvrID INTEGER DEFAULT 0, '
          'CreateTime INTEGER DEFAULT 0, Message TEXT, Status INTEGER DEFAULT 0, ImgStatus INTEGER DEFAULT 0, '
          'Type INTEGER DEFAULT 0, Des INTEGER DEFAULT 0)')
T = 1700000000


def md5(user):
    return hashlib.md5(user.encode()).hexdigest()


class Context:
    def __init__(self, files):
        self.files = files

    def get_files_found(self):
        return self.files

    @staticmethod
    def get_relative_path(path):
        return path


class WeChatMedia(unittest.TestCase):
    def setUp(self):
        self.folder = tempfile.mkdtemp()
        self.account = os.path.join(self.folder, 'Documents', ACCOUNT)
        db_dir, fts_dir = os.path.join(self.account, 'DB'), os.path.join(self.account, 'fts')
        os.makedirs(db_dir)
        os.makedirs(fts_dir)
        mm, contact, fts = (os.path.join(db_dir, 'MM.sqlite'), os.path.join(db_dir, 'WCDB_Contact.sqlite'),
                            os.path.join(fts_dir, 'fts_message.db'))
        with contextlib.closing(sqlite3.connect(contact)) as db:
            db.execute('CREATE TABLE Friend (userName TEXT, dbContactRemark BLOB, type INTEGER)')
            db.executemany('INSERT INTO Friend VALUES (?, ?, 0)', [(FRIEND, b'\x0a\x05Alice'), (GROUP, b'\x0a\x04Team')])
            db.commit()
        with contextlib.closing(sqlite3.connect(mm)) as db:
            for user in (FRIEND, GROUP):
                db.execute(f'CREATE TABLE "Chat_{md5(user)}" {SCHEMA}')
            db.executemany(f'INSERT INTO "Chat_{md5(FRIEND)}" (MesLocalID, MesSvrID, CreateTime, Message, Type, Des) '
                           'VALUES (?, ?, ?, ?, ?, ?)',
                           [(1, 11, T + 1, '<msg><img/></msg>', 3, 0), (2, 12, T + 2, '<msg><img/></msg>', 3, 1),
                            (3, 13, T + 3, 'plain text', 1, 1)])
            db.execute(f'INSERT INTO "Chat_{md5(GROUP)}" (MesLocalID, MesSvrID, CreateTime, Message, Type, Des) '
                       f"VALUES (1, 21, {T + 4}, 'wxid_member:\nhi', 1, 1)")
            db.commit()
        with contextlib.closing(sqlite3.connect(fts)) as db:
            db.execute('CREATE TABLE fts_username_id (usernameid INTEGER, UsrName TEXT)')
            db.execute('CREATE TABLE fts5_message_table_0_content (id INTEGER PRIMARY KEY, c0, c1, c2, c3, c4, c5)')
            db.execute('INSERT INTO fts_username_id VALUES (1, ?)', (FRIEND,))
            # MesLocalID 7 has no row in its Chat_ table: appended as Deleted from the search index
            db.execute('INSERT INTO fts5_message_table_0_content (c0, c1, c2, c5) VALUES (?, ?, 7, 1)', ('gone', T + 7))
            db.commit()
        self.media = {}
        for folder, chat, name in (('Img', md5(FRIEND), '1.pic'), ('Img', md5(FRIEND), '1.pic_thum'),
                                   ('Img', md5(FRIEND), '2.pic_thum'), ('Img', md5(FRIEND), '7.pic'),
                                   ('Audio', md5(FRIEND), '9.aud'), ('Video', 'b' * 32, '3.mp4')):
            path = os.path.join(self.account, folder, chat, name)
            os.makedirs(os.path.dirname(path), exist_ok=True)
            pathlib.Path(path).write_bytes(b'\xff\xd8\xff\xe0' + name.encode())
            self.media[name] = path
        decoy = os.path.join(self.folder, 'Documents', 'NotAnAccount', 'Img', md5(FRIEND), '1.pic')
        os.makedirs(os.path.dirname(decoy))
        pathlib.Path(decoy).write_bytes(b'decoy')
        self.context = Context([mm, contact, fts, decoy] + list(self.media.values()))
        self.checked_in = []

        def check_in(path, name=''):
            self.checked_in.append(path)
            return 'ref:' + name
        # the artifacts run in the patched public module (lexis_common.extend), so the name is replaced there
        self.original, wechat.base.check_in_media = wechat.base.check_in_media, check_in

    def tearDown(self):
        wechat.base.check_in_media = self.original
        shutil.rmtree(self.folder, ignore_errors=True)

    def table(self, func):
        headers, rows, _ = func.__wrapped__(self.context)
        names = [h[0] if isinstance(h, tuple) else h for h in headers]
        return headers, [dict(zip(names, r)) for r in rows]

    def test_message_rows_carry_their_files(self):
        headers, rows = self.table(wechat.weChatMessages)
        self.assertIn(('Attachment File', 'media'), headers)
        self.assertEqual([h for h in headers if not isinstance(h, tuple)][-5:],
                         ['Recovered', 'Record Status', 'Recovered Via', 'Chat In Active Database', 'Edit History'])
        by_id = {(r['Chat Table'], r['Message']): r for r in rows}
        first = by_id[(f'Chat_{md5(FRIEND)}', '<msg><img/></msg>')]
        own = [r for r in rows if r['Attachment Files'] == '1.pic\n1.pic_thum']
        self.assertEqual(len(own), 1)
        self.assertEqual(own[0]['Attachment File'], 'ref:1.pic')  # the file itself before its thumbnail
        thumb_only = [r for r in rows if r['Attachment Files'] == '2.pic_thum']
        self.assertEqual(thumb_only[0]['Attachment File'], 'ref:2.pic_thum')
        text = by_id[(f'Chat_{md5(FRIEND)}', 'plain text')]
        self.assertEqual((text['Attachment File'], text['Attachment Files']), ('', ''))
        self.assertEqual(first['Chat Type'], 'Private')
        self.assertEqual(by_id[(f'Chat_{md5(GROUP)}', 'wxid_member:\nhi')]['Chat Type'], 'Group')
        deleted = by_id[(f'Chat_{md5(FRIEND)}', 'gone')]
        self.assertEqual((deleted['Record Status'], deleted['Attachment File']), ('Deleted', 'ref:7.pic'))
        self.assertNotIn(os.path.join(self.folder, 'Documents', 'NotAnAccount', 'Img', md5(FRIEND), '1.pic'),
                         self.checked_in)

    def test_media_files_lists_every_file(self):
        _, rows = self.table(wechat.weChatMediaFiles)
        state = {r['File Name']: r['Message Row'] for r in rows}
        self.assertEqual(state, {'1.pic': 'Row found', '1.pic_thum': 'Row found', '2.pic_thum': 'Row found',
                                 '7.pic': 'Deleted',
                                 '9.aud': 'No row with this MesLocalID',
                                 '3.mp4': 'No Chat_ table for this folder'})
        one = next(r for r in rows if r['File Name'] == '1.pic')
        self.assertEqual((one['File'], one['Folder'], one['MesLocalID'], one['Chat Partner']), ('ref:1.pic', 'Img', 1, FRIEND))

    def test_a_carved_row_never_hides_the_live_row(self):
        # same Chat_ table in message_1.sqlite with a deleted record of MesLocalID 1 left in its log (invented values)
        work = os.path.join(self.folder, 'work.sqlite')
        with contextlib.closing(sqlite3.connect(work)) as db:
            db.execute('PRAGMA journal_mode=WAL')
            db.execute('PRAGMA wal_autocheckpoint=0')
            db.execute(f'CREATE TABLE "Chat_{md5(FRIEND)}" {SCHEMA}')
            db.commit()
            db.executemany(f'INSERT INTO "Chat_{md5(FRIEND)}" (MesLocalID, MesSvrID, CreateTime, Message, Type, Des) '
                           'VALUES (?, ?, ?, ?, 1, 1)', [(1, 99, T - 100, 'an earlier deleted text'), (2, 98, T - 50, 'kept')])
            db.commit()
            db.execute(f'DELETE FROM "Chat_{md5(FRIEND)}" WHERE MesLocalID = 1')
            db.commit()
            m1 = os.path.join(self.account, 'DB', 'message_1.sqlite')
            shutil.copy(work, m1)
            shutil.copy(work + '-wal', m1 + '-wal')
        self.context.files += [m1, m1 + '-wal']
        _, messages = self.table(wechat.weChatMessages)
        self.assertIn('Deleted', {r['Record Status'] for r in messages if r['Message'] == 'an earlier deleted text'})
        _, rows = self.table(wechat.weChatMediaFiles)
        one = next(r for r in rows if r['File Name'] == '1.pic')
        self.assertEqual((one['Message Row'], one['Type (as stored)'], one['Chat Partner']), ('Row found', 3, FRIEND))

    def test_a_folder_named_like_a_message_file_is_not_a_file(self):
        # a real extraction holds OpenData/<chat>/<MesLocalID> folders; opening one ended the whole artifact
        folder = os.path.join(self.account, 'OpenData', md5(FRIEND), '3')
        os.makedirs(folder)
        self.context.files.append(folder)
        _, rows = self.table(wechat.weChatMessages)
        text = next(r for r in rows if r['Message'] == 'plain text')
        self.assertEqual((text['Attachment File'], text['Attachment Files']), ('', ''))
        self.assertNotIn(folder, self.checked_in)
        _, files = self.table(wechat.weChatMediaFiles)
        self.assertNotIn('3', {r['File Name'] for r in files})

    def test_conversation_view(self):
        view = wechat.__artifacts_v2__['weChatMessages']['data_views']['conversation']
        self.assertEqual((view['conversationDiscriminatorColumn'], view['mediaColumn'], view['directionSentValue']),
                         ('Chat Table', 'Attachment File', 0))


if __name__ == '__main__':
    unittest.main()
