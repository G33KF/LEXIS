"""LEXIS_SamsungSecureWifi: the eventlog of secure_wifi.db in time order. The table copies the real schema (seen on a
private sample); its two rows are invented."""
import pathlib
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_SamsungSecureWifi as sw  # pylint: disable=wrong-import-position


class Context:
    def __init__(self, files):
        self.files = files

    def get_files_found(self):
        return self.files

    @staticmethod
    def get_relative_path(path):
        return path


class TestSecureWifi(unittest.TestCase):
    def test_events_in_time_order(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = str(pathlib.Path(tmp) / 'secure_wifi.db')
            con = sqlite3.connect(path)
            con.execute('CREATE TABLE eventlog (_id INTEGER PRIMARY KEY, event_id INTEGER, time_stamp INTEGER, extra TEXT)')
            con.execute("INSERT INTO eventlog VALUES (1, 1, 1700000002000, 'android.intent.action.TIME_SET')")
            con.execute("INSERT INTO eventlog VALUES (2, 1, 1700000001000, 'android.intent.action.LOCKED_BOOT_COMPLETED')")
            con.commit()
            con.close()
            headers, rows, _ = sw.lexisSamsungSecureWifiEvents.__wrapped__(Context([path]))
        self.assertEqual(len(headers), 5)
        self.assertEqual([r[1] for r in rows], ['android.intent.action.LOCKED_BOOT_COMPLETED',
                                                'android.intent.action.TIME_SET'])
        self.assertEqual(rows[0][0].year, 2023)

    def test_same_database_under_two_storage_views_read_once(self):
        with tempfile.TemporaryDirectory() as tmp:
            paths = []
            for view in ('data/data', 'data/user/0'):
                folder = pathlib.Path(tmp) / view / 'com.samsung.android.fast/databases'
                folder.mkdir(parents=True)
                paths.append(str(folder / 'secure_wifi.db'))
                con = sqlite3.connect(paths[-1])
                con.execute('CREATE TABLE eventlog (_id INTEGER PRIMARY KEY, event_id INTEGER, time_stamp INTEGER, '
                            'extra TEXT)')
                con.execute("INSERT INTO eventlog VALUES (1, 1, 1700000001000, 'android.intent.action.TIME_SET')")
                con.commit()
                con.close()
            _, rows, _ = sw.lexisSamsungSecureWifiEvents.__wrapped__(Context(paths))
        self.assertEqual(len(rows), 1)


if __name__ == '__main__':
    unittest.main()
