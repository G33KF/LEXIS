"""LEXIS_BrowserArtifactsViaMisterSkinnylegs was retired on 2026-12-04: ccl_chromium_reader 1e09f07 (requirements-msl-lock)
skips a simple cache file it cannot open, which was all the LEXIS module did. This checks the installed reader still does,
on the case the module was written for (a file whose end is zero-filled, as on a real extraction)."""
import pathlib
import shutil
import struct
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from ccl_chromium_reader import ccl_chromium_cache as ccl  # pylint: disable=wrong-import-position

KEY = b'1/0/_dk_https://example.test https://example.test https://example.test/'
LEXIS = pathlib.Path(__file__).resolve().parents[2].parent / 'scripts' / 'lexis_artifacts'


class TestReaderSkipsUnreadableCacheFiles(unittest.TestCase):
    def setUp(self):
        self.cache = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.cache, True)
        (self.cache / 'index-dir').mkdir()
        header = struct.pack('<QIII', 0xfcfb6d1ba7725c30, 5, len(KEY), 0)
        entry = header + (b'\0' * 4 if ccl.EIGHT_BYTE_PICKLE_ALIGNMENT else b'') + KEY
        (self.cache / '0123456789abcdef_0').write_bytes(entry)
        (self.cache / 'fedcba9876543210_0').write_bytes(entry + b'\0' * 64)  # end zero-filled: EOF magic 0

    def test_the_cache_is_read_without_the_unreadable_file(self):
        with self.assertLogs(ccl.log, 'WARNING') as logged:
            cache = ccl.ChromiumSimpleFileCache(self.cache)
        self.assertEqual(list(cache.keys()), [KEY.decode()])
        self.assertEqual([name for name, _ in cache.skipped_files], ['fedcba9876543210_0'])
        self.assertIn('fedcba9876543210_0', ' '.join(logged.output))

    def test_the_lexis_module_is_gone(self):
        self.assertFalse((LEXIS / 'LEXIS_BrowserArtifactsViaMisterSkinnylegs.py').exists())


if __name__ == '__main__':
    unittest.main()
