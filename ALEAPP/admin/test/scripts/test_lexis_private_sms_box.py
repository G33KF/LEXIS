"""LEXIS_PrivateSmsBox: messages, calls and protected numbers of privatesms.db decoded, one store per Android user,
an older schema without later columns, deleted messages carved."""
import inspect
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_PrivateSmsBox as psb  # pylint: disable=wrong-import-position

PKG = 'com.privatesmsbox.calc'
BASE = 1_784_721_600_000
SMS = ('CREATE TABLE smshistory (_id INTEGER PRIMARY KEY,_number TEXT,time INTEGER NOT NULL,_text TEXT,'
       "_type INTEGER NOT NULL,_file TEXT,_error_code INTEGER NOT NULL default '-1',_star INTEGER NOT NULL default '0',"
       " _photobytes BLOB, _photothumb BLOB, _mmsct TEXT, _call_duration INTEGER NOT NULL default '0', _numberShort "
       "TEXT, _delivertime INTEGER NOT NULL default '0', _network INTEGER NOT NULL default '1', _mediasize INTEGER NOT "
       "NULL default '0', _messageid INTEGER NOT NULL default '0', _readtime INTEGER NOT NULL default '0', _sim_sub_id "
       "INTEGER NOT NULL default '-1', _composetime INTEGER NOT NULL default '0')")
OLD_SMS = ('CREATE TABLE smshistory (_id INTEGER PRIMARY KEY,_number TEXT,time INTEGER NOT NULL,_text TEXT,'
           '_type INTEGER NOT NULL)')
CALLS = ('CREATE TABLE callhistory (_id INTEGER PRIMARY KEY,_number TEXT,time INTEGER NOT NULL,'
         '_blocktype INTEGER NOT NULL,_smsblocktype INTEGER NOT NULL)')
USERS = ('CREATE TABLE usermaster (_id INTEGER PRIMARY KEY,_number TEXT,_smsblocktype INTEGER NOT NULL,'
         '_callblocktype INTEGER NOT NULL,_name TEXT,_draftmsg TEXT,_note TEXT, _photo TEXT, _photobytes BLOB, '
         "_rington TEXT, _psbnetstatus INTEGER NOT NULL default '0')")


def store(folder, messages, deleted=(), sms=SMS):
    folder.mkdir(parents=True)
    db = sqlite3.connect(folder / 'privatesms.db')
    db.execute('PRAGMA secure_delete = OFF')
    for create in (sms, CALLS, USERS):
        db.execute(create)
    db.executemany('INSERT INTO smshistory (_id, _number, time, _text, _type) VALUES (?, ?, ?, ?, ?)',
                   [(i, '+1555010', BASE + i, text, 2 if i % 2 else 1) for i, text in messages])
    db.execute("INSERT INTO callhistory VALUES (1, '+1555011', ?, 1, 0)", (BASE,))
    db.execute("INSERT INTO usermaster (_id, _number, _smsblocktype, _callblocktype, _name, _note) "
               "VALUES (1, '+1555010', 1, 1, 'Alice Example', 'invented note')")
    for i in deleted:
        db.execute('DELETE FROM smshistory WHERE _id = ?', (i,))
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
        self.found = sorted(str(p) for p in root.rglob('*.db'))

    def get_files_found(self):
        return self.found

    def get_seeker(self):
        return Seeker(self.root)

    @staticmethod
    def get_relative_path(path):
        return path


def run(root, key='privatesmsbox_messages'):
    headers, rows, _ = getattr(psb, key).__wrapped__(Context(root))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    return [dict(zip(names, r)) for r in rows]


class TestPrivateSmsBox(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)

    def test_rows(self):
        store(self.root / f'data/data/{PKG}/databases', [(1, 'hello there'), (2, 'second')])
        rows = {r['Row ID']: r for r in run(self.root)}
        self.assertEqual((rows[1]['Text'], rows[1]['Number'], rows[1]['Type (as stored)'], rows[1]['Time'].year,
                          rows[1]['Time (as stored)'], rows[1]['Delivered']),
                         ('hello there', '+1555010', 2, 2026, BASE + 1, ''))
        self.assertEqual(rows[1]['Network (as stored)'], 1)
        self.assertNotIn('senderColumn', psb.__artifacts_v2__['privatesmsbox_messages']['data_views']['conversation'])
        call = run(self.root, 'privatesmsbox_calls')[0]
        self.assertEqual((call['Number'], call['Call Block Type (as stored)'], call['Time'].year),
                         ('+1555011', 1, 2026))
        contact = run(self.root, 'privatesmsbox_contacts')[0]
        self.assertEqual((contact['Name'], contact['Note'], contact['Draft']), ('Alice Example', 'invented note', ''))

    def test_wrapper_finds_the_entry_and_file(self):
        for key in psb.__artifacts_v2__:
            func = getattr(psb, key).__wrapped__
            self.assertIn(key, func.__globals__['__artifacts_v2__'])
            self.assertEqual(inspect.getfile(func), psb.__file__)

    def test_one_store_per_android_user(self):
        messages = [(1, 'a' * 40), (2, 'b' * 40)]
        store(self.root / f'data/data/{PKG}/databases', messages)
        shutil.copytree(self.root / f'data/data/{PKG}', self.root / f'data/user/0/{PKG}')
        store(self.root / f'data/user/10/{PKG}/databases', messages[:1])
        self.assertEqual(len(run(self.root)), 2 + 1)

    def test_older_schema(self):
        store(self.root / f'data/data/{PKG}/databases', [(1, 'old layout')], sms=OLD_SMS)
        row = run(self.root)[0]
        self.assertEqual((row['Text'], row['Read'], row['Message ID'], row['Network (as stored)']),
                         ('old layout', '', '', ''))

    def test_deleted_message_carved(self):
        messages = [(i, f'invented message number {i} ' + 'x' * 60) for i in (1, 2, 3)]
        store(self.root / f'data/data/{PKG}/databases', messages, deleted=[2])
        carved = [r for r in run(self.root) if r['Record Status'] == 'Deleted']
        self.assertEqual([r['Text'] for r in carved], [messages[1][1]])


if __name__ == '__main__':
    unittest.main()
