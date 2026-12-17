"""LEXIS_OplusDocumentsReader: the public recent documents, operations and reading positions with Source File and
carving (patches/oplusDocumentsReader.diff), and the LEXIS recycle bin."""
import inspect
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_OplusDocumentsReader as docs  # pylint: disable=wrong-import-position

SCRIPTS = {
    'file-recent.db': '''CREATE TABLE recent_open_files (_id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, _display_name TEXT NOT NULL,
      file_ext TEXT NOT NULL, file_path TEXT NOT NULL, file_open_time INTEGER NOT NULL, file_create_time INTEGER NOT NULL);
      INSERT INTO recent_open_files VALUES (1, 'a.pdf', 'pdf', '/storage/emulated/0/a.pdf', 1784721600000, 1784700000000);''',
    'oppo_office.db': '''CREATE TABLE file_operation (_id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, file_path TEXT NOT NULL,
      operation_type TEXT NOT NULL, operation_time INTEGER NOT NULL, reserved1 TEXT, reserved2 TEXT, reserved3 TEXT,
      reserved4 INTEGER, reserved5 INTEGER, reserved6 INTEGER);
      CREATE TABLE file_open_info (_id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, file_name TEXT, scroll_y REAL NOT NULL, page INTEGER NOT NULL);
      CREATE TABLE word_open_info (_id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, file_name TEXT, is_open INTEGER NOT NULL, scroll_y INTEGER NOT NULL);
      INSERT INTO file_operation VALUES (1, '/storage/emulated/0/a.pdf', 'open', 1784721600000, NULL, NULL, NULL, NULL, NULL, NULL);
      INSERT INTO file_open_info VALUES (1, '/storage/emulated/0/a.pdf', 12.5, 3);
      INSERT INTO word_open_info VALUES (1, '/storage/emulated/0/b.docx', 1, 400);''',
    'file-recycle.db': '''CREATE TABLE recycle_files (_id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, _display_name TEXT NOT NULL,
      file_ext TEXT, is_dir INTEGER NOT NULL, _size INTEGER NOT NULL, origin_path TEXT NOT NULL, date_modify INTEGER NOT NULL,
      recycle_path TEXT NOT NULL, recycle_date INTEGER NOT NULL);
      INSERT INTO recycle_files VALUES (1, 'c.pdf', 'pdf', 0, 99, '/storage/emulated/0/c.pdf', 1784700000000,
      '/storage/emulated/0/.recycle/c.pdf', 1784721600000);''',
}


class Context:
    def __init__(self, root):
        self.found = sorted(str(p) for p in root.rglob('*.db'))

    def get_files_found(self):
        return self.found

    @staticmethod
    def get_relative_path(path):
        return path


def run(key, root):
    headers, rows, _ = getattr(docs, key).__wrapped__(Context(root))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    return [dict(zip(names, r)) for r in rows]


class TestOplusDocuments(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)
        folder = self.root / 'data/data/andes.oplus.documentsreader/databases'
        folder.mkdir(parents=True)
        for name, script in SCRIPTS.items():
            db = sqlite3.connect(folder / name)
            db.executescript(script)
            db.commit()
            db.close()
        shutil.copytree(self.root / 'data/data', self.root / 'data/user/0')

    def test_recent_and_operations_once_per_user(self):
        recent = run('oplus_docs_recent', self.root)
        self.assertEqual(len(recent), 1)
        self.assertEqual((recent[0]['Display Name'], recent[0]['File Opened'].year), ('a.pdf', 2026))
        self.assertTrue(recent[0]['Source File'].endswith('file-recent.db'))
        ops = run('oplus_docs_operations', self.root)
        self.assertEqual([(o['Operation (as stored)'], o['Operation Time'].year) for o in ops], [('open', 2026)])

    def test_reading_positions_of_both_viewers(self):
        rows = run('oplus_docs_reading_positions', self.root)
        self.assertEqual(sorted((r['Table'], r['Page'], r['Scroll Offset'], r['Open (as stored)']) for r in rows),
                         [('file_open_info', 3, 12.5, ''), ('word_open_info', '', 400, 1)])

    def test_wrapper_finds_the_entry_and_file(self):
        # artifact_processor reads __artifacts_v2__ from func.__globals__ and the file from inspect.getfile
        for key, info in docs.__artifacts_v2__.items():
            func = getattr(docs, key).__wrapped__
            self.assertEqual(func.__globals__['__artifacts_v2__'][key]['name'], info['name'])
            self.assertEqual((func.__name__, inspect.getfile(func)), (key, docs.__file__))

    def test_recycle_bin(self):
        row = run('oplus_docs_recycle_bin', self.root)[0]
        self.assertEqual((row['Original Path'], row['Recycled'].year, row['Modified'].year),
                         ('/storage/emulated/0/c.pdf', 2026, 2026))


if __name__ == '__main__':
    unittest.main()
