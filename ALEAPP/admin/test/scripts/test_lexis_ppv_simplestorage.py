"""The public PrivatePhotoVault and SimpleStorage_applaunch (LEXIS's overrides were dropped once upstream read
Video Thumbnail Path, every store, and skipped a build without the table): the old and the new schema both read, a
missing column blank, a missing table absent instead of an error, one store per Android user. Synthetic values only."""
import fnmatch
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
# pylint: disable=wrong-import-position
from scripts.artifacts import SimpleStorage_applaunch as ss
from scripts.artifacts import PrivatePhotoVault as ppv

PPV_NEW = ('CREATE TABLE MediaFile (uid TEXT PRIMARY KEY, bucket_id TEXT, file_path TEXT, thumbnail_path TEXT, '
           'mime_type TEXT, image_width INTEGER, image_height INTEGER, is_favourite INTEGER, is_deleted INTEGER, '
           'view_count INTEGER, encryption_key TEXT, local_iv TEXT, creation_date TEXT)')
PPV_OLD = ('CREATE TABLE MediaFile (uid TEXT PRIMARY KEY, album_id TEXT, file_path TEXT, bucket_id TEXT, '
           'is_favourite INTEGER, is_deleted INTEGER, deleted_time TEXT, encryption_key TEXT, local_iv TEXT, '
           'mime_type TEXT, thumbnail_path TEXT, video_thumbnail_path TEXT, trashed_date TEXT, creation_date TEXT, '
           'favourite_date TEXT)')
T0 = 17 * 10 ** 11   # a launch time in milliseconds (2023-11-14)
ECHO = ('CREATE TABLE EchoAppLaunchMetricsEvents (id INTEGER PRIMARY KEY, timestampMillis INTEGER, '
        'packageName TEXT, launchLocationId INTEGER)')


class Context:
    def __init__(self, root, module, key):
        globs = module.__artifacts_v2__[key]['paths']
        globs = (globs,) if isinstance(globs, str) else globs
        self.found = sorted(str(p) for p in root.rglob('*')
                            if p.is_file() and any(fnmatch.fnmatchcase(p.as_posix(), g) for g in globs))

    def get_files_found(self):
        return self.found

    @staticmethod
    def get_relative_path(path):
        return path


def db(path, *sql):
    path.parent.mkdir(parents=True, exist_ok=True)
    con = sqlite3.connect(path)
    for s in sql:
        con.execute(s)
    con.commit()
    con.close()


def run(module, key, root):
    headers, rows, _ = getattr(module, key).__wrapped__(Context(root, module, key))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    assert all(len(r) == len(names) for r in rows)
    return [dict(zip(names, r)) for r in rows]


class DriftTests(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())

    def tearDown(self):
        shutil.rmtree(self.root, ignore_errors=True)

    def test_media_of_the_newer_and_the_older_build_both_read(self):
        dbs = self.root / 'data' / 'user'
        db(dbs / '0' / 'com.enchantedcloud.photovault' / 'databases' / 'ppv.db', PPV_NEW,
           "INSERT INTO MediaFile VALUES ('a', 'albums', '/f/a', '/t/a', 'image/jpeg', 640, 480, 1, 0, 3, 'k', 'iv', "
           "'2024-01-02T03:04:05.12+00:00')")
        db(dbs / '10' / 'com.enchantedcloud.photovault' / 'databases' / 'ppv.db', PPV_OLD,
           "INSERT INTO MediaFile VALUES ('b', 'x', '/f/b', 'albums', 0, 1, '2022-05-06T07:08:09Z', 'k2', 'iv2', "
           "'video/mp4', '/t/b', '/v/b', '2022-05-06T07:08:10Z', '2022-05-01T00:00:00Z', NULL)")
        rows = sorted(run(ppv, 'private_photo_vault_media', self.root), key=lambda r: r['File Path'])
        self.assertEqual([r['File Path'] for r in rows], ['/f/a', '/f/b'])
        new, old = rows
        self.assertEqual((new['Image Width'], new['Image Height'], new['View Count'], new['Favourite']),
                         (640, 480, 3, 'Yes'))
        self.assertEqual(str(new['Created']), '2024-01-02 03:04:05.120000+00:00')
        self.assertEqual((old['Image Width'], old['View Count'], old['Deleted'], old['Video Thumbnail Path']),
                         (None, None, 'Yes', '/v/b'))  # a column the build lacks: NULL, shown blank
        self.assertEqual((old['Deleted Time (As Stored)'], old['Trashed Date (As Stored)']),
                         ('2022-05-06T07:08:09Z', '2022-05-06T07:08:10Z'))

    def test_app_launches_read_where_the_table_exists_and_a_build_without_it_adds_none(self):
        dbs = self.root / 'data' / 'user'
        db(dbs / '0' / 'com.google.android.as' / 'databases' / 'SimpleStorage',
           'CREATE TABLE Packages (packageName TEXT PRIMARY KEY, loggablePackageName TEXT)')
        db(dbs / '10' / 'com.google.android.as' / 'databases' / 'SimpleStorage', ECHO,
           f"INSERT INTO EchoAppLaunchMetricsEvents VALUES (1, {T0}, 'com.example.app', 4)",
           f"INSERT INTO EchoAppLaunchMetricsEvents VALUES (2, {T0 + 60_000}, 'com.example.app', 99)")
        rows = run(ss, 'SimpleStorage_applaunch', self.root)
        self.assertEqual([(r['Raw Timestamp Millis'], r['Launched From']) for r in rows],
                         [(T0, 'App Drawer'), (T0 + 60_000, 99)])
        self.assertEqual([r['Android User'] for r in rows], ['10', '10'])
        self.assertEqual(run(ss, 'SimpleStorage_applaunch', self.root / 'data' / 'user' / '0'), [])


if __name__ == '__main__':
    unittest.main()
