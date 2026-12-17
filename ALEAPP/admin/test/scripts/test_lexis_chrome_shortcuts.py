"""LEXIS_ChromeShortcuts: the public chromeShortcuts with patches/chromeShortcuts.diff also reads the Shortcuts
databases of Samsung Internet (app_sbrowser/Default), Opera (app_opera, no profile folder) and the Android System
WebView (app_webview/Default), with the public columns. Every value is invented."""
import contextlib
import pathlib
import sqlite3
import sys
import tempfile
import unittest
from types import SimpleNamespace

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_ChromeShortcuts as lexis  # pylint: disable=wrong-import-position

SCHEMA = ('CREATE TABLE omni_box_shortcuts (id VARCHAR PRIMARY KEY, text VARCHAR, fill_into_edit VARCHAR, url VARCHAR, '
          'document_type INTEGER, contents VARCHAR, contents_class VARCHAR, description VARCHAR, '
          'description_class VARCHAR, transition INTEGER, type INTEGER, keyword VARCHAR, last_access_time INTEGER, '
          'number_of_hits INTEGER)')


def shortcuts(root, relative, text):
    path = root / relative
    path.parent.mkdir(parents=True)
    with contextlib.closing(sqlite3.connect(path)) as db:
        db.execute(SCHEMA)
        db.execute("CREATE TABLE meta (key LONGVARCHAR NOT NULL UNIQUE PRIMARY KEY, value LONGVARCHAR)")
        db.execute("INSERT INTO meta VALUES ('version', '1')")
        db.execute('INSERT INTO omni_box_shortcuts VALUES (?, ?, ?, ?, 0, ?, ?, ?, ?, 1, 1, ?, ?, 2)',
                   ('id-' + text, text, text, f'https://{text}.example/', text, '', '', '', '',
                    13_350_000_000_000_000))
        db.commit()
    return str(path)


class TestChromeShortcuts(unittest.TestCase):
    def test_other_chromium_browsers_read_with_the_public_columns(self):
        self.assertTrue(lexis.base.lexis_applied)
        with tempfile.TemporaryDirectory() as folder:
            root = pathlib.Path(folder)
            paths = [shortcuts(root, 'data/data/com.android.chrome/app_chrome/Default/Shortcuts', 'chrome'),
                     shortcuts(root, 'data/data/com.sec.android.app.sbrowser/app_sbrowser/Default/Shortcuts', 'samsung'),
                     shortcuts(root, 'data/data/com.opera.browser/app_opera/Shortcuts', 'opera'),
                     shortcuts(root, 'data/data/com.example.app/app_webview/Default/Shortcuts', 'webview'),
                     shortcuts(root, 'data/data/com.example.app/app_webview/Other/Shortcuts', 'other')]
            context = SimpleNamespace(get_files_found=lambda: paths,
                                      get_relative_path=lambda p: pathlib.Path(p).relative_to(root).as_posix())
            headers, rows, _ = lexis.chromeShortcuts.__wrapped__(context)
        names = [h[0] if isinstance(h, tuple) else h for h in headers]
        got = sorted((r['Browser Package'], r['Input Text'], r['Match Type'], r['Transition'], r['Android User'])
                     for r in (dict(zip(names, row)) for row in rows))
        self.assertEqual(got, [('com.android.chrome', 'chrome', '1 (HISTORY_URL)', '1 (TYPED)', '0'),
                               ('com.example.app', 'webview', '1 (HISTORY_URL)', '1 (TYPED)', '0'),
                               ('com.opera.browser', 'opera', '1 (HISTORY_URL)', '1 (TYPED)', '0'),
                               ('com.sec.android.app.sbrowser', 'samsung', '1 (HISTORY_URL)', '1 (TYPED)', '0')])

    def test_key_and_paths(self):
        info = lexis.__artifacts_v2__['chromeShortcuts']
        self.assertEqual(set(lexis.__artifacts_v2__), {'chromeShortcuts'})
        self.assertIn('*/app_opera/Shortcuts*', info['paths'])
        self.assertIn('@G33KF', info['author'])


if __name__ == '__main__':
    unittest.main()
