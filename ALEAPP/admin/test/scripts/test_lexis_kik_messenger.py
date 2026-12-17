"""Guard on the public kikMessenger, which LEXIS no longer patches (upstream took the LEXIS Windows-path fix, PR #2499):
the Kik media folders are found on a path staged with the platform's separator (backslashes on Windows), and
LEXIS_Carved still gets kik_messages, with its conversation view, from the public module. The files are empty, with
invented names in the shape the app uses (a content-id UUID in DCIM/Kik, the temp file name of kik.android/cache/temp)."""
import pathlib
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
# pylint: disable=wrong-import-position
from scripts.lexis_artifacts.lexis_common import HERE, load_base
# pylint: enable=wrong-import-position

CONTENT_ID = '0a1b2c3d-1111-2222-3333-444455556666'


class KikMediaTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()  # pylint: disable=consider-using-with
        root = pathlib.Path(self.tmp.name)
        self.picture = root / 'DCIM' / 'Kik' / f'{CONTENT_ID}.jpg'
        self.temp = root / 'kik.android' / 'cache' / 'temp' / 'kikTmpOriginalPicFile'
        for path in (self.picture, self.temp):
            path.parent.mkdir(parents=True)
            path.write_bytes(b'')
        self.files = [str(self.picture), str(self.temp)]
        self.public = load_base('kikMessenger', 'kik_public_guard')

    def tearDown(self):
        self.tmp.cleanup()

    def test_no_lexis_patch_left(self):
        self.assertFalse((HERE / 'patches' / 'kikMessenger.diff').exists())
        self.assertFalse((HERE / 'LEXIS_KikMessenger.py').exists())
        self.assertFalse(getattr(self.public, 'lexis_applied', False))

    def test_media_found_with_platform_separator(self):
        by_content_id, unmatched = self.public._media_index(self.files)  # pylint: disable=protected-access
        self.assertEqual(by_content_id, {CONTENT_ID: [str(self.picture)]})
        self.assertEqual(unmatched, [str(self.temp)])

    def test_carved_gets_the_messages_from_the_public_module(self):
        info = self.public.__artifacts_v2__['kik_messages']
        self.assertIn('conversation', info.get('data_views') or {})
        self.assertIn('kik_attachments', self.public.__artifacts_v2__)


if __name__ == '__main__':
    unittest.main()
