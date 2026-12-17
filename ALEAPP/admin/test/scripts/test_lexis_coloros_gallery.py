"""LEXIS_ColorOSGallery: units as documented, recycle bin and lock, coordinates 0 left empty, an icu FTS table in
the schema does not stop the reading or the carving, one store per Android user."""
import inspect
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_ColorOSGallery as gallery  # pylint: disable=wrong-import-position

SCHEMA = '''
CREATE TABLE local_media (_id INTEGER PRIMARY KEY AUTOINCREMENT, media_id INTEGER NOT NULL, _data TEXT NOT NULL UNIQUE COLLATE NOCASE,
  _size INTEGER, date_added INTEGER, date_modified INTEGER, datetaken INTEGER, mime_type TEXT, _display_name TEXT,
  latitude DOUBLE DEFAULT NAN, longitude DOUBLE DEFAULT NAN, duration INTEGER, width INTEGER, height INTEGER,
  invalid INTEGER DEFAULT 0, is_favorite INTEGER DEFAULT 0, _global_id TEXT, _md5 TEXT,
  _original_data TEXT NOT NULL COLLATE NOCASE DEFAULT '', date_recycled INTEGER, is_trashed INTEGER DEFAULT 0);
CREATE TABLE locked_pictures (_id INTEGER PRIMARY KEY AUTOINCREMENT, media_id INTEGER UNIQUE);
CREATE TABLE scan_face (_id INTEGER PRIMARY KEY AUTOINCREMENT, _data TEXT, media_type INTEGER, invalid INTEGER DEFAULT 0,
  is_recycled INTEGER DEFAULT 0, no_face INTEGER, group_id INTEGER, group_name TEXT, age INTEGER, sex INTEGER);
CREATE TABLE memories_set (_id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT, type INTEGER, is_deleted INTEGER DEFAULT 0,
  country TEXT, city TEXT, start_time INTEGER, end_time INTEGER, cover_path TEXT, latitude DOUBLE, longitude DOUBLE,
  name_type INTEGER, num_of_meta INTEGER DEFAULT 0);
CREATE TABLE search_history (_id INTEGER PRIMARY KEY AUTOINCREMENT, display1 TEXT UNIQUE ON CONFLICT REPLACE, query TEXT, date INTEGER);
INSERT INTO local_media (_id, media_id, _data, datetaken, date_added, date_modified, _original_data, date_recycled,
  is_trashed) VALUES
  (1, 11, '/storage/emulated/0/DCIM/Camera/a.jpg', 1784721600000, 1784721600, 1784721600,
   '/storage/emulated/0/DCIM/Camera/a.jpg', NULL, 0);
INSERT INTO local_media (_id, media_id, _data, datetaken, date_added, date_modified, latitude, longitude, _original_data,
  date_recycled, is_trashed) VALUES
  (2, 12, '/storage/emulated/0/.FileManagerRecycler/b.jpg', 1784721600000, 1784721600, 1784721600, 43.5, 11.2,
   '/storage/emulated/0/DCIM/Camera/b.jpg', 1784800000000, 1),
  (3, 13, '/storage/emulated/0/DCIM/Camera/c.jpg', 1784721600000, 1784721600, 1784721600, '0.0', '0.0',
   '/storage/emulated/0/DCIM/Camera/c.jpg', NULL, 0);
INSERT INTO locked_pictures (media_id) VALUES (12);
INSERT INTO scan_face (_data, media_type, no_face, group_id, group_name, age, sex) VALUES ('/storage/emulated/0/DCIM/Camera/a.jpg', 1, 0, 3, NULL, 30, 1);
INSERT INTO memories_set (name, type, start_time, end_time, latitude, longitude, num_of_meta) VALUES ('Trip', 1002, 1784721600000, 1784800000000, NULL, NULL, 9);
'''


def store(folder, searches=('first gallery search', 'second gallery search', 'third gallery search'), deleted=()):
    folder.mkdir(parents=True)
    db = sqlite3.connect(folder / 'gallery.db')
    db.execute('PRAGMA secure_delete = OFF')
    db.executescript(SCHEMA)
    for i, text in enumerate(searches, 1):
        db.execute('INSERT INTO search_history VALUES (?, ?, ?, ?)', (i, (text + ' ') * 5, (text + ' ') * 5, 1784721600000 + i))
    for i in deleted:
        db.execute('DELETE FROM search_history WHERE _id = ?', (i,))
    # an FTS table with a tokenizer this SQLite lacks, as on the phone: written into the schema, never opened
    db.execute('PRAGMA writable_schema = ON')
    db.execute("INSERT INTO sqlite_master VALUES ('table', 'ocr_pages_v2', 'ocr_pages_v2', 0, "
               "'CREATE VIRTUAL TABLE ocr_pages_v2 USING fts4(content, tokenize=icu)')")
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
    headers, rows, _ = getattr(gallery, key).__wrapped__(Context(root))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    return [dict(zip(names, r)) for r in rows]


class TestColorOSGallery(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)

    def test_media(self):
        store(self.root / 'data/data/com.coloros.gallery3d/databases')
        media = {r['Row ID']: r for r in run('coloros_gallery_media', self.root)}
        live, trashed = media[1], media[2]
        # latitude and longitude left to DEFAULT NAN are stored as the text NAN: no position, like 0
        self.assertEqual((live['Date Taken'].year, live['Date Added'].year, live['Recycled'], live['Latitude'],
                          live['Locked'], live['Row ID']), (2026, 2026, '', '', '', 1))
        self.assertEqual((media[3]['Latitude'], media[3]['Longitude']), ('', ''))
        self.assertEqual((trashed['Trashed'], trashed['Original Path'], trashed['Recycled'].year, trashed['Locked'],
                          trashed['Latitude']), (1, '/storage/emulated/0/DCIM/Camera/b.jpg', 2026, 'yes', 43.5))

    def test_media_older_schema(self):
        # an older local_media has no recycle bin or cloud columns, and here no locked_pictures:
        # the rows are still read, those columns empty
        folder = self.root / 'data/data/com.coloros.gallery3d/databases'
        folder.mkdir(parents=True)
        db = sqlite3.connect(folder / 'gallery.db')
        db.executescript('CREATE TABLE local_media (_id INTEGER PRIMARY KEY, media_id INTEGER, _data TEXT, datetaken '
                         'INTEGER, date_added INTEGER, date_modified INTEGER, latitude DOUBLE, longitude DOUBLE); '
                         "INSERT INTO local_media VALUES (1, 11, '/storage/emulated/0/DCIM/a.jpg', 1784721600000, "
                         '1784721600, 1784721600, 43.5, 11.2);')
        db.close()
        row = run('coloros_gallery_media', self.root)[0]
        self.assertEqual((row['Path'], row['Latitude'], row['Recycled'], row['Original Path'], row['MD5'],
                          row['Locked']), ('/storage/emulated/0/DCIM/a.jpg', 43.5, '', '', '', ''))

    def test_faces_memories(self):
        store(self.root / 'data/data/com.coloros.gallery3d/databases')
        face = run('coloros_gallery_faces', self.root)[0]
        self.assertEqual((face['No Face'], face['Group ID'], face['Group Name']), (0, 3, ''))
        self.assertNotIn('Age', face)
        memory = run('coloros_gallery_memories', self.root)[0]
        self.assertEqual((memory['Name'], memory['Items'], memory['End'].year, memory['Latitude']), ('Trip', 9, 2026, ''))

    def test_public_columns_first(self):
        # the extension keeps the public module's columns, in its order and with its values, then Locked/Source File
        from scripts.artifacts import colorOSGallery  # pylint: disable=import-outside-toplevel
        store(self.root / 'data/data/com.coloros.gallery3d/databases')
        for key in colorOSGallery.__artifacts_v2__:
            pub_headers, pub_rows, _ = getattr(colorOSGallery, key).__wrapped__(Context(self.root))
            headers, rows, _ = getattr(gallery, key).__wrapped__(Context(self.root))
            width = len(pub_headers)
            self.assertEqual(tuple(headers[:width]), tuple(pub_headers), key)
            self.assertEqual([tuple(r[:width]) for r in rows], [tuple(r) for r in pub_rows], key)
            self.assertIn('Source File', headers[width:], key)
            self.assertIn('Record Status', headers[width:], key)

    def test_wrapper_finds_the_entry_and_file(self):
        for key, info in gallery.__artifacts_v2__.items():
            func = getattr(gallery, key).__wrapped__
            self.assertEqual(func.__globals__['__artifacts_v2__'][key]['name'], info['name'])
            self.assertEqual((func.__name__, inspect.getfile(func)), (key, gallery.__file__))

    def test_one_store_per_android_user(self):
        store(self.root / 'data/data/com.coloros.gallery3d/databases')
        shutil.copytree(self.root / 'data/data/com.coloros.gallery3d', self.root / 'data/user/0/com.coloros.gallery3d')
        store(self.root / 'data/user/10/com.coloros.gallery3d/databases', searches=('a search', 'b search'))
        self.assertEqual(len(run('coloros_gallery_search_history', self.root)), 3 + 2)
        self.assertEqual(len(run('coloros_gallery_media', self.root)), 3 + 3)

    def test_deleted_search_carved_with_icu_table_in_schema(self):
        store(self.root / 'data/data/com.coloros.gallery3d/databases', deleted=[2])
        rows = run('coloros_gallery_search_history', self.root)
        carved = [r for r in rows if r['Record Status'] == 'Deleted']
        self.assertEqual(len(rows), 3)
        self.assertEqual([r['Query'].split()[0:2] for r in carved], [['second', 'gallery']])


if __name__ == '__main__':
    unittest.main()
