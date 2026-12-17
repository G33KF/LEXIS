"""LEXIS_WeChatMultiAccount carves the deleted messages of an EnMicroMsg.db stored as plain SQLite from a working
copy. Synthetic databases only; the encrypted case is in test_lexis_wechat_cipher.py (LEXIS-LE)."""
import hashlib
import os
import pathlib
import sqlite3
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_WeChatMultiAccount as lexis  # pylint: disable=wrong-import-position

base = lexis.base
UIN = '222'
ROWS, EDITED = 210, 208   # the edited row is on a last page with room in both layouts, so its earlier text stays


def account_dir(uin):
    return hashlib.md5(f'mm{uin}'.encode()).hexdigest()


class Context:
    def __init__(self, root, files):
        self.root, self.files = root, [str(f) for f in files]

    def get_files_found(self):
        return self.files

    def get_relative_path(self, path):
        return str(pathlib.Path(path).relative_to(self.root)).replace('\\', '/')


def plain_connect(path):
    """A plain SQLite database with WeChat's 1024-byte pages."""
    conn = sqlite3.connect(path)
    conn.execute('PRAGMA page_size = 1024')
    return conn


def make_db(path, connect=plain_connect):
    """An account database of 200 messages: one edited to a longer text, then 3 deleted from a live
    chat and 5 deleted with their chat (its rconversation row deleted too). message_twin, of
    message's exact shape, is emptied last, so its freed pages fit two tables (unattributed).
    connect opens the new file (test_lexis_wechat_cipher passes SQLCipher's)."""
    path.parent.mkdir(parents=True, exist_ok=True)
    conn = connect(str(path))
    conn.execute('PRAGMA secure_delete = 0')
    conn.executescript('''
        CREATE TABLE message (msgId INTEGER PRIMARY KEY, msgSvrId INTEGER, type INT, status INT, isSend INT,
                              createTime INTEGER, talker TEXT, content TEXT, imgPath TEXT, lvbuffer BLOB);
        CREATE TABLE message_twin (msgId INTEGER PRIMARY KEY, msgSvrId INTEGER, type INT, status INT, isSend INT,
                                   createTime INTEGER, talker TEXT, content TEXT, imgPath TEXT, lvbuffer BLOB);
        CREATE TABLE rconversation (username TEXT PRIMARY KEY, conversationTime INTEGER);
        CREATE TABLE rcontact (username TEXT PRIMARY KEY, conRemark TEXT, nickname TEXT);
        CREATE TABLE userinfo (id INTEGER PRIMARY KEY, value TEXT);
        CREATE TABLE voiceinfo (MsgLocalId INTEGER, FileName TEXT);
        INSERT INTO rconversation VALUES ('wxid_live', 1), ('wxid_gone', 2);
        INSERT INTO userinfo VALUES (2, 'wxid_me'), (4, 'Me');''')
    rows = [(i, 9000 + i, 1, 3, i % 2, 1700000000000 + i * 1000, 'wxid_live', f'live message {i}')
            for i in range(1, ROWS + 1)]
    rows[49] = rows[49][:7] + ('deleted message A',)
    rows[99] = rows[99][:7] + ('deleted message B',)
    rows[149] = rows[149][:7] + ('deleted message C',)
    for n, at in enumerate((29, 69, 109, 159, 189), 1):   # never next to another deleted row
        rows[at] = rows[at][:6] + ('wxid_gone', f'gone message {n}')
    conn.executemany('INSERT INTO message (msgId, msgSvrId, type, status, isSend, createTime, talker, content) '
                     'VALUES (?, ?, ?, ?, ?, ?, ?, ?)', rows)
    conn.commit()
    conn.execute(f"UPDATE message SET content = 'live message {EDITED}, edited to a longer text' WHERE msgId = {EDITED}")
    conn.commit()
    conn.execute("DELETE FROM message WHERE content LIKE 'deleted message %' OR talker = 'wxid_gone'")
    conn.execute("DELETE FROM rconversation WHERE username = 'wxid_gone'")
    conn.commit()
    conn.executemany('INSERT INTO message_twin (msgSvrId, type, status, isSend, createTime, talker, content) '
                     'VALUES (?, 1, 3, 0, ?, ?, ?)',
                     [(7000 + i, 1600000000000 + i, 'wxid_twin', f'twin record {i}') for i in range(60)])
    conn.commit()
    conn.execute('DELETE FROM message_twin')   # every leaf page freed, contents kept
    conn.commit()
    conn.close()


def check_deleted_messages(case, context, db):
    """The messages artifact of a database made by make_db: every deleted row back, the edit as history."""
    headers, rows, source = lexis.wechat_messages.__wrapped__(context)
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    col = {n: names.index(n) for n in ('Content (as stored)', 'Record Status', 'Recovered Via', 'Recovered',
                                       'Chat In Active Database', 'Edit History', 'Message ID')}
    live = [r for r in rows if r[col['Record Status']] == '']
    carved = {r[col['Content (as stored)']]: r for r in rows if r[col['Record Status']]}
    case.assertEqual(len(live), ROWS - 8)
    case.assertEqual(len(carved), 8)
    for text in ('deleted message A', 'deleted message B', 'deleted message C'):
        row = carved[text]
        case.assertEqual(row[col['Record Status']], 'Deleted')
        case.assertEqual(row[col['Recovered Via']], 'carving')
        case.assertTrue(row[col['Recovered']].startswith('Deleted: carved from EnMicroMsg.db'), row)
        case.assertEqual(row[col['Chat In Active Database']], 'Yes')
    for i in range(1, 6):
        case.assertEqual(carved[f'gone message {i}'][col['Chat In Active Database']], 'No')
    for row in carved.values():
        # a row id of the working copy (negative) is never shown as the message's id in the evidence
        msg_id = row[col['Message ID']]
        case.assertTrue(msg_id == '' or (isinstance(msg_id, int) and msg_id > 0), row)
    case.assertFalse(any(t.startswith('live message') for t in carved), list(carved))
    edited = next(r for r in live if r[col['Content (as stored)']].startswith(f'live message {EDITED},'))
    case.assertRegex(edited[col['Edit History']],
                     r'^Earlier Message, Content \(as stored\) \(.*, reliability [^)]*\): '
                     rf'Message: live message {EDITED} · Content \(as stored\): live message {EDITED}$')
    case.assertEqual([r[col['Edit History']] for r in live if r[col['Edit History']]], [edited[col['Edit History']]])
    temp = lexis.carving._TEMP[0]  # pylint: disable=protected-access
    for row in rows:
        for cell in row:
            case.assertFalse(isinstance(cell, str) and (temp in cell or temp.replace(chr(92), '/') in cell), row)
    case.assertEqual(source.splitlines(), [context.get_relative_path(db)])


class TestWeChatCarving(unittest.TestCase):
    def setUp(self):
        self._dir = tempfile.TemporaryDirectory()  # pylint: disable=consider-using-with
        self.root = pathlib.Path(self._dir.name)
        home = self.root / 'data/data/com.tencent.mm'
        self.prefs = home / 'shared_prefs/auth_info_key_prefs.xml'
        self.prefs.parent.mkdir(parents=True)
        self.prefs.write_text(f'<map><int name="_auth_uin" value="{UIN}" /></map>', encoding='utf-8')
        self.db = home / f'MicroMsg/{account_dir(UIN)}/EnMicroMsg.db'
        make_db(self.db)
        self.context = Context(self.root, [self.prefs, self.db])
        base._logged.clear()  # pylint: disable=protected-access

    def tearDown(self):
        self._dir.cleanup()

    def test_plain_copy(self):
        copies = lexis._plain_copies(self.context)  # pylint: disable=protected-access
        self.assertEqual(list(copies.values()), [str(self.db)])
        plain = next(iter(copies))
        self.assertNotIn(self._dir.name, plain)  # the copy is in the temporary folder, never beside the evidence
        self.assertEqual(lexis._KEYS[str(self.db)], '')  # pylint: disable=protected-access
        conn = sqlite3.connect(plain)
        self.assertEqual(conn.execute('SELECT count(*) FROM message').fetchone()[0], ROWS - 8)
        conn.close()
        self.assertEqual(lexis._USERS[plain], {'wxid_live'})  # pylint: disable=protected-access

    def test_deleted_messages_recovered(self):
        check_deleted_messages(self, self.context, self.db)

    def test_recovered_chats(self):
        # wxid_gone's rconversation row was deleted with its messages; the artifact runs the messages one when needed
        lexis._RESULTS.clear()  # pylint: disable=protected-access
        headers, rows, source = lexis.wechat_recovered_chats.__wrapped__(self.context)
        self.assertEqual(headers, lexis.carving.CHATS)
        rel = self.context.get_relative_path(self.db)
        self.assertEqual([(r[0], r[1], r[2], r[7], r[8]) for r in rows if r[0] == 'wxid_gone'],
                         [('wxid_gone', None, lexis.carving.TIERS['medium'], None, rel)])
        # the other records fit rconversation by shape alone on a freed page (two columns, TEXT and INTEGER): low
        self.assertEqual({r[2] for r in rows if r[0] != 'wxid_gone'}, {lexis.carving.TIERS['freelist']})
        self.assertEqual(source, rel)

    def test_non_empty_wal_not_carved(self):
        wal = str(self.db) + '-wal'
        with open(wal, 'wb') as handle:
            handle.write(b'\x00' * 32)
        with patch.object(lexis, 'logfunc') as log:
            self.assertEqual(lexis._plain_copy(str(self.db), ''), (None, None))  # pylint: disable=protected-access
        self.assertIn('-wal', log.call_args.args[0])
        os.remove(wal)

    def test_unattributed_artifact_names_the_evidence(self):
        headers, rows, source = lexis.wechat_unattributed_carved_records.__wrapped__(self.context)
        self.assertEqual(headers, lexis.carving.UNATTRIBUTED)
        rel = self.context.get_relative_path(self.db)
        self.assertEqual(len(rows), 60)   # every emptied message_twin row: its freed page fits message too
        temp = lexis.carving._TEMP[0]  # pylint: disable=protected-access
        for row in rows:
            self.assertEqual((row[0], row[1]), (rel, 'message, message_twin'))
            self.assertIn('twin record', row[7])
            self.assertFalse(any(isinstance(c, str) and (temp in c or temp.replace('\\', '/') in c) for c in row), row)
        self.assertEqual(source, rel)


if __name__ == '__main__':
    unittest.main()
