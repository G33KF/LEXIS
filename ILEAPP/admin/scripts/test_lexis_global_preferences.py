"""LEXIS_GlobalPreferences is the public globalPreferences with a Source File column after the public ones, so the rows
of two copies of .GlobalPreferences.plist stay apart. The plists are written here with the real top-level key
LDMGlobalEnabled and invented values; no value comes from an extraction."""
import pathlib
import plistlib
import sys
import tempfile
import unittest

ROOT = next(p for p in pathlib.Path(__file__).resolve().parents if (p / 'scripts' / 'plugin_loader.py').exists())
sys.path.insert(0, str(ROOT))
# pylint: disable=wrong-import-position
from scripts.lexis_artifacts import LEXIS_GlobalPreferences as lexis
from scripts.artifacts import globalPreferences as public


class Context:
    def __init__(self, root, files):
        self.root, self.files = root, files

    def get_files_found(self):
        return self.files

    def get_relative_path(self, path):
        return pathlib.Path(path).relative_to(self.root).as_posix()


class TestGlobalPreferencesSourceFile(unittest.TestCase):
    def test_source_file_after_the_public_columns(self):
        root, files = pathlib.Path(tempfile.mkdtemp()), []
        for user, value in (('a', True), ('b', False)):
            path = root / user / 'mobile' / 'Library' / 'Preferences' / '.GlobalPreferences.plist'
            path.parent.mkdir(parents=True)
            path.write_bytes(plistlib.dumps({'LDMGlobalEnabled': value, 'AppleLocale': 'en_US'}))
            files.append(str(path))
        context = Context(root, files)
        self.assertTrue(lexis.base.lexis_applied)
        self.assertTrue(lexis.__artifacts_v2__['globalPreferences']['author'].endswith(', @Gear-I'))
        headers, rows, _ = lexis.globalPreferences.__wrapped__(context)  # pylint: disable=no-member
        pub_headers, pub_rows, _ = public.globalPreferences.__wrapped__(context)
        self.assertEqual(headers, (*pub_headers, 'Source File'))
        self.assertEqual([r[:-1] for r in rows], list(pub_rows))
        self.assertEqual([(r[0], r[2], r[3]) for r in rows if r[0] == 'LDMGlobalEnabled'],
                         [('LDMGlobalEnabled', 'true', 'a/mobile/Library/Preferences/.GlobalPreferences.plist'),
                          ('LDMGlobalEnabled', 'false', 'b/mobile/Library/Preferences/.GlobalPreferences.plist')])


if __name__ == '__main__':
    unittest.main()
