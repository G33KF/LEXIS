"""LEXIS_HonorMediaLibrary, the public honorMediaLibrary.py extended: both keys read from both gallery packages, one
store per Android user, a decoy package ignored, the LEXIS columns after the public ones, an older schema read,
counters with a carved deleted row. Real gallery_media and browser_behaviour schema, invented values."""
import fnmatch
import inspect
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_HonorMediaLibrary as honor  # pylint: disable=wrong-import-position

MEDIA = '''
CREATE TABLE gallery_media (_id INTEGER PRIMARY KEY AUTOINCREMENT, _data TEXT, _size INTEGER, date_added INTEGER,
  date_modified INTEGER, title TEXT, _display_name TEXT, latitude DOUBLE, longitude DOUBLE, datetaken INTEGER,
  bucket_display_name TEXT, duration INTEGER, resolution TEXT, hash TEXT, expand TEXT, recycleFlag INTEGER,
  recycledTime INTEGER, sourcePath TEXT, sourceFileName TEXT{extra});
INSERT INTO gallery_media (_data, date_added, date_modified, datetaken, latitude, longitude, duration, hash, expand,
  recycleFlag, recycledTime) VALUES
  ('/storage/emulated/0/DCIM/Camera/a.jpg', 1784721600, 1784721600, 1784721600000, 0, 0, 0, 'h1',
   '{{"time_zone":"Europe/Rome"}}', 0, 0),
  ('/storage/emulated/0/DCIM/Camera/b.jpg', 1784721600, 1784721600, 1784721700000, 43.5, 11.2, 0, 'h2', NULL, 2,
   1784800000000);
'''
HEADERS = (('Added Timestamp', 'datetime'), ('Modified Timestamp', 'datetime'), ('Taken Timestamp', 'datetime'), 'Path',
           'Title', 'Display Name', 'File Size', 'Latitude', 'Longitude', 'Time Zone', 'Bucket Display Name', 'Duration',
           'Resolution', 'Hash (as stored)', 'Recycled?', ('Recycled Timestamp', 'datetime'), 'Source File Path',
           'Source File Name', 'Source DB', 'Delete Package (as stored)', 'Delete App Name (as stored)', 'Row ID')
COUNTERS = '''
CREATE TABLE {0} (_id INTEGER PRIMARY KEY UNIQUE NOT NULL, _data TEXT NOT NULL, hash TEXT NOT NULL,
  edit_count INTEGER DEFAULT 0, visit_count INTEGER DEFAULT 0, visit_count_offen INTEGER DEFAULT 0,
  visit_time INTEGER DEFAULT 0, share_count INTEGER DEFAULT 0, zoom_big_count INTEGER DEFAULT 0,
  last_visit_time INTEGER DEFAULT 0, is_favourite INTEGER DEFAULT 0);
'''


def store(folder, name, extra=', delete_package TEXT, delete_app_name TEXT', counters=3, deleted=()):
    folder.mkdir(parents=True)
    db = sqlite3.connect(folder / name)
    db.execute('PRAGMA secure_delete = OFF')
    db.executescript(MEDIA.format(extra=extra) + COUNTERS.format('browser_behaviour_daily')
                     + COUNTERS.format('browser_behaviour_collect'))
    for i in range(1, counters + 1):
        db.execute('INSERT INTO browser_behaviour_daily (_id, _data, hash, visit_count, visit_time, last_visit_time) '
                   'VALUES (?, ?, ?, 1, 1234, ?)', (i, f'/storage/emulated/0/DCIM/Camera/photo number {i}.jpg' * 3,
                                                     f'hash{i}' * 4, 1784721600000 + i))
    db.execute("INSERT INTO browser_behaviour_collect (_id, _data, hash, visit_count, last_visit_time) VALUES "
               "(1, '/storage/emulated/0/DCIM/Camera/a.jpg', 'h1', 6, 1784721900000)")
    for i in deleted:
        db.execute('DELETE FROM browser_behaviour_daily WHERE _id = ?', (i,))
    db.commit()
    db.close()


class Seeker:
    def __init__(self, root):
        self.root = root

    def search(self, pattern):
        return [str(p) for p in self.root.rglob('*') if p.is_file() and pathlib.PurePath(str(p).replace('\\', '/')).match(pattern)]


class Context:
    def __init__(self, root, key):
        self.root = root
        patterns = honor.__artifacts_v2__[key]['paths']
        self.found = sorted(str(p) for p in root.rglob('*') if p.is_file() and any(
            fnmatch.fnmatch(str(p).replace('\\', '/'), x) for x in patterns))

    def get_files_found(self):
        return self.found

    def get_seeker(self):
        return Seeker(self.root)

    @staticmethod
    def get_relative_path(path):
        return path


def run(key, root):
    headers, rows, _ = getattr(honor, key).__wrapped__(Context(root, key))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    return [dict(zip(names, r)) for r in rows]


class TestHonorMediaLibrary(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)

    def test_media_photos_package(self):
        store(self.root / 'data/data/com.hihonor.photos/databases', 'medialibrary.db')
        rows = run('honorMediaLibrary', self.root)
        a, b = rows  # table order, as upstream reads it
        # the upstream honorMediaLibrary.py columns first, in its order, then the LEXIS ones
        self.assertEqual(list(a)[:22], [h[0] if isinstance(h, tuple) else h for h in HEADERS])
        self.assertEqual((a['Added Timestamp'].year, a['Taken Timestamp'].year, a['Latitude'], a['Time Zone'],
                          a['Duration'], a['Recycled?'], a['Recycled Timestamp'], a['Row ID']),
                         (2026, 2026, '', 'Europe/Rome', None, None, '', 1))
        self.assertEqual((b['Latitude'], b['Recycled?'], b['Recycled Timestamp'].year, b['Time Zone']),
                         (43.5, 'Yes (flag = 2)', 2026, ''))

    def test_both_packages_users_and_decoy(self):
        store(self.root / 'data/data/com.hihonor.photos/databases', 'medialibrary.db')
        shutil.copytree(self.root / 'data/data/com.hihonor.photos', self.root / 'data/user/0/com.hihonor.photos')
        store(self.root / 'data/user/10/com.hihonor.medialibrary/databases', 'gallery.db')
        store(self.root / 'data/data/com.other.gallery/databases', 'medialibrary.db')
        self.assertEqual(len(run('honorMediaLibrary', self.root)), 2 + 2)
        self.assertEqual(len(run('honor_gallery_interactions', self.root)), 4 + 4)

    def test_every_store_that_holds_the_table(self):
        """Another version may fill com.hihonor.photos gallery.db or gallery_data.db: read, Source File naming it. A
        database with gallery_media only, or with neither table, gives its rows and nothing else, without an error."""
        folder = self.root / 'data/data/com.hihonor.photos/databases'
        store(folder, 'gallery.db')
        sqlite3.connect(folder / 'gallery_data.db').executescript(
            MEDIA.format(extra='').split('INSERT')[0]).close()
        db = sqlite3.connect(folder / 'medialibrary.db')
        db.execute('CREATE TABLE android_metadata (locale TEXT)')
        db.close()
        media = run('honorMediaLibrary', self.root)
        counters = run('honor_gallery_interactions', self.root)
        self.assertEqual({pathlib.Path(r['Source DB']).name for r in media}
                         | {pathlib.Path(r['Source File']).name for r in counters}, {'gallery.db'})
        self.assertEqual((len(media), len(counters)), (2, 4))

    def test_older_schema(self):
        store(self.root / 'data/data/com.hihonor.photos/databases', 'medialibrary.db', extra='')
        rows = run('honorMediaLibrary', self.root)
        self.assertEqual([(r['Delete Package (as stored)'], r['Delete App Name (as stored)']) for r in rows],
                         [(None, None), (None, None)])

    def test_an_expand_that_is_not_json_empties_its_cell_only(self):
        folder = self.root / 'data/data/com.hihonor.photos/databases'
        store(folder, 'medialibrary.db')
        db = sqlite3.connect(folder / 'medialibrary.db')
        db.execute("UPDATE gallery_media SET expand = '{not json' WHERE hash = 'h2'")
        db.commit()
        db.close()
        self.assertTrue(honor.base.lexis_applied)  # patches/honorMediaLibrary.diff applies to the live public file
        rows = run('honorMediaLibrary', self.root)
        self.assertEqual([(r['Hash (as stored)'], r['Time Zone']) for r in rows], [('h1', 'Europe/Rome'), ('h2', '')])

    def test_counters_with_carved_deleted_row(self):
        store(self.root / 'data/data/com.hihonor.photos/databases', 'medialibrary.db', deleted=[2])
        rows = run('honor_gallery_interactions', self.root)
        carved = [r for r in rows if r['Record Status'] == 'Deleted']
        self.assertEqual(len(rows), 4)
        self.assertEqual([(r['Counter Table'], r['Row ID'] if r['Row ID'] > 0 else 2) for r in carved],
                         [('browser_behaviour_daily', 2)])
        collect = [r for r in rows if r['Counter Table'] == 'browser_behaviour_collect'][0]
        self.assertEqual((collect['Visits'], collect['Last Visit'].year, collect['Path']),
                         (6, 2026, '/storage/emulated/0/DCIM/Camera/a.jpg'))

    def test_wrapper_finds_the_entry_and_file(self):
        for key, info in honor.__artifacts_v2__.items():
            func = getattr(honor, key).__wrapped__
            self.assertEqual(func.__globals__['__artifacts_v2__'][key]['name'], info['name'])
            self.assertEqual((func.__name__, inspect.getfile(func)), (key, honor.__file__))


if __name__ == '__main__':
    unittest.main()
