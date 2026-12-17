"""mapsSync: the route request's first and last waypoints give Journey From and Journey To, in stored order (public
module, merged upstream). LEXIS_MapsSync keeps the public columns and values and adds Journey Position Not Valid,
naming the endpoint whose stored position is out of range, NaN, infinite or 0,0."""
import os
import pathlib
import sqlite3
import struct
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[2]))
from scripts.artifacts import mapsSync as public  # pylint: disable=wrong-import-position
from scripts.lexis_artifacts.LEXIS_MapsSync import base as lexis  # pylint: disable=wrong-import-position


def _key(number, wire):
    return bytes([number << 3 | wire])


def _len(number, payload):
    return _key(number, 2) + bytes([len(payload)]) + payload


def _waypoint(lat=None, lon=None, extra=b''):
    """A made-up waypoint: field 3 holding latitude (1) and longitude (2) as doubles, as the observed layout."""
    pos = b''
    if lat is not None:
        pos += _key(1, 1) + struct.pack('<d', lat)
    if lon is not None:
        pos += _key(2, 1) + struct.pack('<d', lon)
    return _len(1, extra + _len(3, pos))


MILAN, BOLOGNA, ROME = (45.4642, 9.19), (44.4949, 11.3426), (41.9028, 12.4964)


class Context:
    def __init__(self, files):
        self.files = files

    def get_files_found(self):
        return self.files

    @staticmethod
    def get_relative_path(path):
        return path


class TestMapsSyncJourneys(unittest.TestCase):
    def test_waypoints_in_stored_order(self):
        blob = _waypoint(*MILAN, extra=_len(2, b'x')) + _waypoint(*BOLOGNA) + _waypoint(*ROME) + _key(4, 0) + b'\x01'
        self.assertEqual(public._journey_columns(blob), (3, *MILAN, *ROME))  # pylint: disable=protected-access

    def test_two_waypoints_needed_and_positions_as_stored(self):
        cols = public._journey_columns  # pylint: disable=protected-access
        self.assertEqual(cols(_waypoint(*MILAN)), (1, None, None, None, None))           # one waypoint: no From/To
        self.assertEqual(cols(_waypoint(0.0, 0.0) + _waypoint(*ROME)), (2, 0.0, 0.0, *ROME))
        self.assertEqual(cols(_waypoint(MILAN[0]) + _waypoint(91.0, 1.0)), (2, MILAN[0], None, 91.0, 1.0))
        self.assertEqual(cols(None), (None,) * 5)
        self.assertEqual(cols(b'\x0a\x7f\x01'), (None,) * 5)                          # truncated: not a message

    def test_artifact_rows(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = os.path.join(tmp, 'MapsSync_0.0.1')
            con = sqlite3.connect(path)
            con.executescript('''
                CREATE TABLE ZHISTORYITEM (Z_PK INTEGER PRIMARY KEY, Z_ENT INTEGER, ZCREATETIME REAL,
                    ZMODIFICATIONTIME REAL, ZQUERY TEXT, ZLOCATIONDISPLAY TEXT, ZLATITUDE REAL, ZLONGITUDE REAL,
                    ZLATITUDE1 REAL, ZLONGITUDE1 REAL, ZROUTEREQUESTSTORAGE BLOB, ZMAPITEM INTEGER);
                CREATE TABLE ZMIXINMAPITEM (Z_PK INTEGER PRIMARY KEY, ZMAPITEMSTORAGE BLOB);''')
            con.execute('INSERT INTO ZHISTORYITEM VALUES (1, 15, 0, 0, NULL, NULL, NULL, NULL, NULL, NULL, ?, NULL)',
                        (_waypoint(*MILAN) + _waypoint(*ROME),))
            con.execute('INSERT INTO ZHISTORYITEM VALUES (2, 16, 0, 0, \'q\', NULL, 45.0, 9.0, NULL, NULL, NULL, NULL)')
            con.commit()
            con.close()
            headers, rows, source = public.mapsSync.__wrapped__(Context([path]))
        h = [x[0] if isinstance(x, tuple) else x for x in headers]
        self.assertEqual(len(h), len(rows[0]))
        by_pk = {r[h.index('Item Number')]: dict(zip(h, r)) for r in rows}
        self.assertEqual([by_pk[1][c] for c in ('Journey Waypoints', 'Journey From Latitude', 'Journey From Longitude',
                                                 'Journey To Latitude', 'Journey To Longitude')], [2, *MILAN, *ROME])
        self.assertIsNone(by_pk[2]['Journey Waypoints'])
        self.assertEqual(by_pk[2]['Latitude'], 45.0)
        self.assertEqual(source, path)


class TestLexisPositionNotValid(unittest.TestCase):
    def test_flag(self):
        flag = lexis._lexis_not_valid  # pylint: disable=protected-access
        self.assertEqual(flag((2, *MILAN, *ROME)), '')
        self.assertEqual(flag((2, 0.0, 0.0, *ROME)), 'From')
        self.assertEqual(flag((2, *MILAN, 91.0, 1.0)), 'To')
        self.assertEqual(flag((2, float('nan'), 1.0, 1.0, float('inf'))), 'From, To')
        self.assertEqual(flag((2, MILAN[0], None, None, None)), '')  # a missing position is not flagged
        self.assertEqual(flag((None,) * 5), '')

    def test_public_columns_first(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = os.path.join(tmp, 'MapsSync_0.0.1')
            con = sqlite3.connect(path)
            con.executescript('''
                CREATE TABLE ZHISTORYITEM (Z_PK INTEGER PRIMARY KEY, Z_ENT INTEGER, ZCREATETIME REAL,
                    ZMODIFICATIONTIME REAL, ZQUERY TEXT, ZLOCATIONDISPLAY TEXT, ZLATITUDE REAL, ZLONGITUDE REAL,
                    ZLATITUDE1 REAL, ZLONGITUDE1 REAL, ZROUTEREQUESTSTORAGE BLOB, ZMAPITEM INTEGER);''')
            con.execute('INSERT INTO ZHISTORYITEM VALUES (1, 15, 0, 0, NULL, NULL, NULL, NULL, NULL, NULL, ?, NULL)',
                        (_waypoint(0.0, 0.0) + _waypoint(*ROME),))
            con.commit()
            con.close()
            pub_h, pub_rows, _ = public.mapsSync.__wrapped__(Context([path]))
            lex_h, lex_rows, _ = lexis.mapsSync.__wrapped__(Context([path]))
        self.assertEqual(list(lex_h[:len(pub_h)]), list(pub_h))
        self.assertEqual(lex_h[-1], 'Journey Position Not Valid')
        self.assertEqual(lex_rows[0][:len(pub_h)], pub_rows[0])
        self.assertEqual(lex_rows[0][-1], 'From')


if __name__ == '__main__':
    unittest.main()
