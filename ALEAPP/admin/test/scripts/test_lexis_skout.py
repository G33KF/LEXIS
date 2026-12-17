"""LEXIS_Skout: the public skout.py (which merged the LEXIS reading: sender and recipient names, users with a zero time
left empty, one store per Android user, an older schema without the media columns still read) with a deleted message
carved under the same keys."""
import inspect
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_Skout as skout  # pylint: disable=wrong-import-position

MESSAGES = ('CREATE TABLE skoutMessagesTable(messageID INTEGER NOT NULL,timestamp INTEGER,fromUserID INTEGER NOT NULL,'
            'toUserID INTEGER NOT NULL,chatId INTEGER NOT NULL, type TEXT,message TEXT,addedFrom INTEGER,chatRequest '
            'INTEGER DEFAULT 0, pictureUrl TEXT, giftUrl TEXT, messageOrdered INTEGER DEFAULT 0, mediaSource TEXT, '
            'mediaWidth INTEGER DEFAULT 0, mediaHeight INTEGER DEFAULT 0, mediaFileSize INTEGER DEFAULT 0, '
            'PRIMARY KEY (messageID))')
OLD_MESSAGES = ('CREATE TABLE skoutMessagesTable(messageID INTEGER NOT NULL,timestamp INTEGER,fromUserID INTEGER NOT '
                'NULL,toUserID INTEGER NOT NULL,chatId INTEGER NOT NULL, type TEXT,message TEXT,addedFrom INTEGER,'
                'chatRequest INTEGER DEFAULT 0, pictureUrl TEXT, giftUrl TEXT, PRIMARY KEY (messageID))')
USERS = ('CREATE TABLE skoutUsersTable(userId INTEGER NOT NULL,userName STRING,picUrl STRING,userLastMessageId INTEGER,'
         'lastMessageTimestamp INTEGER DEFAULT 0,PRIMARY KEY (userId))')
T0 = 1_784_721_600_005


def store(folder, messages, deleted=(), old=False):
    folder.mkdir(parents=True)
    db = sqlite3.connect(folder / 'skoutDatabase')
    db.execute('PRAGMA secure_delete = OFF')
    db.execute(OLD_MESSAGES if old else MESSAGES)
    db.execute(USERS)
    db.executemany('INSERT INTO skoutUsersTable VALUES (?, ?, ?, ?, ?)',
                   [(501, 'Dana Example', 'https://example.com/p.jpg', 3, T0), (502, 'Eli Example', '', 0, 0)])
    for i, (sender, recipient, text) in enumerate(messages, 1):
        db.execute('INSERT INTO skoutMessagesTable (messageID, timestamp, fromUserID, toUserID, chatId, type, message) '
                   "VALUES (?, ?, ?, ?, 77, 'text', ?)", (i, T0 + i, sender, recipient, text))
    for i in deleted:
        db.execute('DELETE FROM skoutMessagesTable WHERE messageID = ?', (i,))
    db.commit()
    db.close()


class Seeker:
    def __init__(self, root):
        self.root = root

    def search(self, pattern):
        return [str(p) for p in self.root.rglob('*')
                if p.is_file() and pathlib.PurePath(str(p).replace('\\', '/')).match(pattern)]


class Context:
    def __init__(self, root):
        self.root = root
        self.found = sorted(str(p) for p in root.rglob('skoutDatabase'))

    def get_files_found(self):
        return self.found

    def get_seeker(self):
        return Seeker(self.root)

    @staticmethod
    def get_relative_path(path):
        return path


def run(root, key='get_skout_messages'):
    headers, rows, _ = getattr(skout, key).__wrapped__(Context(root))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    for row in rows:
        assert len(row) == len(names), (key, len(row), len(names))
    return [dict(zip(names, r)) for r in rows]


ROWS = [(501, 900, 'hello from dana'), (900, 501, 'reply to dana')]


class TestSkout(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)
        self.base = self.root / 'data/data/com.skout.android/databases'

    def test_rows(self):
        store(self.base, ROWS)
        rows = {r['Message ID']: r for r in run(self.root)}
        # the upstream skout.py columns, under its names, then the carving columns
        self.assertEqual(list(rows[1])[:8], ['Timestamp', 'From User ID', 'Message', 'User', 'Type', 'Picture URL',
                                             'Gift URL', 'Thread ID'])
        self.assertIn('Record Status', rows[1])
        self.assertEqual((rows[1]['User'], rows[1]['To User'] or '', rows[1]['Message'], rows[1]['Thread ID']),
                         ('Dana Example', '', 'hello from dana', 77))
        self.assertEqual(rows[1]['Timestamp'].timestamp(), (T0 + 1) / 1000)
        self.assertEqual(rows[1]['Message Ordered'], 0)
        self.assertEqual((rows[2]['From User ID'], rows[2]['User'] or '', rows[2]['To User']), (900, '', 'Dana Example'))
        users = {u['User ID']: u for u in run(self.root, 'get_skout_users')}
        self.assertEqual(users[501]['User'], 'Dana Example')
        self.assertEqual(users[501]['Last Message Timestamp'].timestamp(), T0 / 1000)
        self.assertEqual(users[502]['Last Message Timestamp'], '')

    def test_wrapper_finds_the_entry_and_file(self):
        self.assertFalse(getattr(skout.base, 'lexis_applied', False))  # no patch: the public module runs unchanged
        func = getattr(skout, 'get_skout_messages').__wrapped__
        self.assertEqual(func.__globals__['__artifacts_v2__']['get_skout_messages']['name'], 'Skout Messages')
        self.assertEqual(inspect.getfile(func), skout.__file__)

    def test_one_store_per_android_user(self):
        store(self.base, ROWS)
        shutil.copytree(self.root / 'data/data/com.skout.android', self.root / 'data/user/0/com.skout.android')
        store(self.root / 'data/user/10/com.skout.android/databases', ROWS[:1])
        self.assertEqual(len(run(self.root)), 2 + 1)

    def test_deleted_message_carved(self):
        rows = [(501, 900, 'kept ' + 'a' * 60), (501, 900, 'gone ' + 'b' * 60), (900, 501, 'last ' + 'c' * 60)]
        store(self.base, rows, deleted=[2])
        carved = [r for r in run(self.root) if r['Record Status'] == 'Deleted']
        self.assertEqual([r['Message'] for r in carved], ['gone ' + 'b' * 60])

    def test_older_schema(self):
        store(self.base, ROWS, old=True)
        rows = run(self.root)
        self.assertEqual(len(rows), 2)
        self.assertEqual({r['Media Source'] or '' for r in rows}, {''})
        self.assertEqual({r['Message Ordered'] or '' for r in rows}, {''})


if __name__ == '__main__':
    unittest.main()
