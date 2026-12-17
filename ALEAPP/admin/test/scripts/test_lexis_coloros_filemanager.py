"""LEXIS_ColorOSFileManager: the public colorOSFileManager with Source File, Recycled File and carving, each store once
per Android user, deleted searches carved; the privacy log is LEXIS's own. The tables copy the real schema of the
ColorOS File Manager databases; every row value is invented."""
import inspect
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_ColorOSFileManager as fm  # pylint: disable=wrong-import-position

INTERNAL = '''
CREATE TABLE recent_files (id INTEGER PRIMARY KEY AUTOINCREMENT, absolute_path TEXT, relative_path TEXT, another_name TEXT,
  display_name TEXT, last_modified INTEGER, parent_date TEXT, size INTEGER, type INTEGER, volume_name TEXT);
CREATE TABLE file_open_time (_id INTEGER PRIMARY KEY AUTOINCREMENT, file_path TEXT NOT NULL, file_open_time INTEGER NOT NULL,
  file_create_time INTEGER NOT NULL, temp1 TEXT, temp2 TEXT, temp3 TEXT, temp4 TEXT, temp5 TEXT);
CREATE TABLE search_history (_id INTEGER PRIMARY KEY AUTOINCREMENT, search_content TEXT, search_time INTEGER, extend TEXT);
CREATE TABLE file_label (_id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, name TEXT NOT NULL, view_count INTEGER NOT NULL,
  use_count INTEGER NOT NULL, pin_timestamp INTEGER NOT NULL, last_used_time INTEGER NOT NULL, temp1 TEXT, temp2 TEXT);
CREATE TABLE file_label_mapping (_id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, label_id INTEGER NOT NULL, file_path TEXT NOT NULL,
  local_type INTEGER NOT NULL, mime_type TEXT NOT NULL, media_duration INTEGER NOT NULL, timestamp INTEGER NOT NULL,
  visible INTEGER NOT NULL, temp1 TEXT, temp2 TEXT);
INSERT INTO recent_files VALUES (1, '/storage/emulated/0/Download/a.pdf', 'Download/', 'a', 'a.pdf', 1784721600, '2026-07-22', 10, 4, 'external_primary');
INSERT INTO file_open_time VALUES (1, '/storage/emulated/0/Download/a.pdf', 1784721600000, 1784700000000, NULL, NULL, NULL, NULL, NULL);
INSERT INTO file_label VALUES (1, 'Work', 2, 1, 0, 1784721600000, NULL, NULL), (2, 'Empty', 0, 0, 1784721600000, 1784721600000, NULL, NULL);
INSERT INTO file_label_mapping VALUES (1, 1, '/storage/emulated/0/Download/a.pdf', 4, 'application/pdf', 0, 1784721600000, 1, NULL, NULL);
'''
RECYCLE = '''CREATE TABLE files(_id INTEGER PRIMARY KEY AUTOINCREMENT, recycle_path TEXT UNIQUE COLLATE NOCASE, recycle_parent INTEGER,
  recycle_date INTEGER, recycle_bucket_id TEXT, media_type INTEGER, mime_type TEXT, is_drm INTEGER, date_modified INTEGER,
  _size INTEGER, origin_path TEXT, _display_name TEXT, relative_path TEXT DEFAULT NULL, volume_name TEXT DEFAULT NULL, reserved TEXT);
INSERT INTO files VALUES (1, '/storage/emulated/0/.FileManagerRecycler/b.jpg', 0, 1784721600000, NULL, 1, 'image/jpeg', 0,
  1784700000, 5, '/storage/emulated/0/DCIM/b.jpg', 'b.jpg', 'DCIM/', 'external_primary', NULL);'''
PRIVACY = '''CREATE TABLE collect_privacy (_id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, category TEXT, content TEXT, time INTEGER,
  temp1 TEXT, temp2 TEXT, temp3 TEXT);
INSERT INTO collect_privacy VALUES (1, 'category_image_data', '12', 1784721600000, NULL, NULL, NULL);'''


def store(folder, searches=('first search', 'second search', 'third search'), deleted=()):
    folder.mkdir(parents=True)
    for name, script in (('internal_filemanager.db', INTERNAL), ('interal_recycle.db', RECYCLE),
                         ('collect-privacy.db', PRIVACY)):
        db = sqlite3.connect(folder / name)
        db.execute('PRAGMA secure_delete = OFF')
        db.executescript(script)
        if name == 'internal_filemanager.db':
            for i, text in enumerate(searches, 1):
                db.execute('INSERT INTO search_history VALUES (?, ?, ?, NULL)', (i, (text + ' ') * 6, 1784721600000 + i))
            for i in deleted:
                db.execute('DELETE FROM search_history WHERE _id = ?', (i,))
        db.commit()
        db.close()


class Seeker:
    def __init__(self, root):
        self.root = root

    def search(self, pattern):
        return [str(p) for p in self.root.rglob('*') if p.is_file() and pathlib.PurePath(str(p).replace('\\', '/')).match(pattern)]


class Context:
    def __init__(self, root):
        self.root = root
        self.found = sorted(str(p) for p in root.rglob('*.db'))

    def get_files_found(self):
        return self.found

    def get_seeker(self):
        return Seeker(self.root)

    @staticmethod
    def get_relative_path(path):
        return path


def run(key, root):
    headers, rows, _ = getattr(fm, key).__wrapped__(Context(root))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    return [dict(zip(names, r)) for r in rows]


class TestColorOSFileManager(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)

    def test_units_and_columns(self):
        store(self.root / 'data/data/com.coloros.filemanager/databases')
        recent = run('coloros_fm_recent_files', self.root)
        self.assertEqual((recent[0]['Display Name'], recent[0]['Last Modified'].year, recent[0]['Type (as stored)']), ('a.pdf', 2026, 4))
        opened = run('coloros_fm_file_open_times', self.root)[0]
        self.assertEqual((opened['File Opened'].year, opened['File Created'].year), (2026, 2026))
        labels = run('coloros_fm_labels', self.root)
        self.assertEqual(sorted((r['Label'], r['File Path']) for r in labels),
                         [('Empty', ''), ('Work', '/storage/emulated/0/Download/a.pdf')])
        self.assertEqual({r['Label']: r['Pinned'] == '' for r in labels}, {'Work': True, 'Empty': False})
        recycled = run('coloros_fm_recycle_bin', self.root)[0]
        self.assertEqual((recycled['Original Path'], recycled['Recycled (as stored)'], recycled['Modified'].year),
                         ('/storage/emulated/0/DCIM/b.jpg', 1784721600000, 2026))
        self.assertEqual(recycled['Recycled File'], '')  # no media/0/ copy in this tree
        self.assertTrue(recycled['Source File'].endswith('interal_recycle.db'))
        self.assertEqual(recent[0]['Android User'], '0')
        privacy = run('coloros_fm_privacy_log', self.root)[0]
        self.assertEqual((privacy['Category'], privacy['Content']), ('category_image_data', '12'))

    def test_wrapper_finds_the_entry_and_file(self):
        # artifact_processor reads __artifacts_v2__ from func.__globals__ and the file from inspect.getfile
        for key, info in fm.__artifacts_v2__.items():
            func = getattr(fm, key).__wrapped__
            self.assertEqual(func.__globals__['__artifacts_v2__'][key]['name'], info['name'])
            self.assertEqual((func.__name__, inspect.getfile(func)), (key, fm.__file__))

    def test_one_store_per_android_user(self):
        store(self.root / 'data/data/com.coloros.filemanager/databases')
        shutil.copytree(self.root / 'data/data/com.coloros.filemanager', self.root / 'data/user/0/com.coloros.filemanager')
        store(self.root / 'data/user/10/com.coloros.filemanager/databases', searches=('a search', 'b search'))
        self.assertEqual(len(run('coloros_fm_search_history', self.root)), 3 + 2)
        self.assertEqual(len(run('coloros_fm_recent_files', self.root)), 2)

    def test_deleted_search_carved(self):
        store(self.root / 'data/data/com.coloros.filemanager/databases', deleted=[2])
        rows = run('coloros_fm_search_history', self.root)
        carved = [r for r in rows if r['Record Status'] == 'Deleted']
        self.assertEqual(len(rows), 3)
        self.assertEqual([r['Search Text'].split()[0:2] for r in carved], [['second', 'search']])


if __name__ == '__main__':
    unittest.main()
