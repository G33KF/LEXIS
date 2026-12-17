"""lexis_tables.utc and exact: a negative time (-1, which apps store for 'never') is no date, as zero is."""
import pathlib
import sys
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts.lexis_common import HERE, load  # pylint: disable=wrong-import-position

tables = load(HERE / 'lexis_tables.py', 'lexis_tables_helper_test')


class TestTimes(unittest.TestCase):
    def test_negative_and_zero_are_empty(self):
        for value in (-1, '-1000', 0, None, ''):
            self.assertEqual(tables.utc(value), '')
            self.assertEqual(tables.exact(value), '')

    def test_positive_is_a_date(self):
        self.assertEqual(tables.utc(1_700_000_000_000).year, 2023)
        self.assertEqual(tables.exact(1_700_000_000_123).microsecond, 123_000)


if __name__ == '__main__':
    unittest.main()
