"""LEXIS_WePlanSdk: the records of weplan_sdk_data.db with their position, cell, Wi-Fi and SIM, and the access points
of its Wi-Fi scans. The tables copy the columns of the real schema (seen on a private sample) that the module reads;
every value is invented."""
import json
import pathlib
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_WePlanSdk as wp  # pylint: disable=wrong-import-position

_COMMON = ('location text, cell text, cell_fallback text, wifi text, trigger text, _id integer primary key, '
           'timestamp integer, timezone text, sim_connection_status text')
_LOC = json.dumps({'latitude': 45.1, 'longitude': 9.2, 'timestamp': 1700000000000, 'accuracy': 5.0,
                   'altitude': 100.0, 'speed': 1.5, 'bearing': 90.0, 'provider': 'fused', 'isMock': False})
_LTE = json.dumps({'type': 4, 'identity': {'mcc': 1, 'mnc': 2, 'ci': 3, 'tac': 4, 'operatorNameShort': 'Op'},
                   'signalStrength': {'dbm': -80, 'timingAdvance': 5}})
_GSM = json.dumps({'type': 2, 'identity': {'mcc': 1, 'mnc': 2, 'cid': 7, 'lac': 8}, 'signalStrength': {'dbm': -90}})


class Context:
    def __init__(self, files):
        self.files = files

    def get_files_found(self):
        return self.files

    @staticmethod
    def get_relative_path(path):
        return path


def run(files, key):
    headers, rows, _ = getattr(wp, key).__wrapped__(Context(files))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    return [dict(zip(names, r)) for r in rows]


class TestWePlan(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()  # pylint: disable=consider-using-with
        folder = pathlib.Path(self.tmp.name) / 'data' / 'com.example.app' / 'databases'
        folder.mkdir(parents=True)
        self.db = str(folder / 'weplan_sdk_data.db')
        con = sqlite3.connect(self.db)
        con.execute(f'CREATE TABLE location_cell (cell_id text, {_COMMON})')
        con.execute(f'CREATE TABLE pos (scan_wifi text, {_COMMON})')
        con.execute(f'CREATE TABLE phone_call (timestamp_call_start integer, phone_call_type integer, duration_4g '
                    f'integer, volte integer, voWifi integer, {_COMMON})')
        con.execute('CREATE TABLE preference (_id integer, key text, value text)')  # no location: not a record
        sim = json.dumps({'simOperatorName': 'SIM', 'networkOperatorName': 'NET'})
        con.execute("INSERT INTO location_cell VALUES ('3', ?, ?, NULL, ?, 'Location', 1, 1700000001000, 'Europe/Rome', ?)",
                    (_LOC, _LTE, json.dumps({'bssid': 'aa:bb:cc:dd:ee:fx', 'wifiProvider': 'ISP'}), sim))
        con.execute("INSERT INTO pos VALUES (?, ?, 'null', ?, NULL, 'Profile', 1, 1700000002000, 'UTC', NULL)",
                    (json.dumps([{'bssid': '11:22:33:44:55:6x', 'rssi': -50, 'frequency': 2437, 'security': '[ESS]'}]),
                     _LOC, _GSM))
        con.execute("INSERT INTO phone_call VALUES (1700000003000, 3, 1500, 0, 0, NULL, NULL, ?, NULL, 'Call', 1, "
                    "1700000004000, 'UTC', NULL)", (_LTE,))
        con.execute("INSERT INTO preference VALUES (1, 'k', 'v')")
        con.commit()
        con.close()

    def tearDown(self):
        self.tmp.cleanup()

    def test_every_record_with_position_cell_and_network(self):
        rows = {r['Record']: r for r in run([self.db], 'lexisWePlanRecords')}
        self.assertEqual(set(rows), {'location_cell', 'pos', 'phone_call'})
        lte = rows['location_cell']
        self.assertEqual((lte['Latitude'], lte['Longitude'], lte['Cell ID'], lte['Area (TAC/LAC)']), (45.1, 9.2, 3, 4))
        self.assertEqual((lte['Signal (dBm)'], lte['Timing Advance (as stored)'], lte['Mock Location']), (-80, 5, 'false'))
        self.assertEqual((lte['Wi-Fi BSSID (as stored)'], lte['SIM Operator'], lte['App']),
                         ('aa:bb:cc:dd:ee:fx', 'SIM', 'com.example.app'))
        self.assertEqual(lte['Time'].year, 2023)
        gsm = rows['pos']  # cell empty: its fallback, with the GSM identity names
        self.assertEqual((gsm['Radio Type (as stored)'], gsm['Cell ID'], gsm['Area (TAC/LAC)']), (2, 7, 8))
        call = rows['phone_call']  # no location stored: the call is kept without a position
        self.assertEqual(call['Latitude'], '')
        self.assertIn('call type 3 (as stored)', call['Details'])
        self.assertIn('4g 1500 ms', call['Details'])

    def test_access_points_of_the_scans(self):
        rows = run([self.db], 'lexisWePlanWifiScans')
        self.assertEqual([(r['BSSID (as stored)'], r['Signal (dBm)'], r['Record']) for r in rows],
                         [('11:22:33:44:55:6x', -50, 'pos')])

    def test_a_damaged_store_is_logged_not_fatal(self):
        bad = pathlib.Path(self.tmp.name) / 'other' / 'databases' / 'weplan_sdk_data.db'
        bad.parent.mkdir(parents=True)
        bad.write_bytes(b'not a database' * 100)
        rows = run([str(bad), self.db], 'lexisWePlanRecords')
        self.assertEqual(len(rows), 3)

    def test_same_database_under_two_storage_views_read_once(self):
        paths = []
        for view in ('data/data', 'data/user/0'):
            folder = pathlib.Path(self.tmp.name) / view / 'com.example.app' / 'databases'
            folder.mkdir(parents=True)
            paths.append(str(folder / 'weplan_sdk_data.db'))
            pathlib.Path(paths[-1]).write_bytes(pathlib.Path(self.db).read_bytes())
        self.assertEqual(len(run(paths, 'lexisWePlanRecords')), 3)


if __name__ == '__main__':
    unittest.main()
