"""LEXIS_AppleWeather: Weather - Last Fetch by Coordinate reads both lastFetch layouts. The older layout (id, timestamp,
products) is copied from a private sample's schema; the iOS 26 layout adds latitude and longitude. Rows are invented."""
import os
import pathlib
import sqlite3
import sys
import tempfile
import unittest
from unittest import mock

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[2]))
# pylint: disable=wrong-import-position
from scripts.lexis_artifacts import LEXIS_AppleWeather as weather
from scripts.lexis_artifacts.lexis_common import HERE, load
# pylint: enable=wrong-import-position

OLD = 'CREATE TABLE lastFetch (id TEXT NOT NULL, timestamp DOUBLE NOT NULL, products TEXT NOT NULL, PRIMARY KEY (id))'
NEW = ('CREATE TABLE lastFetch (latitude DOUBLE NOT NULL, longitude DOUBLE NOT NULL, id TEXT NOT NULL, '
       'timestamp DOUBLE NOT NULL, products TEXT NOT NULL, PRIMARY KEY (latitude, longitude, id))')


class WeatherFetchTest(unittest.TestCase):
    def _rows(self, module, schema, rows):
        with tempfile.TemporaryDirectory() as tmp:
            path = os.path.join(tmp, 'weather-data.db')
            with sqlite3.connect(path) as db:
                db.execute(schema)
                db.executemany(f'INSERT INTO lastFetch ({",".join(rows[0])}) VALUES ({",".join("?" * len(rows[0]))})',
                               [tuple(r.values()) for r in rows])
            db.close()
            context = mock.Mock()
            context.get_files_found.return_value = [path]
            _, data, _ = module.weatherFetchHistory.__wrapped__(context)
        return [row[1:] for row in data]

    def test_old_layout_pair_from_id(self):
        self.assertTrue(weather.base.lexis_applied)
        rows = [{'id': '10.125,-20.5', 'timestamp': 1_700_000_100.0, 'products': 'a,b'},
                {'id': 'not a pair', 'timestamp': 1_700_000_000.0, 'products': 'c'}]
        self.assertEqual(self._rows(weather.base, OLD, rows), [('', '', 'c'), (10.125, -20.5, 'a,b')])

    def test_new_layout_unchanged(self):
        rows = [{'latitude': 1.5, 'longitude': 2.5, 'id': '1.5,2.5', 'timestamp': 1_700_000_000.0, 'products': 'a'}]
        self.assertEqual(self._rows(weather.base, NEW, rows), [(1.5, 2.5, 'a')])

    def test_premise_public_module_reads_no_old_layout_row(self):
        public = load(HERE.parent / 'artifacts' / 'appleWeather.py', 'apple_weather_public_premise')
        rows = [{'id': '10.125,-20.5', 'timestamp': 1_700_000_100.0, 'products': 'a'}]
        self.assertEqual(self._rows(public, OLD, rows), [])


if __name__ == '__main__':
    unittest.main()
