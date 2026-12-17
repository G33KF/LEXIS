"""LEXIS_HonorEmail: the public Android Email messages with the LEXIS columns (body from the same user's store, once per
Android user, deleted ones carved), the public recipients, and the LEXIS HONOR Email accounts."""
import fnmatch
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_HonorEmail as email  # pylint: disable=wrong-import-position

PUBLIC_HEADERS = (('Timestamp (UTC)', 'datetime'), 'Android User', 'App', 'Account', 'Mailbox', 'Mailbox Type', 'From',
                  'To', 'CC', 'BCC', 'Reply-To', 'Subject', 'Body Text', 'HTML Body (as text)', 'HTML Links',
                  'Attachments', 'Read (flagRead)', 'Favorite (flagFavorite)', 'Load State', 'Message-ID', 'Server ID',
                  'Message Row ID')

PROVIDER = '''
CREATE TABLE Message (_id integer primary key autoincrement, syncServerTimeStamp integer, timeStamp integer, subject text,
  flagRead integer, flagLoaded integer, flagFavorite integer, messageId text, mailboxKey integer, accountKey integer,
  fromList text, toList text, ccList text, bccList text, replyToList text, snippet text);
CREATE TABLE Attachment (_id integer primary key autoincrement, fileName text, mimeType text, size integer, messageKey integer);
CREATE TABLE Mailbox (_id integer primary key autoincrement, displayName text, accountKey integer, type integer);
CREATE TABLE HostAuth (_id integer primary key autoincrement, protocol text, address text, port integer, login text,
  password text, accountKey integer);
CREATE TABLE Account (_id integer primary key autoincrement, displayName text, emailAddress text, senderName text,
  hostAuthKeyRecv integer, hostAuthKeySend integer, protocolVersion text);
INSERT INTO Account VALUES (1, 'Me', 'me@example.org', 'Me Sender', 1, 2, NULL);
INSERT INTO HostAuth VALUES (1, 'imap', 'imap.example.org', 993, 'me@example.org', 'secret', 1),
                            (2, 'smtp', 'smtp.example.org', 465, 'me@example.org', '', 1);
INSERT INTO Mailbox VALUES (1, 'Inbox', 1, 0), (2, 'Trash', 1, 6);
'''
BODY = 'CREATE TABLE Body (_id integer primary key autoincrement, messageKey integer, htmlContent text, textContent text);'
RECIPIENTS = 'CREATE TABLE RecipientAddress (_id INTEGER PRIMARY KEY, name TEXT, address TEXT, count INTEGER DEFAULT 1, lastUseTimestamp LONG, accountKey INTEGER, office TEXT);'


def message(db, body, n, mailbox=1):
    db.execute('INSERT INTO Message VALUES (?, ?, ?, ?, 1, 1, 0, ?, ?, 1, ?, ?, ?, NULL, NULL, ?)',
               (n, 1784721600000 + n, 1784721600000 + n * 1000, f'subject {n} ' * 8, f'<id{n}@example.org>', mailbox,
                f'a{n}@example.org\x02Alice {n}', f'me@example.org\x02Me\x01b{n}@example.org', '', f'snippet {n} ' * 8))
    body.execute('INSERT INTO Body VALUES (?, ?, ?, NULL)', (n, n, f'<p>hello <b>{n}</b></p>' + f'<p>line {n}</p>' * 20))


def store(folder, ids, deleted=()):
    folder.mkdir(parents=True)
    db, body = sqlite3.connect(folder / 'EmailProvider.db'), sqlite3.connect(folder / 'EmailProviderBody.db')
    for c in (db, body):
        c.execute('PRAGMA secure_delete = OFF')
    db.executescript(PROVIDER)
    body.executescript(BODY)
    for n in ids:
        message(db, body, n)
    db.execute("INSERT INTO Attachment VALUES (1, 'a.pdf', 'application/pdf', 1234, ?)", (ids[0],))
    for n in deleted:
        db.execute('DELETE FROM Message WHERE _id = ?', (n,))
        body.execute('DELETE FROM Body WHERE messageKey = ?', (n,))
    for c in (db, body):
        c.commit()
        c.close()
    recipients = sqlite3.connect(folder / 'RecipientAddressProvider.db')
    recipients.executescript(RECIPIENTS)
    recipients.execute("INSERT INTO RecipientAddress VALUES (1, 'Bob', 'bob@example.org', 3, 1784721600000, NULL, NULL)")
    recipients.commit()
    recipients.close()


class Context:
    def __init__(self, found):
        self.files = found

    def get_files_found(self):
        return self.files

    @staticmethod
    def get_relative_path(path):
        return path


def files(root):
    return sorted(str(p) for p in root.rglob('*.db'))


class TestHonorEmail(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)

    def run_messages(self):
        return email.androidEmailMessages.__wrapped__(Context(files(self.root)))

    def test_message_with_body_addresses_and_attachment(self):
        store(self.root / 'data/data/com.hihonor.email/databases', [1, 2])
        headers, rows, source = self.run_messages()
        names = [h[0] if isinstance(h, tuple) else h for h in headers]
        self.assertEqual(len(rows), 2)
        row = dict(zip(names, rows[0]))
        self.assertEqual(row['From'], 'Alice 1 <a1@example.org>')
        self.assertEqual(row['To'], 'Me <me@example.org>; b1@example.org')
        self.assertIn('line 1', row['HTML Body (as text)'])
        self.assertEqual(row['Account'], 'me@example.org')
        self.assertEqual((row['Mailbox'], row['Mailbox Type']), ('Inbox', '0'))
        self.assertEqual(row['Attachments'], 'a.pdf')
        self.assertEqual(row['Attachment Details'], 'a.pdf (application/pdf, 1234 bytes)')
        self.assertEqual(row['Snippet'], 'snippet 1 ' * 8)
        self.assertEqual((row['Timestamp (UTC)'].year, row['Server Timestamp (UTC)'].year), (2026, 2026))
        self.assertEqual(names[:22], [h[0] if isinstance(h, tuple) else h for h in PUBLIC_HEADERS])
        self.assertEqual(row['Record Status'], '')
        self.assertIn('EmailProviderBody.db', source)

    def test_one_store_per_android_user(self):
        store(self.root / 'data/data/com.hihonor.email/databases', [1, 2])
        shutil.copytree(self.root / 'data/data/com.hihonor.email', self.root / 'data/user/0/com.hihonor.email')
        store(self.root / 'data/user/10/com.hihonor.email/databases', [1, 2, 3])
        headers, rows, _ = self.run_messages()
        names = [h[0] if isinstance(h, tuple) else h for h in headers]
        rows = [dict(zip(names, r)) for r in rows]
        self.assertEqual(len(rows), 2 + 3)  # user 0 once, user 10 with its own extra message
        self.assertEqual(len(rows), len({(r['Android User'], r['Message-ID']) for r in rows}))
        self.assertTrue(all(r['HTML Body (as text)'] for r in rows))

    def test_deleted_message_carved_and_marked(self):
        store(self.root / 'data/data/com.hihonor.email/databases', [1, 2, 3], deleted=[2])
        headers, rows, _ = self.run_messages()
        names = [h[0] if isinstance(h, tuple) else h for h in headers]
        carved = [dict(zip(names, r)) for r in rows if r[names.index('Record Status')] == 'Deleted']
        self.assertEqual(len(carved), 1)
        self.assertEqual(carved[0]['From'], 'Alice 2 <a2@example.org>')
        self.assertEqual(carved[0]['Message-ID'], '<id2@example.org>')
        self.assertTrue(carved[0]['Message Row ID'] == 2 or carved[0]['Message Row ID'] < 0)  # negative: row id lost
        self.assertEqual(len(rows), 3)
        live = [dict(zip(names, r)) for r in rows if r[names.index('Record Status')] != 'Deleted']
        self.assertTrue(all(r['HTML Body (as text)'] for r in live))  # a carved copy keeps the live bodies

    def test_accounts_report_whether_a_password_is_stored_not_its_value(self):
        store(self.root / 'data/data/com.hihonor.email/databases', [1])
        headers, rows, _ = email.honorEmailAccounts.__wrapped__(Context(files(self.root)))
        row = dict(zip(headers, rows[0]))
        self.assertEqual((row['Receive Password Stored'], row['Send Password Stored']), ('yes', 'no'))
        self.assertNotIn('secret', [str(v) for v in rows[0]])

    def test_recipients(self):
        store(self.root / 'data/data/com.hihonor.email/databases', [1])
        _, rows, _ = getattr(email, 'androidEmailRecipients').__wrapped__(Context(files(self.root)))
        self.assertEqual(rows[0][2:5], ('Bob', 'bob@example.org', 3))

    def test_paths_name_only_the_app(self):
        paths = email.__artifacts_v2__['honorEmailAccounts']['paths']
        self.assertTrue(any(fnmatch.fnmatch('x/data/data/com.hihonor.email/databases/EmailProvider.db', p) for p in paths))
        self.assertFalse(any(fnmatch.fnmatch('x/data/data/com.other.email/databases/EmailProvider.db', p) for p in paths))


if __name__ == '__main__':
    unittest.main()
