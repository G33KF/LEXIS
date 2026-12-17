"""lexis_artifacts/base/sms.py: SMS & iMessage messages gain Chat Type from the chat's handles; LEXIS_Carved loads it.
Synthetic only."""
import pathlib
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[2]))
from scripts.lexis_artifacts.lexis_common import load_base  # noqa: E402  pylint: disable=wrong-import-position

lexis = load_base('sms', 'test_lexis_sms_base')


def _db(folder):
    path = pathlib.Path(folder) / 'private/var/mobile/Library/SMS/sms.db'
    path.parent.mkdir(parents=True)
    db = sqlite3.connect(path)
    db.executescript('''
        CREATE TABLE message (ROWID INTEGER PRIMARY KEY, date, date_read, text, service, is_from_me, is_sent,
            is_delivered, is_read, account, handle_id, attributedBody, date_delivered, guid, destination_caller_id);
        CREATE TABLE handle (ROWID INTEGER PRIMARY KEY, id);
        CREATE TABLE chat (ROWID INTEGER PRIMARY KEY, account_login, chat_identifier, display_name);
        CREATE TABLE chat_handle_join (chat_id, handle_id);
        CREATE TABLE chat_message_join (chat_id, message_id);
        CREATE TABLE message_attachment_join (message_id, attachment_id);
        CREATE TABLE attachment (ROWID INTEGER PRIMARY KEY, transfer_name, filename, created_date, mime_type,
            total_bytes);
        INSERT INTO handle VALUES (1, '+15550000001'), (2, '+15550000002');
        INSERT INTO chat VALUES (1, '', '+15550000001', ''), (2, '', 'chat123', 'Friends');
        INSERT INTO chat_handle_join VALUES (1, 1), (2, 1), (2, 2);
        INSERT INTO message (ROWID, date, text, service, is_from_me, handle_id, guid) VALUES
            (1, 700000000, 'one to one', 'SMS', 0, 1, 'g1'), (2, 700000001, 'to the group', 'iMessage', 1, 0, 'g2'),
            (3, 700000002, 'no chat', 'SMS', 0, 1, 'g3');
        INSERT INTO chat_message_join VALUES (1, 1), (2, 2);''')
    db.commit()
    db.close()
    return str(path)


class Context:
    def __init__(self, files):
        self.files = files

    def get_files_found(self):
        return self.files

    def get_report_folder(self):
        return str(pathlib.Path(self.files[0]).parent)

    @staticmethod
    def get_relative_path(path):
        return path

    @staticmethod
    def get_source_file_path(_path):
        return None


class TestChatType(unittest.TestCase):
    def test_handles_count(self):
        self.assertEqual(lexis.chat_type('+1,+2'), 'Group')
        self.assertEqual(lexis.chat_type('+1'), 'Private')
        self.assertEqual(lexis.chat_type(None), '')
        self.assertEqual(lexis.chat_type(''), '')

    def test_rows_get_the_column_after_chat_participants(self):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as folder:
            headers, rows, _ = lexis.sms.__wrapped__(Context([_db(folder)]))
        names = [h[0] if isinstance(h, tuple) else h for h in headers]
        self.assertEqual(names.index('Chat Type'), names.index('Chat Participants') + 1)
        by = {r[names.index('Message')]: r[names.index('Chat Type')] for r in rows}
        self.assertEqual(by, {'one to one': 'Private', 'to the group': 'Group', 'no chat': ''})

    def test_chat_style_wins_over_the_handle_count(self):
        """chat.style, a column of the real chat table: a group (43) left with one handle stays Group."""
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as folder:
            path = _db(folder)
            db = sqlite3.connect(path)
            db.executescript('''ALTER TABLE chat ADD COLUMN style INTEGER;
                UPDATE chat SET style = 43 WHERE ROWID = 1; UPDATE chat SET style = 45 WHERE ROWID = 2;''')
            db.commit()
            db.close()
            headers, rows, _ = lexis.sms.__wrapped__(Context([path]))
        names = [h[0] if isinstance(h, tuple) else h for h in headers]
        by = {r[names.index('Message')]: r[names.index('Chat Type')] for r in rows}
        self.assertEqual(by, {'one to one': 'Group', 'to the group': 'Private', 'no chat': ''})

    def test_carved_loads_the_lexis_copy(self):
        from scripts.lexis_artifacts import LEXIS_Carved  # pylint: disable=import-outside-toplevel
        self.assertIn('LEXIS: Chat Type', LEXIS_Carved.__artifacts_v2__['sms']['notes'])


if __name__ == '__main__':
    unittest.main()
