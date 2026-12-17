"""LEXIS_ColorOSCalculator: the public googleCalculator (which reads the ColorOS Expressions.db too) with Stored Bytes
and carving: one store per Android user, deleted expressions carved. The table copies the real schema of Expressions.db
expressions; every row value is invented. The decode itself is tested by test_google_calculator.py."""
import inspect
import pathlib
import shutil
import sqlite3
import struct
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_ColorOSCalculator as calc  # pylint: disable=wrong-import-position


def utf(text):
    raw = text.encode()
    return struct.pack('>H', len(raw)) + raw


def const(whole, fraction=None, exponent=None):
    flags = (1 if fraction is not None else 0) | (2 if exponent is not None else 0)
    return (b'\0' + utf(whole) + struct.pack('>b', flags) + (utf(fraction) if fraction is not None else b'')
            + (struct.pack('>i', exponent) if exponent is not None else b''))


def expr(*tokens):
    return struct.pack('>i', len(tokens)) + b''.join(tokens)


def store(folder, rows, deleted=()):
    folder.mkdir(parents=True)
    db = sqlite3.connect(folder / 'Expressions.db')
    db.execute('PRAGMA secure_delete = OFF')
    db.execute('CREATE TABLE expressions (_id INTEGER PRIMARY KEY,expression BLOB,flags INTEGER,timeStamp INTEGER)')
    db.executemany('INSERT INTO expressions VALUES (?, ?, 2, ?)',
                   [(i, blob, 1784721600000 + i) for i, blob in rows])
    for i in deleted:
        db.execute('DELETE FROM expressions WHERE _id = ?', (i,))
    db.commit()
    db.close()


class Seeker:
    def __init__(self, root):
        self.root = root

    def search(self, pattern):
        return [str(p) for p in self.root.rglob('*') if p.is_file() and pathlib.PurePath(str(p).replace('\\', '/')).match(pattern)]


class Context:
    def __init__(self, root):
        self.root = root
        self.found = sorted(str(p) for p in root.rglob('*.db'))

    def get_files_found(self):
        return self.found

    def get_seeker(self):
        return Seeker(self.root)

    @staticmethod
    def get_relative_path(path):
        return path


def run(root):
    headers, rows, _ = getattr(calc, 'google_calculator_history').__wrapped__(Context(root))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    return [dict(zip(names, r)) for r in rows]


class TestCalculatorArtifact(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)

    def test_rows(self):
        store(self.root / 'data/data/com.coloros.calculator/databases',
              [(1, expr(const('2'), b'+', const('2'))), (-10, expr(const('9'))), (2, b'\x01\x02')])
        rows = {r['Row ID']: r for r in run(self.root)}
        self.assertEqual((rows[1]['Expression'], rows[1]['App'], rows[1]['Saved'].year), ('2+2', 'ColorOS Calculator', 2026))
        self.assertEqual(rows[1]['Stored Bytes'], expr(const('2'), b'+', const('2')).hex())
        self.assertEqual((rows[2]['Expression'], rows[2]['Stored Bytes']), ('', '0102'))
        self.assertEqual(rows[1]['Flags (as stored)'], 2)   # public leaves the derived columns blank for ColorOS
        self.assertTrue(rows[2]['Decode Status'].startswith('not decoded'))

    def test_wrapper_finds_the_entry_and_file(self):
        func = getattr(calc, 'google_calculator_history').__wrapped__
        self.assertEqual(func.__globals__['__artifacts_v2__']['google_calculator_history']['name'],
                         'Calculator - History')
        self.assertEqual(list(calc.__artifacts_v2__), ['google_calculator_history'])
        self.assertEqual(inspect.getfile(func), calc.__file__)

    def test_one_store_per_android_user(self):
        rows = [(i, expr(const(str(i) * 30), b'+', const('1'))) for i in (1, 2)]
        store(self.root / 'data/data/com.coloros.calculator/databases', rows)
        shutil.copytree(self.root / 'data/data/com.coloros.calculator', self.root / 'data/user/0/com.coloros.calculator')
        store(self.root / 'data/user/10/com.coloros.calculator/databases', rows[:1])
        self.assertEqual(len(run(self.root)), 2 + 1)

    def test_deleted_expression_carved(self):
        rows = [(i, expr(const(str(i) * 40), b'*', const('7' * 20))) for i in (1, 2, 3)]
        store(self.root / 'data/data/com.coloros.calculator/databases', rows, deleted=[2])
        carved = [r for r in run(self.root) if r['Record Status'] == 'Deleted']
        self.assertEqual([r['Expression'] for r in carved], ['2' * 40 + '*' + '7' * 20])


if __name__ == '__main__':
    unittest.main()
