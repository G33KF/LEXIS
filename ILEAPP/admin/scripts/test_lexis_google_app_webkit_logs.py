"""LEXIS_GoogleAppSearchHistory reads every searchhistory.db and names each row's file; the LEXIS WebKit resource-log
reader skips a malformed plist and keeps the next. Fixtures copy the real table and key names with 2 rows of
invented values."""
import pathlib
import plistlib
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[2]))
# pylint: disable=wrong-import-position
from scripts.lexis_artifacts import LEXIS_WebkitResourceLoadStatistics as webkit
from scripts.lexis_artifacts import LEXIS_GoogleAppSearchHistory as google


class Context:
    def __init__(self, files):
        self.files = [str(f) for f in files]

    def get_files_found(self):
        return self.files

    @staticmethod
    def get_relative_path(path):
        return pathlib.Path(path).parent.name + '/' + pathlib.Path(path).name


def _search_db(folder, query, port):
    path = pathlib.Path(folder) / 'Library' / 'GoogleMobile' / 'searchhistory.db'
    path.parent.mkdir(parents=True)
    con = sqlite3.connect(path)
    con.executescript('''
        CREATE TABLE search_history (created INTEGER, accessed INTEGER, query TEXT, hitcount INTEGER, type TEXT,
            suggestnav_url TEXT, user TEXT);
        CREATE TABLE browse_history_v2 (created INTEGER, accessed INTEGER, scheme TEXT, host TEXT, port, path TEXT,
            query TEXT, title TEXT, hitcount INTEGER, user TEXT);''')
    con.execute("INSERT INTO search_history VALUES (1700000000, 1700000000, ?, 1, 'com.google.mobile.history', NULL, "
                "'')", (query,))
    con.execute("INSERT INTO browse_history_v2 VALUES (1700000000, 1700000000, 'https', 'example.com', ?, '/a', NULL, "
                "'A', 1, '')", (port,))
    con.commit()
    con.close()
    return path


class TestGoogleApp(unittest.TestCase):
    def test_every_database_is_read_and_named(self):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as directory:
            first = _search_db(pathlib.Path(directory) / 'A', 'first', 8080)
            second = _search_db(pathlib.Path(directory) / 'B', 'second', 'x')
            context = Context([first, second])
            headers, rows, source = google.googleAppSearches.__wrapped__(context)  # pylint: disable=no-member
            self.assertEqual(headers[-1], 'Source File')
            self.assertEqual([(r[2], r[-1]) for r in rows],
                             [('first', 'GoogleMobile/searchhistory.db'), ('second', 'GoogleMobile/searchhistory.db')])
            self.assertEqual(source.split('\n'), [str(first), str(second)])
            _, rows, _ = google.googleAppBrowseHistory.__wrapped__(context)  # pylint: disable=no-member
            # a port stored as text is left out of the URL instead of failing the artifact
            self.assertEqual([r[2] for r in rows], ['https://example.com:8080/a', 'https://example.com/a'])


class TestWebkitResourceLog(unittest.TestCase):
    def test_malformed_plist_is_skipped(self):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as directory:
            bad = pathlib.Path(directory) / 'A' / 'full_browsing_session_resourceLog.plist'
            good = pathlib.Path(directory) / 'B' / 'full_browsing_session_resourceLog.plist'
            bad.parent.mkdir()
            good.parent.mkdir()
            bad.write_bytes(b'<?xml version="1.0"?><plist version="1.0"><dict><key>browsingStatistics</key>')
            good.write_bytes(plistlib.dumps({'browsingStatistics': [{'PrevalentResourceOrigin': 'example.com'}],
                                             'operatingDates': []}))
            logs = list(webkit._resource_logs(Context([bad, good])))  # pylint: disable=protected-access
            self.assertEqual([(path, len(entries)) for path, entries, _, _ in logs], [(str(good), 1)])


if __name__ == '__main__':
    unittest.main()
