"""LEXIS_Wellbeing: the public Digital Wellbeing - App Settings (patches/wellbeing.diff) from app_config (apps +
suspensions), one store per Android user, a store without suspensions still read, an unreadable store logged and
skipped, and (LEXIS) every package listed, a timer that is not a number shown as stored, a warning time out of range
blank. The table and column names are those of app_config; every value is invented."""
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_Wellbeing as wb  # pylint: disable=wrong-import-position

APPS = ('CREATE TABLE apps (_id INTEGER PRIMARY KEY, package_name TEXT, is_system INTEGER, allow_suspend INTEGER, '
        'limit_millis INTEGER, last_warning_epoch_millis INTEGER)')
SUSPENSIONS = 'CREATE TABLE suspensions (_id INTEGER PRIMARY KEY, package_id INTEGER, reason INTEGER)'
T0 = 17 * 10 ** 11   # a warning time in milliseconds (2023-11-14)


class Context:
    def __init__(self, files):
        self.files = [str(f) for f in files]

    def get_files_found(self):
        return self.files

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
    return path


class WellbeingAppsTests(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())

    def tearDown(self):
        shutil.rmtree(self.root, ignore_errors=True)

    def store(self, user):
        return self.root / 'data' / 'user' / user / 'com.google.android.apps.wellbeing' / 'databases' / 'app_config'

    def test_apps_of_every_user_with_timer_and_pause(self):
        owner = db(self.store('0'), APPS, SUSPENSIONS,
                   f"INSERT INTO apps VALUES (1, 'com.example.chat', 0, 1, 1800000, {T0})",
                   "INSERT INTO apps VALUES (2, 'com.example.system', 1, 0, 0, 0)",
                   "INSERT INTO suspensions VALUES (1, 1, 2)")
        work = db(self.store('10'), APPS, "INSERT INTO apps VALUES (1, 'com.example.work', 0, 1, NULL, NULL)")
        broken = self.store('11')
        broken.parent.mkdir(parents=True)
        broken.write_bytes(b'not a database')
        headers, rows, source = wb.get_wellbeing_apps.__wrapped__(Context([owner, work, broken]))  # pylint: disable=no-member
        self.assertEqual(len(headers), 7)     # the public columns: Last Timer Warning, Android User, Package Name, ...
        self.assertEqual(rows[0][1:], ('0', 'com.example.chat', 0, 1, 30.0, '2'))
        self.assertEqual(rows[0][0].timestamp(), T0 / 1000)
        self.assertEqual(rows[1], ('', '0', 'com.example.system', 1, 0, '', ''))   # LEXIS: listed with no value
        self.assertEqual(rows[2], ('', '10', 'com.example.work', 0, 1, '', ''))    # no suspensions table
        self.assertEqual(source.split('\n')[:2], [str(owner), str(work)])

    def test_out_of_range_values_do_not_stop_the_other_rows(self):
        store = db(self.store('0'), APPS,
                   "INSERT INTO apps VALUES (1, 'com.example.bad', 0, 1, 'x', 99999999999999999)",
                   f"INSERT INTO apps VALUES (2, 'com.example.good', 0, 1, 60000, {T0})")
        _, rows, _ = wb.get_wellbeing_apps.__wrapped__(Context([store]))  # pylint: disable=no-member
        self.assertEqual((rows[0][5], rows[0][0]), ('x', ''))   # shown as stored / no date
        self.assertEqual(rows[1][5], 1.0)

    def test_extends_the_public_module(self):
        # every key of the public module, published from the patched copy (the events keys unchanged)
        self.assertEqual(sorted(wb.__artifacts_v2__), ['get_wellbeing', 'get_wellbeing_apps', 'get_wellbeing_url'])
        self.assertTrue(wb.base.lexis_applied)


if __name__ == '__main__':
    unittest.main()
