"""LEXIS_HeyTapBrowser: the public Android Browser artifacts with the LEXIS columns and carving, HeyTap's quick search
history as a LEXIS key; each store once per Android user, a missing table costs no rows."""
import inspect
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_HeyTapBrowser as hb  # pylint: disable=wrong-import-position

SCHEMA = '''
CREATE TABLE history(_id INTEGER PRIMARY KEY AUTOINCREMENT,title TEXT,url TEXT NOT NULL,created INTEGER,date INTEGER,
  visits INTEGER NOT NULL DEFAULT 0,user_entered INTEGER, type INTEGER DEFAULT -1, extra TEXT, iflow_id TEXT, iflow_source TEXT);
CREATE TABLE bookmarks(_id INTEGER PRIMARY KEY AUTOINCREMENT,title TEXT,url TEXT,folder INTEGER NOT NULL DEFAULT 0,parent INTEGER,
  position INTEGER NOT NULL,insert_after INTEGER,deleted INTEGER NOT NULL DEFAULT 0,account_name TEXT,account_type TEXT,
  sourceid TEXT,version INTEGER NOT NULL DEFAULT 1,created INTEGER,modified INTEGER,dirty INTEGER NOT NULL DEFAULT 0,
  sync1 TEXT,sync2 TEXT,sync3 TEXT,sync4 TEXT,sync5 TEXT,row INTEGER DEFAULT 0,rowflag INTEGER DEFAULT 0, extra TEXT);
CREATE TABLE searches (_id INTEGER PRIMARY KEY AUTOINCREMENT,search TEXT,date LONG);
INSERT INTO bookmarks (_id, title, folder, position) VALUES (1, 'Bookmarks', 1, 0);
INSERT INTO searches VALUES (1, 'weather', 1784721600000);
'''
QUICK = '''CREATE TABLE "quicksearch_history" (_id INTEGER PRIMARY KEY AUTOINCREMENT, keyword TEXT NOT NULL,
  keyword_normalized TEXT NOT NULL, keyword_pinyin_normalized TEXT, keyword_type INTEGER DEFAULT -1, time INTEGER DEFAULT 0,
  url TEXT, source TEXT, category INTEGER DEFAULT 0);
INSERT INTO quicksearch_history VALUES (1, 'news', 'news', NULL, 2, 1784721600000, 'https://example.test/', 'input', 0);'''


def store(folder, pages=('first page', 'second page', 'third page'), deleted=(), quick=True):
    folder.mkdir(parents=True)
    db = sqlite3.connect(folder / 'browser2.db')
    db.execute('PRAGMA secure_delete = OFF')
    db.executescript(SCHEMA + (QUICK if quick else ''))
    for i, title in enumerate(pages, 1):
        db.execute('INSERT INTO history (_id, title, url, created, date, visits, user_entered) VALUES (?, ?, ?, 0, ?, 2, 0)',
                   (i, (title + ' ') * 6, f'https://example.test/{i}/' + 'x' * 40, 1784721600000 + i))
    for i in deleted:
        db.execute('DELETE FROM history WHERE _id = ?', (i,))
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


def load_public():
    import importlib  # pylint: disable=import-outside-toplevel
    return importlib.import_module('scripts.artifacts.androidBrowser')


def run(key, root):
    headers, rows, _ = getattr(hb, key).__wrapped__(Context(root))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    return [dict(zip(names, r)) for r in rows]


class TestHeyTapBrowser(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)

    def test_units_and_columns(self):
        store(self.root / 'data/data/com.heytap.browser/databases')
        history = run('androidBrowserHistory', self.root)
        self.assertEqual(len(history), 3)
        self.assertEqual((history[0]['Date (UTC)'].year, history[0]['Created (UTC)'], history[0]['Visit Count (as stored)'],
                          history[0]['App']), (2026, None, 2, 'com.heytap.browser'))
        self.assertEqual((history[0]['Type (as stored)'], history[0]['iflow_source (as stored)']), (-1, ''))
        bookmark = run('androidBrowserBookmarks', self.root)[0]
        self.assertEqual((bookmark['Title'], bookmark['Folder (as stored)'], bookmark['URL'], bookmark['Created (UTC)'],
                          bookmark['Parent ID (as stored)']), ('Bookmarks', 1, '', None, ''))
        search = run('androidBrowserSearches', self.root)[0]
        self.assertEqual((search['Search'], search['Date (UTC)'].year), ('weather', 2026))
        quick = run('heytap_browser_quick_searches', self.root)[0]
        self.assertEqual((quick['Keyword'], quick['Keyword Type'], quick['Source'], quick['Searched'].year),
                         ('news', 2, 'input', 2026))

    def test_missing_quicksearch_table_costs_nothing_else(self):
        store(self.root / 'data/data/com.heytap.browser/databases', quick=False)
        self.assertEqual(run('heytap_browser_quick_searches', self.root), [])
        self.assertEqual(len(run('androidBrowserSearches', self.root)), 1)

    def test_public_columns_first_then_lexis(self):
        store(self.root / 'data/data/com.heytap.browser/databases')
        public = load_public()
        for key in ('androidBrowserHistory', 'androidBrowserBookmarks', 'androidBrowserSearches'):
            ours = list(run(key, self.root)[0])
            theirs, _rows, _ = getattr(public, key).__wrapped__(Context(self.root))
            names = [h[0] if isinstance(h, tuple) else h for h in theirs]
            self.assertEqual(ours[:len(names)], names, key)

    def test_wrapper_finds_the_entry_and_file(self):
        for key, info in hb.__artifacts_v2__.items():
            func = getattr(hb, key).__wrapped__
            self.assertEqual(func.__globals__['__artifacts_v2__'][key]['name'], info['name'])
            self.assertEqual((func.__name__, inspect.getfile(func)), (key, hb.__file__))

    def test_one_store_per_android_user(self):
        store(self.root / 'data/data/com.heytap.browser/databases')
        shutil.copytree(self.root / 'data/data/com.heytap.browser', self.root / 'data/user/0/com.heytap.browser')
        store(self.root / 'data/user/10/com.heytap.browser/databases', pages=('a page', 'b page'))
        self.assertEqual(len(run('androidBrowserHistory', self.root)), 3 + 2)
        self.assertEqual(len(run('androidBrowserSearches', self.root)), 2)

    def test_deleted_history_carved(self):
        store(self.root / 'data/data/com.heytap.browser/databases', deleted=[2])
        rows = run('androidBrowserHistory', self.root)
        carved = [r for r in rows if r['Record Status'] == 'Deleted']
        self.assertEqual(len(rows), 3)
        self.assertEqual([r['Title'].split()[0:2] for r in carved], [['second', 'page']])


if __name__ == '__main__':
    unittest.main()
