"""LEXIS_Venmo: payment stories with likes and comment counts, comments with author and story note, people,
searches and mParticle attributes; one store per Android user; deleted records carved; older schemas."""
import inspect
import json
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_Venmo as venmo  # pylint: disable=wrong-import-position

PKG = 'com.venmo'
SCHEMA = (
    'CREATE TABLE comments (_id INTEGER PRIMARY KEY AUTOINCREMENT, comment_id TEXT UNIQUE ON CONFLICT FAIL, '
    'comment_message TEXT, created_time INTEGER, comment_story_owner TEXT, comment_mentions TEXT, '
    'comment_user_blob TEXT)',
    'CREATE TABLE marvin_stories (_id INTEGER PRIMARY KEY AUTOINCREMENT, story_id TEXT UNIQUE ON CONFLICT FAIL, '
    'story_date_created TEXT, story_date_updated TEXT, story_type TEXT, story_feed_types_blob TEXT, story_note TEXT, '
    'auth_story_shared INTEGER, story_audience TEXT, story_likes_blob TEXT, story_blob TEXT, '
    'transaction_external_id TEXT)',
    'CREATE TABLE table_person (_id INTEGER PRIMARY KEY AUTOINCREMENT, fullname TEXT, fullname_normalized TEXT, '
    'firstname TEXT, lastname TEXT, user_id TEXT, external_id TEXT, username TEXT, picture_url TEXT, '
    'last_accessed_timestamp INTEGER, registration_status TEXT, phones_list TEXT, emails_list TEXT, '
    'is_returned_from_search INTEGER, friend_status TEXT, is_top_friend INTEGER, address_book_id TEXT, '
    'blocked INTEGER,idenity_type TEXT)',
    'CREATE TABLE transaction_search_query (_id INTEGER PRIMARY KEY AUTOINCREMENT, position INTEGER NOT NULL, '
    'query TEXT NOT NULL)',
)
MP_SCHEMA = ('CREATE TABLE attributes (_id INTEGER PRIMARY KEY AUTOINCREMENT, attribute_key COLLATE NOCASE NOT NULL, '
             'attribute_value TEXT, is_list INTEGER NOT NULL, created_time INTEGER NOT NULL, mp_id INTEGER)')


def user(name, uid):
    return {'username': name, 'display_name': name.title(), 'id': uid, 'friend_status': 'friend'}


def story(i, note, likes=()):
    blob = {'actor': user('alice-a', '11'), 'amount': '7.25', 'date_created': '2026-01-02T03:04:05',
            'date_completed': '2026-01-02T03:04:06', 'id': f'pay{i}', 'note': note, 'status': 'settled',
            'target': {'type': 'user', 'user': user('bob-b', '22')}, 'action': 'pay'}
    return (f'st{i}', '2026-01-02T03:04:05.000Z', '2026-01-02T03:10:00.000Z', 'payment', '', note, 1, 'friends',
            json.dumps(list(likes)), json.dumps(blob), f'pay{i}')


def build(folder, stories=(), comments=(), deleted_stories=(), schema=SCHEMA, deleted_comments=()):
    (folder / 'databases').mkdir(parents=True)
    db = sqlite3.connect(folder / 'databases' / 'venmo.sqlite')
    db.execute('PRAGMA secure_delete = OFF')
    for statement in schema:
        db.execute(statement)
    if stories:
        db.executemany('INSERT INTO marvin_stories (story_id, story_date_created, story_date_updated, story_type, '
                       'story_feed_types_blob, story_note, auth_story_shared, story_audience, story_likes_blob, '
                       'story_blob, transaction_external_id) VALUES (?,?,?,?,?,?,?,?,?,?,?)', stories)
    for cid, owner, text in comments:
        db.execute('INSERT INTO comments (comment_id, comment_message, created_time, comment_story_owner, '
                   'comment_mentions, comment_user_blob) VALUES (?,?,?,?,?,?)',
                   (cid, text, '2026-01-02T03:10:00.123456', owner, '[]', json.dumps(user('bob-b', '22'))))
    if any('table_person' in s for s in schema):
        db.execute("INSERT INTO table_person (fullname, username, external_id, friend_status, is_top_friend, "
                   "blocked, idenity_type) VALUES ('Carol Example', 'carol-c', '33', 'friend', 1, 0, 'PERSONAL')")
        db.execute("INSERT INTO transaction_search_query (position, query) VALUES (0, 'pizza')")
    for sid in deleted_stories:
        db.execute('DELETE FROM marvin_stories WHERE story_id = ?', (sid,))
    for cid in deleted_comments:
        db.execute('DELETE FROM comments WHERE comment_id = ?', (cid,))
    db.commit()
    db.close()
    mp = sqlite3.connect(folder / 'databases' / 'mparticle.db')
    mp.execute(MP_SCHEMA)
    mp.execute("INSERT INTO attributes (attribute_key, attribute_value, is_list, created_time, mp_id) "
               "VALUES ('$FirstName', 'Alice', 0, 1_767_323_045_123, -5)")
    mp.commit()
    mp.close()


class Seeker:
    def __init__(self, root):
        self.root = root

    def search(self, pattern):
        return [str(p) for p in self.root.rglob('*') if p.is_file()
                and pathlib.PurePath(str(p).replace('\\', '/')).match(pattern)]


class Context:
    def __init__(self, root):
        self.root = root
        self.found = sorted(str(p) for p in root.rglob('*') if p.is_file())

    def get_files_found(self):
        return self.found

    def get_seeker(self):
        return Seeker(self.root)

    @staticmethod
    def get_relative_path(path):
        return path


def run(root, key):
    headers, rows, _ = getattr(venmo, key).__wrapped__(Context(root))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    for r in rows:
        assert len(r) == len(names), (key, len(r), len(names))
    return [dict(zip(names, r)) for r in rows]


class TestVenmo(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)

    def test_rows(self):
        build(self.root / 'data/data' / PKG, [story(1, 'lunch', [user('carol-c', '33')])],
              [('c1', 'st1', 'thanks'), ('c2', 'st1', 'welcome'), ('c3', 'st404', 'orphan')])
        pay = run(self.root, 'venmo_payments')
        self.assertEqual(len(pay), 1)
        row = pay[0]
        self.assertEqual((row['Action'], row['Amount'], row['Actor Username'], row['Target Username'], row['Note'],
                          row['Audience'], row['Likes'], row['Liked By'], row['Comments'], row['Payment ID']),
                         ('pay', '7.25', 'alice-a', 'bob-b', 'lunch', 'friends', 1, 'carol-c', 2, 'pay1'))
        self.assertEqual((row['Story Created'].hour, row['Payment Completed'].second,
                          row['Payment Created'].utcoffset().total_seconds()), (3, 6, 0))
        com = {c['Comment']: c for c in run(self.root, 'venmo_comments')}
        self.assertEqual(sorted(com), ['orphan', 'thanks', 'welcome'])
        self.assertEqual((com['thanks']['Payment Note'], com['thanks']['Author ID'],
                          com['thanks']['Created'].microsecond), ('lunch', '22', 123456))
        self.assertEqual((com['orphan']['Story ID'], com['orphan']['Payment Note']), ('st404', ''))
        self.assertEqual(pay[0]['Comments'], 2)
        people = run(self.root, 'venmo_people')
        self.assertEqual((people[0]['Username'], people[0]['Friend Status']), ('carol-c', 'friend'))
        self.assertEqual(run(self.root, 'venmo_search_queries')[0]['Query'], 'pizza')
        attr = run(self.root, 'venmo_mparticle_attributes')[0]
        self.assertEqual((attr['Key'], attr['Created'].year, attr['Created'].microsecond),
                         ('$FirstName', 2026, 123_000))
        # LEXIS columns after the public ones (patches/venmo.diff)
        self.assertTrue({'User ID', 'Phones (as stored)', 'E-mails (as stored)', 'Address Book ID',
                         'Last Accessed (as stored)'} <= set(people[0]))
        self.assertIn('mParticle ID', attr)
        self.assertTrue(row['Source File'].endswith('venmo.sqlite'))

    def test_wrapper_finds_the_entry_and_file(self):
        func = getattr(venmo, 'venmo_payments').__wrapped__
        self.assertEqual(func.__globals__['__artifacts_v2__']['venmo_payments']['name'], 'Venmo - Payments')
        self.assertEqual(inspect.getfile(func), venmo.__file__)

    def test_one_store_per_android_user(self):
        build(self.root / 'data/data' / PKG, [story(1, 'a'), story(2, 'b')])
        shutil.copytree(self.root / 'data/data' / PKG, self.root / 'data/user/0' / PKG)
        build(self.root / 'data/user/10' / PKG, [story(3, 'c')])
        self.assertEqual(len(run(self.root, 'venmo_payments')), 2 + 1)

    def test_deleted_story_carved(self):
        build(self.root / 'data/data' / PKG, [story(i, 'note number %d ' % i * 8) for i in (1, 2, 3)],
              deleted_stories=['st2'])
        carved = [r for r in run(self.root, 'venmo_payments') if r['Record Status'] == 'Deleted']
        self.assertEqual([r['Story ID'] for r in carved], ['st2'])

    def test_deleted_comment_carved(self):
        build(self.root / 'data/data' / PKG, [story(1, 'lunch')],
              [(f'c{i}', 'st1', 'comment text number %d ' % i * 8) for i in (1, 2, 3)], deleted_comments=['c2'])
        carved = [r for r in run(self.root, 'venmo_comments') if r['Record Status'] == 'Deleted']
        self.assertEqual([r['Comment ID'] for r in carved], ['c2'])

    def test_older_schema(self):
        old = (SCHEMA[1].replace(', transaction_external_id TEXT', ''),)
        folder = self.root / 'data/data' / PKG / 'databases'
        folder.mkdir(parents=True)
        db = sqlite3.connect(folder / 'venmo.sqlite')
        db.execute(old[0])
        db.execute("INSERT INTO marvin_stories (story_id, story_note, story_blob) VALUES ('s9', 'n', '{}')")
        db.commit()
        db.close()
        pay = run(self.root, 'venmo_payments')
        self.assertEqual((pay[0]['Story ID'], pay[0]['Note'], pay[0]['Comments']), ('s9', 'n', ''))
        self.assertEqual(run(self.root, 'venmo_comments'), [])
        self.assertEqual(run(self.root, 'venmo_search_queries'), [])


if __name__ == '__main__':
    unittest.main()
