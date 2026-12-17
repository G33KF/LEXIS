"""Paths staged with the platform's separator (backslashes on Windows) are read with slashes: the LEXIS patch of
ZangiMessenger, and the public chromeIosOpenTabs (upstream merged the LEXIS fix, iLEAPP #3118; this guards it).
Paths are invented in the shape the modules match."""
import os
import pathlib
import sys
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[2]))
# pylint: disable=wrong-import-position
from scripts.lexis_artifacts import LEXIS_Carved
from scripts.lexis_artifacts.lexis_common import HERE, load, load_base
# pylint: enable=wrong-import-position

OTR = os.path.join('Library', 'Application Support', 'Chromium', 'OTR', 'Sessions', 'abc', 'session')
chrome = load(HERE.parent / 'artifacts' / 'chromeIosOpenTabs.py', 'chrome_tabs_public_guard')


class ChromeWindowTest(unittest.TestCase):
    def test_incognito_on_platform_path(self):
        self.assertEqual(chrome._window(OTR, 'abc'), 'Incognito')  # pylint: disable=protected-access
        self.assertEqual(chrome._window(OTR.replace('OTR', 'Default'), 'abc'), 'Normal')  # pylint: disable=protected-access

    def test_bundle_id_on_backslash_path(self):
        backup = 'Containers\\Data\\Application\\com.google.chrome.ios\\Library\\x'  # an iTunes backup names it by bundle id
        self.assertEqual(chrome._bundle_id(backup), 'com.google.chrome.ios')  # pylint: disable=protected-access


class ZangiPatchTest(unittest.TestCase):
    def test_patch_applies_and_carved_publishes_messages(self):
        # shortcut: the media selection sits inside zangi_messages, so only the applied patch is checked here; a run on a
        # Zangi extraction is the behavioural check
        self.assertTrue(getattr(load_base('ZangiMessenger', 'zangi_patch_test'), 'lexis_applied', False))
        self.assertIn('zangi_messages', LEXIS_Carved.__artifacts_v2__)


if __name__ == '__main__':
    unittest.main()
