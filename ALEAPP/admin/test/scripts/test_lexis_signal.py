"""LEXIS_Signal adds to the public Signal - Messages (patches/signalAndroid.diff) the edit history and, after the
public columns, the people named in Signal's own order (contact name first), and lists message edits and stories."""
import pathlib
import sqlite3
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_Signal as lexis  # pylint: disable=wrong-import-position

MODERN = '''
CREATE TABLE recipient (_id INTEGER PRIMARY KEY, e164 TEXT, profile_joined_name TEXT, system_joined_name TEXT,
    username TEXT);
CREATE TABLE message (_id INTEGER PRIMARY KEY, date_sent INTEGER, date_received INTEGER, thread_id INTEGER,
    type INTEGER, body TEXT, from_recipient_id INTEGER, to_recipient_id INTEGER, read INTEGER,
    remote_deleted INTEGER, view_once INTEGER, quote_id INTEGER, quote_author INTEGER, quote_body TEXT,
    quote_missing INTEGER, expires_in INTEGER, latest_revision_id INTEGER, original_message_id INTEGER,
    revision_number INTEGER, deleted_by INTEGER, mentions_self INTEGER, story_type INTEGER,
    parent_story_id INTEGER, story_archived INTEGER);
CREATE TABLE mention (_id INTEGER PRIMARY KEY, thread_id INTEGER, message_id INTEGER, recipient_id INTEGER,
    range_start INTEGER, range_length INTEGER);
'''
LEGACY = '''
CREATE TABLE recipient (_id INTEGER PRIMARY KEY, phone TEXT, profile_joined_name TEXT, system_display_name TEXT,
    username TEXT);
CREATE TABLE message (_id INTEGER PRIMARY KEY, date_sent INTEGER, date_received INTEGER, thread_id INTEGER,
    type INTEGER, body TEXT, from_recipient_id INTEGER, to_recipient_id INTEGER, read INTEGER,
    remote_deleted INTEGER, view_once INTEGER, quote_id INTEGER, quote_author INTEGER, quote_body TEXT,
    quote_missing INTEGER, expires_in INTEGER);
'''
IN, OUT = 20, 23   # MessageTypes base types: incoming, sent


def build(folder, legacy=False):
    path = pathlib.Path(folder) / 'data/data/org.thoughtcrime.securesms/databases/signal.db'
    path.parent.mkdir(parents=True)
    db = sqlite3.connect(path)
    db.executescript(LEGACY if legacy else MODERN)
    db.executemany('INSERT INTO recipient VALUES (?, ?, ?, ?, NULL)',
                   [(1, '+15550000001', 'Me', None), (2, '+15550000002', 'Alice', 'Alice Book'),
                    (3, '+15550000003', None, 'Bob')])
    rows = [  # _id, date_sent, type, body, from
        (1, 1000, IN, 'first draft', 2), (2, 2000, IN, 'second draft', 2), (3, 3000, IN, 'final text', 2),
        (4, 4000, IN, None, 2), (5, 5000, OUT, 'hi @Alice @Bob', 1), (6, 6000, IN, 'my story', 2),
        (7, 7000, OUT, 'nice story', 1), (8, 8000, OUT, 'love it', 1)]
    for _id, sent, kind, body, sender in rows:
        db.execute('INSERT INTO message (_id, date_sent, date_received, thread_id, type, body, from_recipient_id, '
                   'to_recipient_id, read, remote_deleted, view_once, quote_id, quote_missing, expires_in) '
                   'VALUES (?, ?, ?, 1, ?, ?, ?, 1, 1, 0, 0, 0, 0, 0)', (_id, sent, sent, kind, body, sender))
    if not legacy:
        db.executescript('''
            UPDATE message SET latest_revision_id = 3, original_message_id = 1, revision_number = 0 WHERE _id = 1;
            UPDATE message SET latest_revision_id = 3, original_message_id = 1, revision_number = 1 WHERE _id = 2;
            UPDATE message SET original_message_id = 1, revision_number = 2 WHERE _id = 3;
            UPDATE message SET deleted_by = 2 WHERE _id = 4;
            UPDATE message SET mentions_self = 0, story_type = 0, parent_story_id = 0;
            UPDATE message SET mentions_self = 1 WHERE _id = 5;
            UPDATE message SET story_type = 1, story_archived = 1 WHERE _id = 6;
            UPDATE message SET parent_story_id = 6 WHERE _id = 7;
            UPDATE message SET parent_story_id = -6 WHERE _id = 8;
            INSERT INTO mention VALUES (1, 1, 5, 2, 3, 1), (2, 1, 5, 3, 10, 1);''')
    db.commit()
    db.close()
    return path


class Context:
    def __init__(self, root, files):
        self.root, self.files = root, [str(f) for f in files]

    def get_files_found(self):
        return self.files

    def get_relative_path(self, path):
        return str(pathlib.Path(path).relative_to(self.root)).replace('\\', '/')


NAME_HEADERS = ['Sender (Contact Name First)', 'Recipient (Contact Name First)', 'Conversation (Contact Name First)',
                'Quoted Author (Contact Name First)']


class TestSignal(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        self.root = pathlib.Path(self.tmp.name)

    def tearDown(self):
        self.tmp.cleanup()

    def table(self, name, legacy=False, sql=''):
        root = pathlib.Path(tempfile.mkdtemp(dir=self.root))   # one extraction per call
        path = build(root, legacy)
        if sql:   # a variant of the fixture
            db = sqlite3.connect(path)
            db.executescript(sql)
            db.commit()
            db.close()
        with patch.object(lexis.sig, '_decrypted_database', return_value=str(path)), \
                patch.object(lexis.sig, 'logfunc'), patch.object(lexis, 'logfunc'):
            headers, rows, _ = getattr(lexis, name).__wrapped__(Context(root, [path]))
        names = [h if isinstance(h, str) else h[0] for h in headers]
        if 'Message ID' not in names:  # calls, groups, contacts
            return names, [dict(zip(names, r)) for r in rows]
        return names, {r[names.index('Message ID')]: dict(zip(names, r)) for r in rows}

    def test_message_columns(self):
        names, rows = self.table('get_signalMessages')
        self.assertEqual(names[names.index('Mentions Me') + 1:], [*lexis.cols.EXTRA_HEADERS, *NAME_HEADERS])
        # public columns keep upstream's profile name first; the added columns put the contact name first
        self.assertEqual((rows[1]['Sender'], rows[1]['Sender (Contact Name First)']), ('Alice', 'Alice Book'))
        self.assertEqual(rows[1]['Latest Revision ID'], 3)       # the public module reports the chain and stories
        self.assertEqual(rows[3]['Original Message ID'], 1)
        self.assertEqual(rows[4]['Deleted By'], 'Alice')
        self.assertEqual((rows[5]['Mentions'], rows[5]['Mentions Me']), ('Alice, Bob', 'Yes'))
        self.assertNotEqual(rows[6]['Story Type'], '')
        self.assertNotEqual(rows[7]['Parent Story ID'], '')
        self.assertEqual(rows[7]['Message'], 'nice story')       # standard columns untouched

    def test_legacy_schema_leaves_columns_blank(self):
        _, rows = self.table('get_signalMessages', legacy=True)
        self.assertEqual(len(rows), 8)
        self.assertTrue(all(r[h] == '' for r in rows.values() for h in lexis.cols.EXTRA_HEADERS))
        self.assertEqual(self.table('get_signalMessageEdits', legacy=True)[1], {})
        self.assertEqual(self.table('get_signalStories', legacy=True)[1], {})

    def test_revisions_marked(self):
        # spec 2026-11-03 §3.3: older revisions are Earlier version, the latest one carries Edited At and
        # the older texts in revision order; unedited messages leave the three columns empty
        _, rows = self.table('get_signalMessages')
        for row_id in (1, 2):
            self.assertEqual((rows[row_id]['Record Status'], rows[row_id]['Edited At'],
                              rows[row_id]['Edit History']), ('Earlier version', '', ''))
        self.assertEqual((rows[3]['Record Status'], rows[3]['Edited At']), ('', 'Yes'))
        self.assertEqual(rows[3]['Edit History'].split('\n'), [
            'Earlier Message (revision 0 kept by the app as message 1, reliability not applicable, live row): '
            'first draft',
            'Earlier Message (revision 1 kept by the app as message 2, reliability not applicable, live row): '
            'second draft'])
        for row_id in range(4, 9):
            self.assertEqual([rows[row_id][h] for h in ('Record Status', 'Edited At', 'Edit History')], ['', '', ''])
        self.assertNotIn('Recovered Via', rows[1])   # live rows of the database, nothing recovered

    def test_history_in_revision_order(self):
        # _id order opposite to revision_number order; a NULL body and a multi-line body
        _, rows = self.table('get_signalMessages', sql='''
            UPDATE message SET revision_number = 1, body = 'line one' || char(10) || 'line two' WHERE _id = 1;
            UPDATE message SET revision_number = 0, body = NULL WHERE _id = 2;''')
        self.assertEqual(rows[3]['Edit History'].split('\n'), [
            'Earlier Message (revision 0 kept by the app as message 2, reliability not applicable, live row): ',
            'Earlier Message (revision 1 kept by the app as message 1, reliability not applicable, live row): '
            'line one line two'])

    def test_edited_without_older_rows(self):
        # the latest row's original_message_id proves the edit when the older revisions are gone
        _, rows = self.table('get_signalMessages', sql='DELETE FROM message WHERE _id IN (1, 2);')
        self.assertEqual((rows[3]['Record Status'], rows[3]['Edited At'], rows[3]['Edit History']), ('', 'Yes', ''))

    def test_history_without_revision_number(self):
        # no revision_number: the history falls back to _id order and the other columns stay filled
        _, rows = self.table('get_signalMessages', sql='ALTER TABLE message DROP COLUMN revision_number;')
        self.assertEqual(rows[3]['Edit History'].split('\n'), [
            'Earlier Message (kept by the app as message 1, reliability not applicable, live row): first draft',
            'Earlier Message (kept by the app as message 2, reliability not applicable, live row): second draft'])
        self.assertEqual((rows[4]['Deleted By'], rows[5]['Mentions']), ('Alice', 'Alice, Bob'))

    def test_edits(self):
        _, rows = self.table('get_signalMessageEdits')
        self.assertEqual(sorted((r['Message ID'], r['Revision'], r['Current'], r['Message']) for r in rows.values()),
                         [(1, 0, 'No', 'first draft'), (2, 1, 'No', 'second draft'), (3, 2, 'Yes', 'final text')])
        self.assertTrue(all(r['Original Message ID'] == 1 and r['Sender'] == 'Alice Book' for r in rows.values()))

    def test_stories(self):
        _, rows = self.table('get_signalStories')
        self.assertEqual(list(rows), [6])
        self.assertEqual((rows[6]['Sender'], rows[6]['Archived'], rows[6]['Replies'], rows[6]['Direction']),
                         ('Alice Book', 'Yes', 2, 'Incoming'))

    def test_registered(self):
        for key in ('get_signalMessages', 'get_signalMessageEdits', 'get_signalStories'):
            self.assertIn(key, lexis.__artifacts_v2__)
            self.assertEqual(getattr(lexis, key).__name__, key)

    def test_contact_name_before_profile_name(self):
        """Signal's own order (Recipient.kt getNameFromLocalData): the address book name, then the profile name."""
        self.assertEqual(lexis.sig._signal_name('Profile', 'Contact', '+1', 'user'), 'Contact')  # pylint: disable=protected-access
        self.assertEqual(lexis.sig._signal_name('Profile', None, '+1', 'user'), 'Profile')  # pylint: disable=protected-access
        self.assertEqual(lexis.sig._signal_name(None, '', '+1', 'user'), '+1')  # pylint: disable=protected-access
        self.assertEqual(lexis.sig._display_name('Profile', 'Contact', '+1', 'user'), 'Profile')  # pylint: disable=protected-access

    def test_added_name_columns_after_the_public_ones(self):
        """Calls, Groups and Contacts keep upstream's profile name first; the added columns put the contact first."""
        sql = ('''CREATE TABLE call (_id INTEGER PRIMARY KEY, call_id INTEGER, message_id INTEGER, peer INTEGER,
                   type INTEGER, direction INTEGER, event INTEGER, timestamp INTEGER, read INTEGER,
                   deletion_timestamp INTEGER);
               INSERT INTO call VALUES (1, 11, NULL, 2, 1, 0, 1, 1000, 1, 0);
               CREATE TABLE groups (_id INTEGER PRIMARY KEY, group_id TEXT, recipient_id INTEGER, title TEXT,
                   timestamp INTEGER, active INTEGER, mms INTEGER, revision INTEGER,
                   last_force_update_timestamp INTEGER);
               INSERT INTO groups VALUES (1, 'g1', 3, 'Team', 1000, 1, 0, 1, 0);
               CREATE TABLE group_membership (_id INTEGER PRIMARY KEY, group_id TEXT, recipient_id INTEGER);
               INSERT INTO group_membership VALUES (1, 'g1', 2);''')
        for key, public, added, value in (
                ('get_signalCalls', 'Contact', 'Contact (Contact Name First)', 'Alice Book'),
                ('get_signalGroups', 'Members', 'Members (Contact Name First)', 'Alice Book'),
                ('get_signalContacts', 'Name', 'Name (Contact Name First)', 'Alice Book')):
            names, rows = self.table(key, sql=sql)
            row = next(r for r in rows if r[public] in ('Alice', 'Alice Book'))
            self.assertEqual((row[public], row[added]), ('Alice', value), key)
            self.assertGreater(names.index(added), names.index(public), key)
        names, rows = self.table('get_signalContacts', sql=sql)
        self.assertEqual(names[-2:], ['Profile Name', 'Name (Contact Name First)'])
        names, _ = self.table('get_signalAttachments', sql=sql)
        self.assertEqual(names[-1], 'Sender (Contact Name First)')


if __name__ == '__main__':
    unittest.main()
