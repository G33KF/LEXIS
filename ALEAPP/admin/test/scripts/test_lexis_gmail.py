"""LEXIS_Gmail (the public gmailEmails with patches/gmailEmails.diff): the public columns first with their values, then
Folder and Read from the public Labels, To (every field 1 entry) and Field 3 Addresses; the public module's other Gmail
artifacts still run. The tables are the real store's schema; every value is invented."""
import pathlib
import sqlite3
import sys
import tempfile
import unittest
import zlib

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.artifacts import gmailEmails as public  # pylint: disable=wrong-import-position
from scripts.lexis_artifacts import LEXIS_Gmail as lexis  # pylint: disable=wrong-import-position


def _varint(n):
    out = b''
    while True:
        byte = n & 0x7F
        n >>= 7
        out += bytes([byte | (0x80 if n else 0)])
        if not n:
            return out


def pb(*fields):
    """Protobuf bytes from (field number, value): int as varint, bytes/str as length-delimited."""
    out = b''
    for number, value in fields:
        if isinstance(value, int):
            out += _varint(number << 3) + _varint(value)
        else:
            data = value.encode() if isinstance(value, str) else value
            out += _varint(number << 3 | 2) + _varint(len(data)) + data
    return out


def zipped(data):
    return b'\x01' + zlib.compress(data)


def addr(address, name=None):
    return pb((1, 1), (2, address), *([(3, name)] if name else []))


class Context:
    def __init__(self, files):
        self.files = [str(f) for f in files]

    def get_files_found(self):
        return self.files

    @staticmethod
    def get_relative_path(path):
        return path


class TestGmail(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        self.root = pathlib.Path(self.tmp.name) / 'data/data/com.google.android.gm'
        (self.root / 'databases').mkdir(parents=True)

    def tearDown(self):
        self.tmp.cleanup()

    def store(self, messages, summaries):
        """A bigTopDataDB with the message and attachment tables of the real store (the public module reads them with
        select * and fixed column positions)."""
        path = self.root / 'databases/bigTopDataDB.123'
        db = sqlite3.connect(path)
        db.execute('CREATE TABLE items (row_id INTEGER PRIMARY KEY, item_summary_proto BLOB)')
        db.execute('CREATE TABLE item_messages(row_id INTEGER PRIMARY KEY AUTOINCREMENT, server_perm_id TEXT, '
                   'items_row_id INTEGER, message_proto BLOB, zipped_message_proto BLOB, is_missing_details INTEGER, '
                   'write_sequence_id INTEGER, message_details_external_storage_id TEXT, is_invalidated INTEGER, '
                   'legacy_storage_id INTEGER)')
        db.execute('CREATE TABLE item_message_attachments(row_id INTEGER PRIMARY KEY AUTOINCREMENT, '
                   'item_messages_row_id INTEGER, is_synced INTEGER, attachment_url TEXT, attachment_cache_key TEXT, '
                   'attachment_file_name TEXT, attachment_hash TEXT, message_synced_time_ms INTEGER)')
        db.executemany('INSERT INTO items (item_summary_proto) VALUES (?)', [(zipped(s),) for s in summaries])
        db.executemany('INSERT INTO item_messages (server_perm_id, items_row_id, zipped_message_proto) VALUES (?, 1, ?)',
                       [(i, zipped(m) if m is not None else None) for i, m in messages])
        db.commit()
        db.close()
        return path

    def run_module(self, with_headers=False, module=lexis):
        headers, rows, sources = module.gmailEmails.__wrapped__(Context(sorted(self.root.rglob('*'))))
        names = [h if isinstance(h, str) else h[0] for h in headers]
        if with_headers:
            return names
        return [dict(zip(names, r)) for r in rows], sources

    def test_sender_recipients_and_folder(self):
        received = pb((1, addr('me@example.org', 'Me')), (1, addr('two@example.org')), (2, addr('cc@example.org', 'Cc Person')),
                      (3, addr('bcc@example.org')), (4, addr('reply@example.org', 'News')), (5, 'Hello'),
                      (6, pb((2, pb((3, pb((2, '<p>Hi <a href="https://e.org">there</a></p>'))))))),
                      (11, pb((8, 'news.org'), (9, 'news.org'), (15, 'News Sender'), (17, 'sender@example.org'))),
                      (17, 1_700_000_000_000))
        sent = pb((1, addr('friend@example.org', 'Friend')), (5, 'Re: Hello'), (11, pb((17, 'me@example.org'))), (17, 1_700_000_100_000))
        summary = pb((2, pb((1, 'msg-a'), (2, addr('sender@example.org', 'News Sender')), (4, '^all'), (4, '^i'), (4, '^u'))),
                     (2, pb((1, 'msg-b'), (2, addr('me@example.org', 'Me')), (4, '^all'), (4, '^f'))))
        self.store([('msg-a', received), ('msg-b', sent), ('msg-c', None)], [summary])
        rows, sources = self.run_module()
        self.assertEqual(len(rows), 2)              # no stored proto: not reported, as the standard module
        a, b = rows
        self.assertEqual((a['Thread Sender'], a['Thread Sender Name'], a['Field 4 Addresses']),
                         ('sender@example.org', 'News Sender', 'News <reply@example.org>'))
        # the public columns keep the public module's values and order
        public_rows, _ = self.run_module(module=public)
        self.assertEqual([list(r.values())[:len(p)] for r, p in zip(rows, public_rows)],
                         [list(r.values()) for r in public_rows])
        self.assertEqual(a['To'], 'Me <me@example.org>\ntwo@example.org')     # both entries, read as text
        self.assertEqual((a['Field 2 Addresses'], a['Field 3 Addresses']), ('Cc Person <cc@example.org>', 'bcc@example.org'))
        self.assertEqual((a['Folder'], a['Labels'], a['Read']), ('Inbox', '^all ^i ^u', 'No'))
        self.assertEqual((a['Subject Line'], a['Message'], a['Links']), ('Hello', 'Hi there [1]', '[1] https://e.org'))
        self.assertEqual((a['Mailed By'], a['Signed by']), ('news.org', 'news.org'))
        self.assertEqual((b['Thread Sender'], b['Folder'], b['Read'], b['Field 4 Addresses']), ('me@example.org', 'Sent', 'Yes', ''))
        self.assertEqual((b['To'], b['Field 3 Addresses']), ('Friend <friend@example.org>', ''))
        self.assertTrue(sources.endswith('bigTopDataDB.123'))

    def test_without_summary_entry_no_folder_or_read(self):
        message = pb((1, addr('me@example.org')), (5, 'S'), (11, pb((17, 'a@example.org'))), (17, 1_700_000_000_000))
        self.store([('msg-a', message)], [pb((2, pb((1, 'other'))))])
        (row,), _ = self.run_module()
        self.assertEqual((row['Reply To'], row['Thread Sender'], row['Folder'], row['Labels'], row['Read'], row['To']),
                         ('a@example.org', '', '', '', '', 'me@example.org'))

    def test_standard_columns_come_first_in_its_order(self):
        self.store([], [])
        self.assertEqual(self.run_module(with_headers=True),
                         ['Timestamp', 'Account', 'Account ID', 'Email ID', 'Message', 'Links', 'Attachment',
                          'Attachment Name', 'Recipient', 'Recipient Name', 'Reply To', 'Reply To Name',
                          'Subject Line', 'Mailed By', 'Signed by', 'Field 2 Addresses', 'Field 4 Addresses',
                          'Thread Sender', 'Thread Sender Name', 'Labels', 'Message ID', 'In Reply To ID', 'Android User',
                          'Folder', 'Read', 'To',
                          'Field 3 Addresses', 'Source File'])

    def test_extension_applied(self):
        self.assertTrue(lexis.base.lexis_applied)

    def test_other_gmail_artifacts_still_published(self):
        self.assertIn('gmailLabels', lexis.__artifacts_v2__)
        self.assertIn('gmailDownloadRequests', lexis.__artifacts_v2__)
        self.assertIn('@G33KF, Claude', lexis.__artifacts_v2__['gmailEmails']['author'])
        self.assertEqual(lexis.__artifacts_v2__['gmailEmails']['name'], 'Gmail - App Emails')


if __name__ == '__main__':
    unittest.main()
