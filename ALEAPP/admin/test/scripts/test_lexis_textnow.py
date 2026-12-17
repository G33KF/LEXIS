"""LEXIS_TextNow: messages, calls, contacts, conversations, group members and blocked contacts decoded; one store per
Android user; a deleted message carved; an older schema without message_source or the group tables still read.
The stores are built with the real textnow_data.db schema and invented values."""
import inspect
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_TextNow as textnow  # pylint: disable=wrong-import-position

SCHEMA = (
    "CREATE TABLE blocked_contacts (_id integer primary key autoincrement, blocked_username text unique, "
    "blocked_e164_number text unique, blocked_email text unique, blocked_contact_uri text default '', "
    "blocked_contact_display_name text default '')",
    "CREATE TABLE contacts (_id integer primary key autoincrement, global_id numeric not null unique, contact_value "
    "text not null, contact_name text, contact_type numeric not null, avatar_initials text, avatar_color text)",
    "CREATE TABLE conversations (_id integer primary key autoincrement, contact_value text not null unique, "
    "contact_type integer, contact_name text default '', message_count integer, contact_uri text default '',"
    "custom_wallpaper text default '', custom_ringtone text default '', notification_disabled integer, "
    "avatar_color text, avatar_initials text )",
    "CREATE TABLE group_members (_id integer primary key autoincrement, contact_value text not null, "
    "member_contact_value text not null, member_contact_type integer, member_display_name text not null,"
    "member_contact_uri text)",
    "CREATE TABLE groups (_id integer primary key autoincrement, contact_value text not null unique, "
    "title text default '')",
    "CREATE TABLE messages (_id integer primary key autoincrement, message_id integer unique, contact_value text not "
    "null, contact_type integer, contact_name text not null, message_direction integer, message_type integer, "
    "message_text text not null, read boolean, date numeric not null, state integer default 0, attach text default "
    "'', message_source integer default 0, all_emoji boolean )",
    "CREATE TABLE caller_id (_id integer primary key autoincrement, caller_id_number text not null unique, "
    "caller_id_name text not null, caller_id_cache_date numeric not null)",
)
OLD_MESSAGES = ("CREATE TABLE messages (_id integer primary key autoincrement, message_id integer unique, contact_value "
                "text not null, contact_type integer, contact_name text not null, message_direction integer, "
                "message_type integer, message_text text not null, read boolean, date numeric not null, state "
                "integer default 0, attach text default '')")
T0 = 1_784_721_600_000


def store(folder, messages, deleted=(), old=False):
    folder.mkdir(parents=True)
    db = sqlite3.connect(folder / 'textnow_data.db')
    db.execute('PRAGMA secure_delete = OFF')
    for sql in (SCHEMA[:3] + (OLD_MESSAGES,)) if old else SCHEMA:
        db.execute(sql)
    for i, (contact, direction, kind, text) in enumerate(messages, 1):
        db.execute('INSERT INTO messages (message_id, contact_value, contact_type, contact_name, message_direction, '
                   'message_type, message_text, read, date, state, attach) VALUES (?, ?, 2, ?, ?, ?, ?, 1, ?, 0, ?)',
                   (i * 10, contact, 'Name ' + contact, direction, kind, text, T0 + i, 'att' if i == 1 else ''))
    db.execute("INSERT INTO contacts (global_id, contact_value, contact_name, contact_type) "
               "VALUES (7, '+1555010', 'Alice Example', 2)")
    db.execute("INSERT INTO conversations (contact_value, contact_type, contact_name, message_count, "
               "notification_disabled) VALUES ('+1555010', 2, 'Alice Example', 3, 0)")
    db.execute("INSERT INTO blocked_contacts (blocked_e164_number, blocked_contact_display_name) "
               "VALUES ('+1555099', 'Spam Example')")
    if not old:
        db.execute("INSERT INTO groups (contact_value, title) VALUES ('grp1', 'Team Example')")
        db.executemany("INSERT INTO group_members (contact_value, member_contact_value, member_contact_type, "
                       "member_display_name) VALUES ('grp1', ?, 2, ?)", [('+1555011', 'Bob'), ('+1555012', 'Carol')])
        db.execute("INSERT INTO caller_id (caller_id_number, caller_id_name, caller_id_cache_date) "
                   "VALUES ('+1555013', 'Dan Example', 1_784_721_600)")
    for i in deleted:
        db.execute('DELETE FROM messages WHERE _id = ?', (i,))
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
        self.found = sorted(str(p) for p in root.rglob('*') if p.name == 'textnow_data.db' or p.suffix == '.xml')

    def get_files_found(self):
        return self.found

    def get_seeker(self):
        return Seeker(self.root)

    @staticmethod
    def get_relative_path(path):
        return path


def run(root, key='get_textnow_messages'):
    headers, rows, _ = getattr(textnow, key).__wrapped__(Context(root))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    for row in rows:
        assert len(row) == len(names), (key, len(row), len(names))
    return [dict(zip(names, r)) for r in rows]


MESSAGES = [('+1555010', 1, 1, 'hello there'), ('+1555010', 2, 1, 'hi back'), ('grp1', 2, 1, 'to the group'),
            ('+1555010', 2, 100, '42')]


class TestTextNow(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)
        self.base = self.root / 'data/data/com.enflick.android.TextNow/databases'

    def test_rows(self):
        store(self.base, MESSAGES)
        rows = {r['Message ID']: r for r in run(self.root)}
        self.assertEqual(sorted(rows), [10, 20, 30])
        self.assertEqual((rows[10]['Direction'], rows[10]['Direction (as stored)'], rows[10]['Message'],
                          rows[10]['Timestamp (date column)'].year, rows[10]['Attachment'], rows[10]['Contact Name']),
                         ('Incoming', 1, 'hello there', 2026, 'att', 'Name +1555010'))
        # the upstream textnow.py columns first, under its names and with its values
        self.assertEqual(list(rows[10])[:11], ['Timestamp (date column)', 'Thread ID', 'From ID', 'To ID', 'Direction',
                                               'Message', 'Read', 'Attachment', 'Message Type (as stored)', 'Message ID',
                                               'Contact Name'])
        self.assertEqual((rows[10]['From ID'], rows[10]['To ID'], rows[20]['From ID'], rows[20]['To ID']),
                         ('+1555010', None, None, '+1555010'))
        self.assertEqual(rows[20]['Direction'], 'Outgoing')
        self.assertEqual((rows[30]['Group'], rows[30]['Members']), ('Team Example', '+1555011, +1555012'))
        self.assertEqual((rows[30]['Thread ID'], rows[30]['To ID']), ('grp1', '+1555011,+1555012'))
        calls = run(self.root, 'get_textnow_call_logs')
        self.assertEqual([(c['Message Type (as stored)'], c['Message Text (as stored)']) for c in calls], [(100, '42')])
        # the upstream columns and values: End Time = date in whole seconds + message_text seconds; To ID on Outgoing
        (call,) = calls
        self.assertEqual(call['End Time (computed from message_text)'].timestamp(), (T0 + 4) // 1000 + 42)
        self.assertEqual((call['From ID'], call['To ID'], call['Call Direction']), (None, '+1555010', 'Outgoing'))
        self.assertEqual([(c['Contact Value'], c['Name (contact value when none stored)'], c['Name (as stored)'])
                          for c in run(self.root, 'get_textnow_contacts')], [('+1555010', 'Alice Example', 'Alice Example')])
        self.assertEqual([c['Message Count'] for c in run(self.root, 'textnow_conversations')], [3])
        self.assertEqual(sorted(m['Member'] for m in run(self.root, 'textnow_group_members')),
                         ['+1555011', '+1555012'])
        self.assertEqual([b['Number'] for b in run(self.root, 'textnow_blocked_contacts')], ['+1555099'])
        self.assertEqual([(c['Number'], c['Name'], c['Cache Date (as stored)'])
                          for c in run(self.root, 'textnow_caller_id')], [('+1555013', 'Dan Example', 1_784_721_600)])
        view = textnow.__artifacts_v2__['get_textnow_messages']['data_views']['conversation']
        self.assertNotIn('senderColumn', view)

    def test_wrapper_finds_the_entry_and_file(self):
        func = getattr(textnow, 'get_textnow_messages').__wrapped__
        self.assertEqual(func.__globals__['__artifacts_v2__']['get_textnow_messages']['name'], 'Text Now - Messages')
        self.assertEqual(inspect.getfile(func), textnow.__file__)

    def test_one_store_per_android_user(self):
        store(self.base, MESSAGES)
        shutil.copytree(self.root / 'data/data/com.enflick.android.TextNow',
                        self.root / 'data/user/0/com.enflick.android.TextNow')
        store(self.root / 'data/user/10/com.enflick.android.TextNow/databases', MESSAGES[:1])
        self.assertEqual(len(run(self.root)), 3 + 1)

    def test_deleted_message_carved(self):
        long = [('+1555010', 1, 1, 'kept message ' + 'x' * 60), ('+1555010', 2, 1, 'gone message ' + 'y' * 60),
                ('+1555010', 1, 1, 'third message ' + 'z' * 60)]
        store(self.base, long, deleted=[2])
        carved = [r for r in run(self.root) if r['Record Status'] == 'Deleted']
        self.assertEqual([r['Message'] for r in carved], ['gone message ' + 'y' * 60])

    def test_conversation_files(self):
        prefs = self.root / 'data/data/com.enflick.android.TextNow/shared_prefs'
        prefs.mkdir(parents=True)
        (prefs / 'convo_+1555010.xml').write_text(
            "<?xml version='1.0' encoding='utf-8' standalone='yes' ?>\n<map>\n"
            '    <long name="earliest_message_id_+1555010" value="123" />\n</map>\n', encoding='utf-8')
        (prefs / 'convo_x@example.org.xml').write_text(
            '<map><string name="draft">hi</string></map>', encoding='utf-8')
        (prefs / 'convo_broken.xml').write_text('<map>', encoding='utf-8')
        shutil.copytree(self.root / 'data/data/com.enflick.android.TextNow',
                        self.root / 'data/user/0/com.enflick.android.TextNow')
        rows = {r['Contact']: r for r in run(self.root, 'textnow_conversation_files')}
        self.assertEqual(sorted(rows), ['+1555010', 'x@example.org'])
        self.assertEqual((rows['+1555010']['Earliest Message ID (as stored)'], rows['+1555010']['Other Entries']),
                         ('123', ''))
        self.assertEqual((rows['x@example.org']['Earliest Message ID (as stored)'],
                          rows['x@example.org']['Other Entries']), ('', 'draft=hi'))

    def test_older_schema(self):
        store(self.base, MESSAGES, old=True)
        rows = run(self.root)
        self.assertEqual(len(rows), 3)
        self.assertEqual({r['Source (as stored)'] for r in rows}, {''})
        self.assertEqual({r['Group'] for r in rows}, {''})
        self.assertEqual(run(self.root, 'textnow_group_members'), [])
        self.assertEqual(run(self.root, 'textnow_caller_id'), [])

    def test_null_type_and_null_date_kept(self):
        """A NULL message_type is a message (NOT IN dropped it); a NULL date an empty time, not a failed artifact."""
        store(self.base, MESSAGES)
        db = sqlite3.connect(self.base / 'textnow_data.db')
        db.execute('CREATE TABLE m2 AS SELECT * FROM messages')  # a copy of the rows without NOT NULL on date
        db.execute('DROP TABLE messages')
        db.execute('ALTER TABLE m2 RENAME TO messages')
        db.execute('UPDATE messages SET message_type = NULL, date = NULL WHERE message_id = 20')
        db.execute('UPDATE messages SET date = NULL WHERE message_id = 40')
        db.commit()
        db.execute('VACUUM')  # no freed page of the dropped table left to carve
        db.close()
        self.assertTrue(textnow.base.lexis_applied)  # patches/textnow.diff applies to the live public file
        rows = {r['Message ID']: r for r in run(self.root)}
        self.assertEqual((sorted(rows), rows[20]['Timestamp (date column)'], rows[20]['Message Type (as stored)']),
                         ([10, 20, 30], '', None))
        (call,) = run(self.root, 'get_textnow_call_logs')
        self.assertEqual((call['Time (date column)'], call['Message Text (as stored)']), ('', '42'))


if __name__ == '__main__':
    unittest.main()
