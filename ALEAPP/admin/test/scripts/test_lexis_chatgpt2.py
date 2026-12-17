"""LEXIS_ChatGPT2 (chatgpt2 extension): what the LEXIS part adds to upstream's ChatGPT - Conversations, from a
made-up conversations.db (every value invented): a message only in DBMessage.messageNode, a message whose chunks do
not parse, a conversation with no message, a time with an offset, and an attachment found in the app's files."""
import json
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import unittest
from types import SimpleNamespace
from unittest.mock import patch

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_ChatGPT2 as lexis  # noqa: E402  pylint: disable=wrong-import-position


class ChatGpt2Extras(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)
        app = self.root / 'data/data/com.openai.chatgpt'
        (app / 'databases').mkdir(parents=True)
        (app / 'files').mkdir()
        (app / 'files' / 'file-abc.pdf').write_bytes(b'%PDF-1.4 invented')
        db = sqlite3.connect(app / 'databases' / 'u1_conversations.db')
        db.execute('CREATE TABLE DBConversation (id TEXT PRIMARY KEY, conversation TEXT)')
        db.execute('CREATE TABLE DBMessageChunk (messageId TEXT, chunkIndex INTEGER, chunk BLOB)')
        db.execute('CREATE TABLE DBMessage (id TEXT PRIMARY KEY, conversationId TEXT, messageNode TEXT)')
        db.executemany('INSERT INTO DBConversation VALUES (?, ?)', [
            ('c1', json.dumps({'title': 'Trip plan'})),
            ('c2', json.dumps({'title': 'Empty one', 'creation_date': '2030-02-01T08:00:00+01:00'})),
            ('c3', None)])
        sent = {'created_date': '2030-01-01T10:00:00+02:00', 'conversation_id': 'c1', 'role': 'User',
                'content': {'content': 'see file', 'attachments': [{'id': 'file-abc', 'name': 'plan.pdf'}]}}
        db.execute('INSERT INTO DBMessageChunk VALUES (?, ?, ?)', ('m1', 0, json.dumps(sent).encode()))
        db.execute('INSERT INTO DBMessageChunk VALUES (?, ?, ?)', ('m2', 0, b'{"broken'))
        node = {'created_date': '2030-01-01T10:05:00Z', 'conversation_id': 'c1', 'role': 'Assistant',
                'content': {'content': 'from the node'}}
        db.executemany('INSERT INTO DBMessage VALUES (?, ?, ?)', [
            ('m1', 'c1', None), ('m2', 'c1', None), ('m3', 'c1', json.dumps(node))])
        db.commit()
        db.close()

    def rows(self):
        files = [str(p) for p in self.root.rglob('*') if p.is_file()]
        context = SimpleNamespace(get_files_found=lambda: files,
                                  get_relative_path=lambda p: str(pathlib.Path(p).relative_to(self.root)))
        with patch.object(lexis.base, 'check_in_media', side_effect=lambda path, name: f'media:{name}'):
            headers, (data, _html), _source = lexis.get_chatpgt2.__wrapped__(context)  # pylint: disable=no-member
        names = [h[0] if isinstance(h, tuple) else h for h in headers]
        return names, [dict(zip(names, row)) for row in data]

    def test_extension_applied_and_public_columns_first(self):
        names, _rows = self.rows()
        self.assertTrue(getattr(lexis.base, 'lexis_applied', False))
        self.assertEqual(names[-3:], ['Android User', 'Attachments', 'Attachment Names'])

    def test_extra_rows_and_values(self):
        _names, rows = self.rows()
        by_id = {r['Message ID'] or r['Conversation ID']: r for r in rows}
        self.assertEqual(by_id['m1']['Creation Time'].isoformat(), '2030-01-01T08:00:00+00:00')
        self.assertEqual((by_id['m1']['Attachments'], by_id['m1']['Attachment Names']), ('media:file-abc.pdf', 'plan.pdf'))
        self.assertEqual((by_id['m2']['Content'], by_id['m2']['Conversation ID']), ('{"broken', 'c1'))
        self.assertEqual((by_id['m3']['Content'], by_id['m3']['Role']), ('from the node', 'Assistant'))
        self.assertEqual((by_id['c2']['Conversation Title'], by_id['c2']['Creation Time'].isoformat()),
                         ('Empty one', '2030-02-01T07:00:00+00:00'))
        self.assertIn('c3', by_id)
        self.assertEqual(len(rows), 5)

    def test_parts_that_are_not_a_list_are_skipped(self):
        attachments = lexis.base._attachments  # pylint: disable=protected-access
        self.assertEqual(attachments({'content': {'parts': 5}}), [])
        self.assertEqual(attachments({'content': True}), [])
        self.assertEqual(attachments({'content': {'parts': [{'asset_pointer': 'file-service://file-x'}]}}), [['file-x']])


if __name__ == '__main__':
    unittest.main()
