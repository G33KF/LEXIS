"""Guard on the public Chromium Favicons: it gives the browser package and the Android user of each Favicons file.
LEXIS_ChromiumFavicons added both until upstream took them (2026-12-14); this test keeps what LEXIS relied on."""
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import unittest
from types import SimpleNamespace
from unittest.mock import patch

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.artifacts import chromiumFavicons as public  # pylint: disable=wrong-import-position

SCHEMA = '''
CREATE TABLE favicons (id INTEGER PRIMARY KEY, url LONGVARCHAR NOT NULL, icon_type INTEGER DEFAULT 1);
CREATE TABLE favicon_bitmaps (id INTEGER PRIMARY KEY, icon_id INTEGER NOT NULL, last_updated INTEGER DEFAULT 0,
    image_data BLOB, width INTEGER DEFAULT 0, height INTEGER DEFAULT 0, last_requested INTEGER NOT NULL DEFAULT 0);
CREATE TABLE icon_mapping (id INTEGER PRIMARY KEY, page_url LONGVARCHAR NOT NULL, icon_id INTEGER);
INSERT INTO favicons VALUES (1, 'https://example.org/favicon.ico', 1);
INSERT INTO favicon_bitmaps VALUES (1, 1, 13344473600000000, X'6963', 16, 16, 0);
INSERT INTO icon_mapping VALUES (1, 'https://example.org/', 1);
'''


class LexisChromiumFavicons(unittest.TestCase):

    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())

    def tearDown(self):
        shutil.rmtree(self.root, ignore_errors=True)

    def _db(self, folder, url):
        path = self.root / folder / 'Favicons'
        path.parent.mkdir(parents=True)
        con = sqlite3.connect(path)
        con.executescript(SCHEMA.replace('https://example.org/', url))
        con.close()
        return str(path)

    def test_package_and_user_of_each_file(self):
        paths = [self._db('data/data/com.android.chrome/app_chrome/Default', 'https://example.org/'),
                 self._db('data/user/10/com.sec.android.app.sbrowser/app_sbrowser/Default', 'https://example.com/')]
        root = str(self.root).replace('\\', '/') + '/'
        context = SimpleNamespace(get_files_found=lambda: paths,
                                  get_relative_path=lambda p: str(p).replace('\\', '/').replace(root, ''))
        with patch.object(public, 'check_in_embedded_media', return_value='media-ref'):
            headers, rows, _ = public.chromiumFavicons.__wrapped__(context)
        names = [h[0] if isinstance(h, tuple) else h for h in headers]
        package, user = names.index('Browser Package'), names.index('Android User')
        self.assertEqual(sorted((r[package], r[user]) for r in rows),
                         [('com.android.chrome', '0'), ('com.sec.android.app.sbrowser', '10')])


if __name__ == '__main__':
    unittest.main()
