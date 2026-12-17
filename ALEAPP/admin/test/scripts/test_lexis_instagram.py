"""patches/instagram.diff on the public instagram.py: Direct Messages gains the JSON text of story replies, the action log text, the
context line, the shared content and the voice URL; LEXIS_Carved publishes it with carving. Synthetic only."""
# pylint: disable=protected-access
import contextlib
import json
import pathlib
import sqlite3
import sys
import tempfile
import types
import unittest
from unittest.mock import patch

ROOT = pathlib.Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))

from scripts import plugin_loader  # noqa: E402  pylint: disable=wrong-import-position
from scripts.lexis_artifacts import LEXIS_Carved  # noqa: E402  pylint: disable=wrong-import-position
from scripts.lexis_artifacts.lexis_common import load_base  # noqa: E402  pylint: disable=wrong-import-position

lexis = load_base('instagram', 'test_lexis_instagram_base')
CONTEXT = types.SimpleNamespace(get_relative_path=lambda path: path)   # the public module names the app from it

MESSAGES = [
    ('text', 'hello', {'user_id': 2, 'text': 'hello'}),
    ('xma_reel_share', None, {'user_id': 1, 'text': 'nice', 'auxiliary_text': 'Replied to your story',
                              'hscroll_share': [{'caption_body_text': 'caption', 'target_url': 'https://t/1',
                                                 'preview_url': 'https://p/1'}]}),
    ('xma_media_share', None, {'user_id': 2, 'auxiliary_text': 'Sent a post',
                               'hscroll_share': [{'header_title_text': 'owner', 'title_text': 'post'}]}),
    ('action_log', None, {'user_id': 2, 'action_log': {'description': 'Liked a message'}}),
    ('voice_media', None, {'user_id': 2, 'voice_media': {'media': {'audio': {'audio_src': 'https://cdn/v.mp4'}}}}),
]


def _db(folder):
    path = pathlib.Path(folder) / 'com.instagram.android' / 'databases' / 'direct.db'
    path.parent.mkdir(parents=True)
    with contextlib.closing(sqlite3.connect(path)) as db:
        db.execute('CREATE TABLE messages (timestamp, thread_id, message_type, text, message)')
        db.execute('CREATE TABLE threads (thread_id, thread_info)')
        db.execute('CREATE TABLE session (user_id)')
        db.execute("INSERT INTO session VALUES ('1')")
        db.execute('INSERT INTO threads VALUES (?, ?)',
                   ('t1', json.dumps({'users': [{'pk': 2, 'username': 'bob'}], 'is_group': False})))
        db.execute('INSERT INTO threads VALUES (?, ?)', ('t2', json.dumps({'is_group': True})))
        db.execute('INSERT INTO threads VALUES (?, ?)', ('t3', json.dumps({'is_group': 'yes'})))
        for i, (kind, text, message) in enumerate(MESSAGES):
            db.execute('INSERT INTO messages VALUES (?, ?, ?, ?, ?)',
                       (1_700_000_000_000_000 + i, 't1', kind, text, json.dumps(message)))
        db.commit()
    return str(path)


class TestMessages(unittest.TestCase):
    def test_rows_carry_the_json_fields(self):
        with tempfile.TemporaryDirectory() as folder:
            path = _db(folder)
            with patch.object(lexis,'unique_files', return_value=[path]), \
                    patch.object(lexis,'_account_username_map', return_value={}):
                headers, rows, source = lexis.instagramDirectMessages.__wrapped__(CONTEXT)
        col = {(h[0] if isinstance(h, tuple) else h): i for i, h in enumerate(headers)}
        self.assertEqual(source, path)
        self.assertEqual(len(rows), len(MESSAGES))
        by = {r[col['Item Type (as stored)']]: r for r in rows}
        self.assertEqual(by['text'][col['Message']], 'hello')
        reply = by['xma_reel_share']
        self.assertEqual(reply[col['Message']], 'nice')                    # the text column was empty
        self.assertEqual(reply[col['Context (as stored)']], 'Replied to your story')
        self.assertEqual(reply[col['Shared Text']], 'caption')
        self.assertEqual(reply[col['Shared Link']], 'https://t/1')
        self.assertEqual(reply[col['Shared Preview URL']], 'https://p/1')
        self.assertEqual(reply[col['Direction']], 'Outgoing')
        self.assertEqual(by['xma_media_share'][col['Shared Title']], 'owner / post')
        self.assertEqual(by['xma_media_share'][col['Message']], '')
        self.assertEqual(by['action_log'][col['Message']], 'Liked a message')
        self.assertEqual(by['voice_media'][col['Media URL']], 'https://cdn/v.mp4')
        self.assertEqual(by['voice_media'][col['Sender Username']], 'bob')
        self.assertEqual({r[col['Chat Type']] for r in rows}, {'Private'})
        self.assertEqual({r[col['Account ID']] for r in rows}, {''})   # no user_id column: not stated

    def test_two_accounts_in_one_direct_db(self):
        """Spec 2026-11-09 multi-account section C: user_id is the owning account (tier 3, synthetic)."""
        with tempfile.TemporaryDirectory() as folder:
            path = pathlib.Path(folder) / 'com.instagram.android' / 'databases' / 'direct.db'
            path.parent.mkdir(parents=True)
            with contextlib.closing(sqlite3.connect(path)) as db:
                db.execute('CREATE TABLE messages (timestamp, thread_id, message_type, text, message, user_id)')
                db.execute('CREATE TABLE threads (thread_id, thread_info)')
                db.execute('CREATE TABLE session (user_id)')
                db.executemany('INSERT INTO session VALUES (?)', [('1',), ('5',)])   # two accounts: no single one
                db.executemany('INSERT INTO messages VALUES (?, ?, ?, ?, ?, ?)', [
                    (1, 't1', 'text', 'from 1', json.dumps({'user_id': 1}), 1),
                    (2, 't1', 'text', 'to 1', json.dumps({'user_id': 2}), 1),
                    (3, 't9', 'text', 'from 5', json.dumps({'user_id': 5}), 5)])
                db.commit()
            with patch.object(lexis,'unique_files', return_value=[str(path)]), \
                    patch.object(lexis,'_account_username_map', return_value={}):
                headers, rows, _ = lexis.instagramDirectMessages.__wrapped__(CONTEXT)
        col = {(h[0] if isinstance(h, tuple) else h): i for i, h in enumerate(headers)}
        self.assertEqual([(r[col['Message']], r[col['Account ID']], r[col['Direction']]) for r in rows],
                         [('from 1', '1', 'Outgoing'), ('to 1', '1', 'Incoming'), ('from 5', '5', 'Outgoing')])

    def test_chat_type_is_the_stored_is_group(self):
        with tempfile.TemporaryDirectory() as folder:
            self.assertEqual(lexis.chat_types(_db(folder)), {'t1': 'Private', 't2': 'Group', 't3': ''})

    def test_table_text_wins_over_the_json(self):
        self.assertEqual(lexis.extras({'text': 'json'})[0], 'json')
        self.assertEqual(lexis.extras({})[0], '')
        self.assertEqual(lexis.extras({'hscroll_share': [{'title_text': 'a'}, {'title_text': 'b'}]})[2], 'a\nb')


class TestLoader(unittest.TestCase):
    def test_patch_applies_to_the_public_file(self):
        self.assertTrue(lexis.lexis_applied)

    def test_carved_publishes_the_lexis_direct_messages(self):
        with patch('builtins.print'):
            specs = {spec.name: spec for spec in plugin_loader.PluginLoader().plugins}
        self.assertEqual(specs['instagramDirectMessages'].module_name, 'LEXIS_Carved')
        info = LEXIS_Carved.__artifacts_v2__['instagramDirectMessages']
        self.assertIn('LEXIS: Message is', info['notes'])
        self.assertIn('carved', info['notes'])
        self.assertEqual(info['data_views']['conversation']['extraColumns'][0], 'Context (as stored)')
        self.assertIn('@G33KF', info['author'])
        for key in ('instagramDirectCalls', 'instagramDirectThreads'):   # the Threads app's rows, carved
            self.assertEqual(specs[key].module_name, 'LEXIS_Carved')
            self.assertIn('Account ID', LEXIS_Carved.__artifacts_v2__[key]['notes'])
        self.assertEqual(specs['instagramAccounts'].module_name, 'instagram')   # the others stay standard

if __name__ == '__main__':
    unittest.main()
