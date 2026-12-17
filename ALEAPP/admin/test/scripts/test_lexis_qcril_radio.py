"""LEXIS_QcrilRadio (public qcrilRadio.py with the LEXIS patch): qcril.db tables marked against qcril_prebuilt.db, qcril_backup.db reported only for the rows
qcril.db lacks, an older schema and a missing table tolerated, a second root not doubled, iccid_<slot> files. The
schema is the one measured on the public Android 12 image; every value is invented and built at run time."""
import datetime
import inspect
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_QcrilRadio as radio  # pylint: disable=wrong-import-position

FILE_TIME = 1_600_000_000
SCHEMA = {
    'qcril_manual_prov_table': 'CREATE TABLE qcril_manual_prov_table (ICCID TEXT, USER_PREF INTEGER, '
                               'PRIMARY KEY(ICCID))',
    'qcril_mbn_iccid_exception_table': 'CREATE TABLE qcril_mbn_iccid_exception_table (ICCID TEXT, CARRIER_PREF '
                                       'INTEGER, PRIMARY KEY(ICCID))',
    'qcril_mbn_imsi_exception_table': 'CREATE TABLE qcril_mbn_imsi_exception_table (MCC TEXT, MNC TEXT, '
                                      'CARRIER_PREF INTEGER, PRIMARY KEY(MCC,MNC))',
    'qcril_operator_type_table': 'CREATE TABLE qcril_operator_type_table (MCC TEXT, MNC TEXT, TYPE TEXT, '
                                 'PRIMARY KEY(MCC,MNC))',
    'qcril_properties_table': 'CREATE TABLE qcril_properties_table (property TEXT,value TEXT, PRIMARY KEY(property))',
}


def iccid(n):
    """A synthetic 19-digit card number with the final f the image stores, built at run time."""
    return ''.join(str((n + i) % 10) for i in range(19)) + 'f'


OPERATORS = [('001', '01', '3gpp'), ('001', '02', '3gpp')]
WRITTEN = ('001', '99', '3gpp2')


def store(path, tables, rows):
    path.parent.mkdir(parents=True, exist_ok=True)
    db = sqlite3.connect(path)
    db.execute('PRAGMA secure_delete = OFF')
    for table in tables:
        db.execute(SCHEMA[table] if table in SCHEMA else table)
    for table, values in rows.items():
        for value in values:
            db.execute(f'INSERT INTO {table} VALUES ({", ".join("?" * len(value))})', value)
    db.commit()
    db.close()


def layout(root):
    folder = root / 'data/vendor/radio'
    live = {'qcril_manual_prov_table': [(iccid(1), 1)], 'qcril_operator_type_table': OPERATORS + [WRITTEN],
            'qcril_properties_table': [('qcrildb_version', '13')], 'qcril_mbn_imsi_exception_table': [('001', '01', 7)]}
    store(folder / 'qcril.db', SCHEMA, live)
    store(folder / 'qcril_backup.db', SCHEMA, {**live, 'qcril_manual_prov_table': [(iccid(1), 1), (iccid(2), 0)]})
    store(folder / 'qcril_prebuilt.db', ('qcril_operator_type_table', 'qcril_properties_table'),
          {'qcril_operator_type_table': OPERATORS, 'qcril_properties_table': [('qcrildb_version', '13')]})
    (folder / 'iccid_0').write_bytes(f'{iccid(3)},001,001\0'.encode())


class Info:
    def __init__(self, when):
        self.modification_date = when


class Seeker:
    def __init__(self, root):
        self.file_infos = {str(p): Info(FILE_TIME) for p in root.rglob('*') if p.is_file()}


class Context:
    def __init__(self, root):
        self.root = root

    def get_files_found(self):
        return sorted(str(p) for p in self.root.rglob('*') if p.is_file())

    def get_seeker(self):
        return Seeker(self.root)

    @staticmethod
    def get_relative_path(path):
        return path


def run(root, key):
    headers, rows, _ = getattr(radio, key).__wrapped__(Context(root))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    return [dict(zip(names, r)) for r in rows]


class TestQcrilRadio(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)
        self.logged = []
        self.addCleanup(setattr, radio.base, 'logfunc', radio.base.logfunc)
        radio.base.logfunc = self.logged.append

    def test_operator_rows_marked_against_prebuilt(self):
        layout(self.root)
        rows = run(self.root, 'lexisQcrilOperatorType')
        self.assertEqual(len(rows), 3)
        marks = {(r['MCC'], r['MNC']): r['In qcril_prebuilt.db'] for r in rows}
        self.assertEqual(marks, {('001', '01'): 'yes', ('001', '02'): 'yes', ('001', '99'): 'no'})
        self.assertEqual({r['TYPE (as stored)'] for r in rows}, {'3gpp', '3gpp2'})

    def test_backup_only_rows_that_differ(self):
        layout(self.root)
        rows = run(self.root, 'qcrilManualProvisioning')
        self.assertEqual(list(rows[0]), ['ICCID', 'USER_PREF (as stored)', 'Source File', 'Database File',
                                         'In qcril_prebuilt.db'])
        self.assertEqual([(r['ICCID'], r['USER_PREF (as stored)'], r['Database File']) for r in rows],
                         [(iccid(1), 1, 'qcril.db'), (iccid(2), 0, 'qcril_backup.db (row not in qcril.db)')])
        self.assertEqual({r['In qcril_prebuilt.db'] for r in rows}, {'table absent from qcril_prebuilt.db'})
        self.assertEqual(len(run(self.root, 'lexisQcrilProperties')), 1)
        self.assertEqual(run(self.root, 'lexisQcrilImsiException')[0]['CARRIER_PREF (as stored)'], 7)

    def test_older_schema_and_missing_table(self):
        folder = self.root / 'data/vendor/radio'
        store(folder / 'qcril.db', ('CREATE TABLE qcril_manual_prov_table (ICCID TEXT PRIMARY KEY)',),
              {'qcril_manual_prov_table': [(iccid(4),)]})
        rows = run(self.root, 'qcrilManualProvisioning')
        self.assertEqual([(r['ICCID'], r['USER_PREF (as stored)'], r['In qcril_prebuilt.db']) for r in rows],
                         [(iccid(4), '', 'no qcril_prebuilt.db')])
        self.assertEqual(run(self.root, 'lexisQcrilOperatorType'), [])
        self.assertTrue(any('qcril_operator_type_table' in line for line in self.logged))

    def test_second_root_not_doubled(self):
        layout(self.root / 'one')
        layout(self.root / 'two')
        self.assertEqual(len(run(self.root, 'lexisQcrilOperatorType')), 3)
        self.assertEqual(len(run(self.root, 'radioIccidFile')), 1)

    def test_iccid_file(self):
        layout(self.root)
        (self.root / 'data/vendor/radio/iccid_1').write_bytes(b'not,a list,of,three\0')
        rows = {r['Slot (from file name)']: r for r in run(self.root, 'radioIccidFile')}
        self.assertEqual((rows['0']['ICCID (field 1, as stored)'], rows['0']['Field 2 (as stored)'],
                          rows['0']['Field 3 (as stored)']), (iccid(3), '001', '001'))
        self.assertEqual(rows['0']['File Time (seeker)'],
                         datetime.datetime.fromtimestamp(FILE_TIME, datetime.timezone.utc))
        self.assertEqual((rows['1']['ICCID (field 1, as stored)'], rows['1']['Field 2 (as stored)']),
                         ('not,a list,of,three', ''))
        self.assertTrue(any('iccid_1' in line for line in self.logged))

    def test_wrapper_finds_the_entry_and_file(self):
        for key in radio.__artifacts_v2__:
            func = getattr(radio, key).__wrapped__
            self.assertIn(key, func.__globals__['__artifacts_v2__'])
            self.assertTrue(inspect.getfile(func).endswith('qcrilRadio.py'))
            self.assertEqual(func.__module__, radio.__name__)  # reported as run by the LEXIS module
        self.assertEqual(radio.__artifacts_v2__['radioIccidFile']['name'], 'Radio - ICCID File')
        self.assertTrue(getattr(radio.base, 'lexis_applied', False), 'patches/qcrilRadio.diff no longer applies')
        self.assertEqual(sorted(radio.__artifacts_v2__), ['lexisQcrilIccidException', 'lexisQcrilImsiException',
                                                          'lexisQcrilOperatorType', 'lexisQcrilProperties',
                                                          'qcrilManualProvisioning', 'radioIccidFile'])


if __name__ == '__main__':
    unittest.main()
