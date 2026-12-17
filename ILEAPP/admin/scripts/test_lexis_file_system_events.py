"""LEXIS_FileSystemEvents: once an artifact has read the shared FSEvents cache, nothing holds the cache file open, so it
can be deleted (a rebuild, the exit). The cache rows are invented; the table has the module's own layout."""
import os
import pathlib
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[2]))
# pylint: disable=wrong-import-position
from scripts.artifacts import fileSystemEvents as upstream
from scripts.lexis_artifacts import LEXIS_FileSystemEvents


class _Result:
    def __init__(self):
        self.rows = []

    def add_row(self, row):
        self.rows.append(row)

    def set_source_path(self, _):
        pass


class _Context:
    @staticmethod
    def create_artifact_result(headers):  # pylint: disable=unused-argument
        return _Result()


def _cache():
    """A cache file as _build_cache writes it, with two invented events."""
    descriptor, path = tempfile.mkstemp(prefix='lexis_fsevents_test_', suffix='.sqlite')
    os.close(descriptor)
    db = sqlite3.connect(path)
    db.execute('CREATE TABLE events (event_id, path TEXT, event_flags TEXT, event_flags_hex TEXT, item_type TEXT, '
               'node_id, record_extra INTEGER, format_version TEXT, source_file TEXT, interest_mask INTEGER)')
    db.executemany('INSERT INTO events VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)',
                   [(1, 'private/var/mobile/a', 'Created', '0x01', 'File', 10, None, '2', 'x/.fseventsd/1', 1),
                    (2, 'private/var/mobile/b', 'Removed', '0x02', 'File', 11, None, '2', 'x/.fseventsd/1', 2)])
    db.commit()
    db.close()
    return path


def _read_then_delete(module):
    """Rows the module reads from a cache, and whether the file can then be deleted."""
    path = _cache()
    saved = module._build_cache  # pylint: disable=protected-access
    module._build_cache = lambda context: path  # pylint: disable=protected-access
    try:
        rows = module._report_rows(_Context(), 1).rows  # pylint: disable=protected-access
    except BaseException:
        import gc  # pylint: disable=import-outside-toplevel
        gc.collect()
        if os.path.exists(path):
            os.unlink(path)  # a failed read must not leave the cache in %TEMP%
        raise
    finally:
        module._build_cache = saved  # pylint: disable=protected-access
    try:
        os.unlink(path)
        return rows, True
    except PermissionError:
        import gc  # pylint: disable=import-outside-toplevel
        gc.collect()
        os.unlink(path)
        return rows, False


class TestFileSystemEventsCache(unittest.TestCase):
    def test_cache_released_after_reading(self):
        rows, deleted = _read_then_delete(LEXIS_FileSystemEvents.base)
        self.assertEqual(len(rows), 1)   # only the event whose interest mask matches
        self.assertTrue(deleted)

    @unittest.skipUnless(os.name == 'nt' and sys.version_info >= (3, 14), 'Windows refuses to delete an open file')
    def test_premise_upstream_keeps_it_open(self):
        _, deleted = _read_then_delete(upstream)
        self.assertFalse(deleted)


if __name__ == '__main__':
    unittest.main()
