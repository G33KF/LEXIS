"""WeChat - Messages (LEXIS weChat, patches/weChat.diff): a voice note is resolved from voiceinfo even when the
account database's userinfo cannot be read; Account ID and Account Name then stay blank. Every value is invented."""
import pathlib
import sqlite3
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts.lexis_common import load_base  # pylint: disable=wrong-import-position

weChat = load_base('weChat', 'lexis_copy_weChat_voice')
ACCOUNT = 'data/data/com.tencent.mm/MicroMsg/0123456789abcdef0123456789abcdef'


class Context:
    def __init__(self, root):
        self.root = root

    def get_relative_path(self, path):
        return str(pathlib.Path(path).relative_to(self.root)).replace('\\', '/')


class TestWeChatMessagesVoice(unittest.TestCase):
    def run_messages(self, with_userinfo):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            db = root / ACCOUNT / 'EnMicroMsg.db'
            voice = root / ACCOUNT / 'voice2/ab/cd/msg_note1.amr'
            voice.parent.mkdir(parents=True)
            voice.write_bytes(b'#!AMR\n' + b'\0' * 16)
            con = sqlite3.connect(db)
            con.executescript(
                'CREATE TABLE message (msgId INTEGER, createTime INTEGER, isSend INTEGER, talker TEXT, type INTEGER,'
                ' content TEXT, imgPath TEXT, status INTEGER);'
                "INSERT INTO message VALUES (7, 1767225600000, 0, 'wxid_friend', 34, '', '', 3);"
                'CREATE TABLE voiceinfo (MsgLocalId INTEGER, FileName TEXT);'
                "INSERT INTO voiceinfo VALUES (7, 'note1');")
            if with_userinfo:
                con.executescript("CREATE TABLE userinfo (id INTEGER, value TEXT);"
                                  "INSERT INTO userinfo VALUES (2, 'wxid_me'), (4, 'Me');")
            con.commit()
            con.close()
            files = [str(db), str(voice)]
            with patch.object(weChat, 'unique_files', lambda _context: files), \
                    patch.object(weChat, '_connections', lambda _context: iter([(sqlite3.connect(db), '1', str(db))])), \
                    patch.object(weChat, 'check_in_media', lambda path, name: f'media:{name}'):
                headers, rows, _ = weChat.wechat_messages.__wrapped__(Context(root))
        return [dict(zip((h[0] if isinstance(h, tuple) else h for h in headers), row)) for row in rows]

    def test_voice_read_when_userinfo_is_unreadable(self):
        [row] = self.run_messages(with_userinfo=False)
        self.assertEqual((row['Attachment File'], row['Attachment Format'], row['Media']),
                         ('msg_note1.amr', 'AMR audio', 'media:msg_note1.amr'))
        self.assertEqual((row['Account ID'], row['Account Name']), ('', ''))

    def test_account_values_when_userinfo_is_read(self):
        [row] = self.run_messages(with_userinfo=True)
        self.assertEqual(row['Attachment File'], 'msg_note1.amr')
        self.assertEqual((row['Account ID'], row['Account Name']), ('wxid_me', 'Me'))


if __name__ == '__main__':
    unittest.main()
