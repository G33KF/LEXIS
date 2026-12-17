"""Guard on the public SamsungTrash and smyfilesOpHistory: paths staged with the platform's separator (backslashes on
Windows) are read with slashes. LEXIS patched both until upstream took the fix (2026-12-14); this test keeps the
behaviour LEXIS relied on. The databases have the modules' own columns and one invented row; the files are empty."""
import os
import pathlib
import sqlite3
import sys
import tempfile
import unittest
from unittest import mock

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
# pylint: disable=wrong-import-position
from scripts.artifacts import SamsungTrash as trash
from scripts.artifacts import smyfilesOpHistory as myfiles
# pylint: enable=wrong-import-position

SUFFIX = 'com.example.gallery/0a1b/.trashed-1-photo.jpg'


class SamsungTrashTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()  # pylint: disable=consider-using-with
        root = pathlib.Path(self.tmp.name)
        self.db = root / 'com.samsung.android.providers.trash' / 'databases' / 'trash.db'
        self.media = root / 'data' / 'media' / '0' / 'Android' / '.Trash' / pathlib.Path(SUFFIX)
        for path in (self.db, self.media):
            path.parent.mkdir(parents=True)
        self.media.write_bytes(b'')
        with sqlite3.connect(self.db) as db:
            db.execute('CREATE TABLE trashes (_id, _data, original_path, title, _display_name, _size, mime_type, '
                       'delete_package_name, user_id, date_deleted, date_expires, extra)')
            db.execute('INSERT INTO trashes VALUES (1, ?, ?, ?, ?, 10, ?, ?, 0, 1700000000000, 1702592000000, ?)',
                       (f'/storage/emulated/0/Android/.Trash/{SUFFIX}', '/storage/emulated/0/DCIM/photo.jpg',
                        'photo', 'photo.jpg', 'image/jpeg', 'com.example.gallery', '{}'))
        db.close()
        self.context = mock.Mock()
        self.context.get_files_found.return_value = [str(self.db), str(self.media)]
        self.context.get_relative_path.side_effect = str

    def tearDown(self):
        self.tmp.cleanup()

    def test_media_matched(self):
        with mock.patch.object(trash, 'check_in_media', side_effect=lambda path, name: path):
            _, rows, _ = trash.samsungTrash.__wrapped__(self.context)
        self.assertEqual([row[2] for row in rows], [str(self.media)])


class MyFilesUserTest(unittest.TestCase):
    RELATIVE = 'Dump/data/user/150/com.sec.android.app.myfiles/databases/OperationHistory.db'

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()  # pylint: disable=consider-using-with
        self.db = pathlib.Path(self.tmp.name) / self.RELATIVE
        self.db.parent.mkdir(parents=True)
        with sqlite3.connect(self.db) as db:
            db.execute('CREATE TABLE operation_history (id, path, date, type, items, folders, page)')
            db.execute("INSERT INTO operation_history VALUES (1, NULL, 'date', 1, 1, 0, 1)")
        db.close()

    def tearDown(self):
        self.tmp.cleanup()

    def test_secure_folder_user(self):
        context = mock.Mock(spec=['get_files_found', 'get_relative_path'])
        context.get_files_found.return_value = [str(self.db)]
        context.get_relative_path.side_effect = lambda path: self.RELATIVE.replace('/', os.sep)
        with mock.patch.object(myfiles.aG, 'versionf', '11'):
            _, rows, _ = myfiles.get_smyfiles_OpHistory.__wrapped__(context)
        self.assertEqual([row[0] for row in rows], ['150'])


if __name__ == '__main__':
    unittest.main()
