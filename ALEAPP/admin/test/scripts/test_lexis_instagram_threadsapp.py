"""Threads from Instagram direct.db: its messages, call events and threads in the public Instagram Direct artifacts with
the LEXIS columns (patches/instagram.diff) as LEXIS_Carved publishes them, carved; its account in LEXIS_InstagramThreadsApp.
One store per Android user, an older store without session still read. Real structure, invented values."""
import inspect
import json
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_Carved as carved  # pylint: disable=wrong-import-position
from scripts.lexis_artifacts import LEXIS_InstagramThreadsApp as mod  # pylint: disable=wrong-import-position

ME, YOU = '1001', '2002'
THREAD = '9_000_111'
T0 = 1_700_000_000_000_000
SCHEMA = (
    'CREATE TABLE messages(_id integer primary key autoincrement, user_id text, server_item_id text, '
    'client_item_id text, thread_id text, recipient_ids text, timestamp integer not null, message_type text not null, '
    'text text, message text not null)',
    'CREATE TABLE threads(_id integer primary key autoincrement, user_id text, thread_id text, recipient_ids text, '
    'last_activity_time integer, is_permitted integer, thread_info text not null)',
    'CREATE TABLE session(user_id TEXT PRIMARY KEY, value TEXT NOT NULL)',
    'CREATE TABLE mutations(_id integer primary key autoincrement, user_id text, mutation_type text not null, '
    'mutation text not null)')


def info(inviter=True):
    """The thread_info as the real store keeps it: a UTF-8 JSON BLOB."""
    doc = {'thread_id': THREAD, 'thread_v2_id': '77', 'is_group': False,
           'recipients': [{'id': YOU, 'username': 'you_user', 'full_name': 'You Example'}],
           'last_seen_at': {YOU: {'item_id': 'srv2', 'date_created_ms': T0 + 2}}}
    if inviter:
        doc['inviter'] = {'id': ME, 'username': 'me_user', 'full_name': 'Me Example'}
    return json.dumps(doc).encode()


def message(i, sender, kind='text', text=None, **more):
    doc = {'content_type': kind.upper(), 'item_type': kind, 'item_id': f'srv{i}', 'user_id': sender,
           'timestamp': str(T0 + i), 'timestamp_in_micro': T0 + i, **more}
    if text is not None:
        doc['text'] = text
    return (i, ME, f'srv{i}', f'cli{i}', THREAD, YOU, T0 + i, kind, text, json.dumps(doc).encode())


COLUMNS = ('_id', 'user_id', 'server_item_id', 'client_item_id', 'thread_id', 'recipient_ids', 'timestamp',
           'message_type', 'text', 'message')


def store(folder, rows, deleted=(), session=True, account=ME, old=False):
    """old: a store whose messages table lacks recipient_ids and whose thread_info has no inviter."""
    folder.mkdir(parents=True)
    db = sqlite3.connect(folder / 'direct.db')
    db.execute('PRAGMA secure_delete = OFF')
    for sql in SCHEMA if session else SCHEMA[:2]:
        db.execute(sql.replace('recipient_ids text, timestamp', 'timestamp') if old else sql)
    keep = [n for n in range(len(COLUMNS)) if not (old and COLUMNS[n] == 'recipient_ids')]
    db.executemany(f"INSERT INTO messages ({', '.join(COLUMNS[n] for n in keep)}) VALUES "
                   f"({', '.join('?' for _ in keep)})",
                   [tuple(((r[0], account) + r[2:])[n] for n in keep) for r in rows])
    db.execute('INSERT INTO threads VALUES (5, ?, ?, ?, ?, 1, ?)', (account, THREAD, YOU, T0 + 9, info(not old)))
    if session:
        db.execute('INSERT INTO session VALUES (?, ?)',
                   (account, json.dumps({'snapshot_at_ms': 1_700_000_100_000,
                                         'snapshot_app_version': '1.2.3'}).encode()))
    for i in deleted:
        db.execute('DELETE FROM messages WHERE _id = ?', (i,))
    db.commit()
    db.close()


class Context:
    def __init__(self, root):
        self.root = root
        self.found = sorted(str(p) for p in root.rglob('direct.db'))

    def get_files_found(self):
        return self.found

    @staticmethod
    def get_relative_path(path):
        return path


def run(root, key='instagramDirectMessages'):
    headers, rows, _ = getattr(mod if key.startswith('instagram_threadsapp') else carved, key).__wrapped__(Context(root))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    return [dict(zip(names, r)) for r in rows]


ROWS = [message(1, ME, text='Hello there'), message(2, YOU, text='Hi back'),
        message(3, YOU, 'media', media={'image_versions2': {'candidates': [{'url': 'https://example.com/a.jpg'}]},
                                         'user': {'username': 'you_user'}}),
        message(4, YOU, 'video_call_event', video_call_event={'action': 'video_call_started',
                                                              'description': 'you_user started a video chat'}),
        message(5, ME, text='Liked', reactions={'emojis': [{'sender_id': YOU, 'emoji': 'x', 'timestamp': T0 + 6}]})]
PKG = 'com.instagram.threadsapp'


class TestThreadsApp(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)

    def test_messages(self):
        store(self.root / f'data/data/{PKG}/databases', ROWS)
        rows = {r['Item ID']: r for r in run(self.root)}
        first, second = rows['srv1'], rows['srv2']
        self.assertEqual((first['Direction'], first['Sender Username'], first['Message'], first['App']),
                         ('Outgoing', 'me_user', 'Hello there', PKG))
        self.assertIn('you_user', first['Thread'])
        self.assertEqual((second['Direction'], second['Sender ID'], second['Account ID']), ('Incoming', YOU, ME))
        self.assertEqual((first['Client Item ID'], first['Recipient IDs']), ('cli1', YOU))
        self.assertEqual(first['Timestamp'].timestamp(), (T0 + 1) / 1e6)
        self.assertEqual((rows['srv3']['Media URL'], rows['srv3']['Media Owner Username']),
                         ('https://example.com/a.jpg', 'you_user'))
        self.assertNotIn('srv4', rows)  # a call event is a row of Instagram - Direct Call Events
        self.assertTrue(rows['srv5']['Reactions'].startswith(f'emojis x by {YOU} at '))
        call = run(self.root, 'instagramDirectCalls')
        self.assertEqual([(c['Action (as stored)'], c['Account ID'], c['App']) for c in call],
                         [('video_call_started', ME, PKG)])

    def test_threads_and_account(self):
        store(self.root / f'data/data/{PKG}/databases', ROWS)
        thread = run(self.root, 'instagramDirectThreads')[0]
        self.assertEqual((thread['Participants'], thread['Inviter Username'], thread['Messages In Store'],
                          thread['Is Group (as stored)'], thread['Recipient IDs'], thread['Account ID']),
                         ('you_user (You Example)', 'me_user', 5, 'False', YOU, ME))
        self.assertTrue(thread['Last Seen'].startswith('you_user: item srv2 at '))
        account = run(self.root, 'instagram_threadsapp_account')
        self.assertEqual([(a['Account ID'], a['Username'], a['App Version (snapshot)']) for a in account],
                         [(ME, 'me_user', '1.2.3')])

    def test_wrapper_finds_the_entry_and_file(self):
        func = getattr(mod, 'instagram_threadsapp_account').__wrapped__
        self.assertEqual(func.__globals__['__artifacts_v2__']['instagram_threadsapp_account']['category'],
                         'Threads from Instagram')
        self.assertEqual(inspect.getfile(func), mod.__file__)
        self.assertEqual(list(mod.__artifacts_v2__), ['instagram_threadsapp_account'])  # no row twice
        for key in ('instagramDirectMessages', 'instagramDirectCalls', 'instagramDirectThreads'):
            self.assertIn(key, carved.__artifacts_v2__)

    def test_one_store_per_android_user(self):
        store(self.root / f'data/data/{PKG}/databases', ROWS)
        shutil.copytree(self.root / f'data/data/{PKG}', self.root / f'data/user/0/{PKG}')
        store(self.root / f'data/user/10/{PKG}/databases', ROWS[:2])
        self.assertEqual(len(run(self.root)), 4 + 2)  # the call event is not a message row

    def test_deleted_message_carved(self):
        rows = [message(i, YOU, text=f'message number {i} ' * 6) for i in (1, 2, 3)]
        store(self.root / f'data/data/{PKG}/databases', rows, deleted=[2])
        found = [r for r in run(self.root) if r['Record Status'] == 'Deleted']
        self.assertEqual([r['Message'] for r in found], ['message number 2 ' * 6])

    def test_store_without_session(self):
        store(self.root / f'data/data/{PKG}/databases', ROWS[:2], session=False)
        self.assertEqual(len(run(self.root)), 2)
        self.assertEqual(run(self.root, 'instagram_threadsapp_account'), [])

    def test_older_schema_without_recipient_ids_or_inviter(self):
        store(self.root / f'data/data/{PKG}/databases', ROWS[:2], old=True)
        rows = {r['Item ID']: r for r in run(self.root)}
        self.assertEqual(len(rows), 2)
        self.assertEqual((rows['srv2']['Direction'], rows['srv2']['Sender Username'], rows['srv2']['Recipient IDs']),
                         ('Incoming', 'you_user', ''))
        self.assertEqual(rows['srv1']['Sender Username'], '')
        thread = run(self.root, 'instagramDirectThreads')[0]
        self.assertEqual((thread['Inviter Username'], thread['Messages In Store']), ('', 2))
        account = run(self.root, 'instagram_threadsapp_account')
        self.assertEqual([(a['Account ID'], a['Username']) for a in account], [(ME, '')])


if __name__ == '__main__':
    unittest.main()
