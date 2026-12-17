"""LEXIS_SamsungFindMyMobileScans: the rows of fmescandvcinfo in fmevalue.db. The table copies the real schema (all
17 columns, seen on a private sample); the two rows are invented values."""
import pathlib
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_SamsungFindMyMobileScans as fmm  # pylint: disable=wrong-import-position

_SCHEMA = ('CREATE TABLE fmescandvcinfo ( _id INTEGER PRIMARY KEY autoincrement, privid TEXT , type TEXT , hopCnt '
           'INTEGER , savetime INTEGER, maxRssi INTEGER, venderid INTEGER , rssi INTEGER, scantime INTEGER, '
           'servicedata TEXT , battery TEXT, e2ee TEXT, paired integer, uwb integer, onlinemode integer, ver INTEGER, '
           'scanCnt INTEGER )')


class Context:
    def __init__(self, files):
        self.files = files

    def get_files_found(self):
        return self.files

    @staticmethod
    def get_seeker():
        return None

    @staticmethod
    def get_relative_path(path):
        return path


def run(files):
    headers, rows, _ = fmm.lexisSamsungFmmScans.__wrapped__(Context(files))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    return [dict(zip(names, r)) for r in rows]


class TestSamsungFmmScans(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()  # pylint: disable=consider-using-with
        folder = pathlib.Path(self.tmp.name) / 'data' / 'user_de' / '0' / 'com.samsung.android.fmm' / 'databases'
        folder.mkdir(parents=True)
        self.db = str(folder / 'fmevalue.db')
        con = sqlite3.connect(self.db)
        con.execute(_SCHEMA)
        con.execute("INSERT INTO fmescandvcinfo VALUES (NULL, 'AAAABBBBCCCC', 'T1', 1, 1700000005000, -1, 7, -60, "
                    "1700000000000, 'abcdef', NULL, 'true', 0, 1, 0, 2, 3)")
        con.execute("INSERT INTO fmescandvcinfo VALUES (NULL, 'DDDDEEEEFFFF0000', 'T1', 0, 1700000100000, -1, 8, -90, "
                    "1700000100000, NULL, NULL, 'false', 1, 0, 0, 1, 1)")
        con.commit()
        con.close()

    def tearDown(self):
        self.tmp.cleanup()

    def test_every_scan_as_stored(self):
        rows = run([self.db])
        self.assertEqual(len(rows), 2)
        first = rows[0]
        self.assertEqual(first['Scan Time'].timestamp(), 1700000000)
        self.assertEqual(first['savetime'].timestamp(), 1700000005)
        self.assertEqual((first['Android User'], first['privid'], first['rssi'], first['e2ee']), ('0', 'AAAABBBBCCCC',
                                                                                                -60, 'true'))
        self.assertEqual((rows[1]['servicedata'], rows[1]['battery']), ('', ''))

    def test_a_damaged_store_is_logged_not_fatal(self):
        bad = pathlib.Path(self.tmp.name) / 'other' / 'fmevalue.db'
        bad.parent.mkdir(parents=True)
        bad.write_bytes(b'not a database' * 100)
        self.assertEqual(len(run([str(bad), self.db])), 2)

    def test_same_database_under_two_storage_views_read_once(self):
        mirror = pathlib.Path(self.tmp.name) / 'data_mirror/data_de/null/0/com.samsung.android.fmm/databases'
        mirror.mkdir(parents=True)
        copy = mirror / 'fmevalue.db'
        copy.write_bytes(pathlib.Path(self.db).read_bytes())
        self.assertEqual(len(run([self.db, str(copy)])), 2)


if __name__ == '__main__':
    unittest.main()
