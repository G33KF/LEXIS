"""lexis_artifacts/patches/telegramMesssages.diff: Chat Type from the chat's peer id (Telegram-iOS 6ad963e5). Synthetic."""
import pathlib
import sys
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[2]))
from scripts.lexis_artifacts.lexis_common import load_base  # noqa: E402  pylint: disable=wrong-import-position

telegram = load_base('telegramMesssages', 'test_lexis_telegram_base')


def peer_id(namespace, number):
    return (namespace << 32) | number


class TestChatType(unittest.TestCase):
    def test_namespaces(self):
        self.assertEqual(telegram.chat_type(peer_id(0, 5), None), 'Private')       # CloudUser
        self.assertEqual(telegram.chat_type(peer_id(3, 5), None), 'Private')       # SecretChat
        self.assertEqual(telegram.chat_type(peer_id(1, 5), None), 'Group')         # CloudGroup
        self.assertEqual(telegram.chat_type(peer_id(4, 5), None), '')

    def test_channel_reads_its_record(self):
        channel = peer_id(2, 5)
        self.assertEqual(telegram.chat_type(channel, {'i.t': 0}), 'Channel')
        self.assertEqual(telegram.chat_type(channel, {'i.t': 1}), 'Group')       # supergroup
        self.assertEqual(telegram.chat_type(channel, {'t': 'title'}), 'Channel')  # absent is read as 0
        self.assertEqual(telegram.chat_type(channel, None), '')                  # no record

    def test_negative_ids_use_the_unsigned_bits(self):
        self.assertEqual(telegram.chat_type(peer_id(2, 5) - (1 << 64), {'i.t': 0}), 'Channel')

    def test_notes_name_chat_type(self):
        self.assertIn('LEXIS: Chat Type', telegram.__artifacts_v2__['telegramMessages']['notes'])


if __name__ == '__main__':
    unittest.main()
