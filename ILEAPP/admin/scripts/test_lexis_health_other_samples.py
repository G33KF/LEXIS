"""LEXIS_HealthOtherSamples lists the samples health.py leaves out, each with its reason, and none it lists."""
import pathlib
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[2]))
from scripts.lexis_artifacts import LEXIS_HealthOtherSamples as lexis  # pylint: disable=wrong-import-position

SCHEMA = '''
CREATE TABLE samples (data_id INTEGER PRIMARY KEY, start_date REAL, end_date REAL, data_type INTEGER);
CREATE TABLE quantity_samples (data_id INTEGER PRIMARY KEY, quantity REAL, original_quantity REAL, original_unit INTEGER);
CREATE TABLE unit_strings (ROWID INTEGER PRIMARY KEY, unit_string TEXT);
CREATE TABLE category_samples (data_id INTEGER PRIMARY KEY, value INTEGER);
CREATE TABLE objects (data_id INTEGER PRIMARY KEY, provenance INTEGER, type INTEGER, creation_date REAL);
CREATE TABLE data_provenances (ROWID INTEGER PRIMARY KEY, origin_product_type TEXT, source_id INTEGER);
CREATE TABLE metadata_keys (ROWID INTEGER PRIMARY KEY, key TEXT);
CREATE TABLE metadata_values (object_id INTEGER, key_id INTEGER, string_value TEXT, numerical_value REAL);
'''

# made-up samples: (data_id, data_type, quantity or None, category value or None, object type, product)
SAMPLES = [
    (1, 3, 70.0, None, 1, 'iPhone'),       # weight: listed
    (2, 5, 1.2, None, 1, 'Watch6,1'),      # heart rate, type 1: listed
    (3, 5, 1.1, None, 2, 'Watch6,1'),      # heart rate, type 2: other
    (4, 187, 1.3, None, 1, 'iPhone'),      # walking speed: other
    (5, 63, None, 3, 1, 'Watch6,1'),       # Watch sleep CORE: listed
    (6, 63, None, 0, 1, 'iPhone'),         # in bed from the phone: other
    (7, 118, None, None, 1, 'Watch6,1'),   # resting heart rate without quantity: other
    (8, 173, 70.0, None, 1, 'iPhone'),     # headphone, transient key only: other
    (9, 173, 71.0, None, 1, 'iPhone'),     # headphone, no metadata: listed
    (10, 7, 100.0, None, 1, None),         # steps without provenance: other
]


class Context:
    def __init__(self, files):
        self.files = files

    def get_source_file_path(self, name):
        return self.files.get(name)


class TestOtherSamples(unittest.TestCase):
    def run_on(self, with_healthdb):
        directory = tempfile.mkdtemp()
        secure = pathlib.Path(directory) / 'healthdb_secure.sqlite'
        con = sqlite3.connect(secure)
        con.executescript(SCHEMA)
        for data_id, data_type, quantity, value, object_type, product in SAMPLES:
            con.execute('INSERT INTO samples VALUES (?, ?, ?, ?)', (data_id, 600.0 * data_id, 600.0 * data_id + 60, data_type))
            if quantity is not None:
                con.execute('INSERT INTO quantity_samples VALUES (?, ?, ?, NULL)', (data_id, quantity, quantity))
            if value is not None:
                con.execute('INSERT INTO category_samples VALUES (?, ?)', (data_id, value))
            provenance = data_id if product else None
            con.execute('INSERT INTO objects VALUES (?, ?, ?, ?)', (data_id, provenance, object_type, 600.0 * data_id))
            if product:
                con.execute('INSERT INTO data_provenances VALUES (?, ?, 1)', (data_id, product))
        con.execute('INSERT INTO metadata_keys VALUES (1, ?)', (lexis.TRANSIENT,))
        con.execute('INSERT INTO metadata_values VALUES (8, 1, NULL, 1)')
        con.commit()
        con.close()
        files = {'healthdb_secure.sqlite': str(secure)}
        if with_healthdb:
            healthdb = pathlib.Path(directory) / 'healthdb.sqlite'
            con = sqlite3.connect(healthdb)
            con.execute('CREATE TABLE sources (ROWID INTEGER PRIMARY KEY, name TEXT)')
            con.execute("INSERT INTO sources VALUES (1, 'Watch of the user')")
            con.commit()
            con.close()
            files['healthdb.sqlite'] = str(healthdb)
        return lexis.health_other_samples.__wrapped__(Context(files))

    def test_only_samples_health_py_leaves_out_with_reason_and_name(self):
        headers, rows, _ = self.run_on(with_healthdb=True)
        names = [h if isinstance(h, str) else h[0] for h in headers]
        by_id = {r[names.index('Data ID')]: r for r in rows}
        self.assertEqual(sorted(by_id), [3, 4, 6, 7, 8, 10])
        self.assertEqual(by_id[4][names.index('Data Type Name')], 'Walking Speed')
        self.assertEqual(by_id[3][names.index('Not in another artifact because')], 'Heart rate whose object type is 2 or not recorded')
        self.assertEqual(by_id[8][names.index('Metadata')], f'{lexis.TRANSIENT}=1.0')
        self.assertEqual(by_id[4][names.index('Source Name')], 'Watch of the user')
        self.assertEqual(str(by_id[4][0]), '2001-01-01 00:40:00+00:00')

    def test_without_healthdb_the_source_name_is_empty(self):
        _, rows, _ = self.run_on(with_healthdb=False)
        self.assertEqual(len(rows), 6)
        self.assertTrue(all(r[12] is None for r in rows))


if __name__ == '__main__':
    unittest.main()
