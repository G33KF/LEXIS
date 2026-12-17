"""lexis_artifacts/base/FacebookMessenger.py: Chats (msys_database) gains Chat Type from the participants table;
LEXIS_Carved publishes it. Synthetic only."""
import pathlib
import sqlite3
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT = pathlib.Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))

from admin.test.scripts.test_messenger_evidence_scope import Context  # noqa: E402  pylint: disable=wrong-import-position
from scripts import plugin_loader  # noqa: E402  pylint: disable=wrong-import-position
from scripts.lexis_artifacts import LEXIS_Carved  # noqa: E402  pylint: disable=wrong-import-position
from scripts.lexis_artifacts.lexis_common import load_base  # noqa: E402  pylint: disable=wrong-import-position

lexis = load_base('FacebookMessenger', 'test_lexis_messenger_base')


def _db(root):
    folder = pathlib.Path(root) / 'A/data/data/com.facebook.orca/databases'
    folder.mkdir(parents=True)
    path = folder / 'msys_database_42'
    db = sqlite3.connect(path)
    db.executescript('''
        CREATE TABLE _user_info(facebook_user_id); INSERT INTO _user_info VALUES(42);
        CREATE TABLE contacts(id, name);
        CREATE TABLE messages(timestamp_ms, sender_id, thread_key, text, is_admin_message, message_id);
        INSERT INTO messages VALUES (1700000000000, 42, 'g', 'to the group', 0, 'm1'),
                                    (1700000001000, 7, 'p', 'hi', 0, 'm2');
        CREATE TABLE attachments(message_id, title_text, subtitle_text, filename, playable_url_mime_type, playable_url);
        CREATE TABLE attachment_ctas(message_id, native_url);
        CREATE TABLE reactions(message_id, reaction, reaction_creation_timestamp_ms);
        CREATE TABLE participants(thread_key, contact_id);
        INSERT INTO participants VALUES ('g', 42), ('g', 7), ('g', 8), ('g', 8), ('p', 42), ('p', 7);''')
    db.commit()
    db.close()
    return path


class TestChatType(unittest.TestCase):
    def test_group_only_with_more_than_two_participants(self):
        with tempfile.TemporaryDirectory() as root:
            context = Context(root, [_db(root)])
            with patch.object(lexis._std.Context, 'get_relative_path', side_effect=context.get_relative_path):
                headers, rows, _ = lexis.get_fb_msys_chats.__wrapped__(context)
        names = [h[0] if isinstance(h, tuple) else h for h in headers]
        self.assertEqual(names.index('Chat Type'), names.index('Thread Key') + 1)
        by = {r[names.index('Thread Key')]: r[names.index('Chat Type')] for r in rows}
        self.assertEqual(by, {'g': 'Group', 'p': ''})   # two participants: not stated, the writers rule decides


class TestLoader(unittest.TestCase):
    def test_carved_publishes_the_lexis_chats(self):
        with patch('builtins.print'):
            specs = {spec.name: spec for spec in plugin_loader.PluginLoader().plugins}
        self.assertEqual(specs['get_fb_msys_chats'].module_name, 'LEXIS_Carved')
        self.assertIn('LEXIS: Chat Type', LEXIS_Carved.__artifacts_v2__['get_fb_msys_chats']['notes'])


if __name__ == '__main__':
    unittest.main()
