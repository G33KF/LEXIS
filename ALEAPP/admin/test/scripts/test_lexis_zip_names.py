"""LEXIS: member names stored as UTF-8 without the UTF-8 flag are read as UTF-8.

UFED and other acquisition tools write such zips; zipfile alone reads those names as cp437.
"""
import contextlib
import io
import os
import pathlib
import sys
import tempfile
import unittest
import zipfile

REPO_ROOT = pathlib.Path(__file__).resolve().parents[3]
sys.path.insert(0, str(REPO_ROOT))

from scripts import search_files  # pylint: disable=wrong-import-position


class NoFlag(zipfile.ZipInfo):
    """A member written as UFED writes it: the name's bytes as given, the UTF-8 flag unset."""
    def _encodeFilenameFlags(self):
        return self.filename.encode('cp437'), self.flag_bits & ~0x800


class ZipNamesTest(unittest.TestCase):
    def test_a_utf8_name_stored_without_the_flag_is_read_as_utf8(self):
        real = 'fs/Emoji/✨/中文.png'
        with tempfile.TemporaryDirectory() as tmp:
            zip_path = os.path.join(tmp, 'noflag.zip')
            with zipfile.ZipFile(zip_path, 'w') as archive:
                archive.writestr(NoFlag(real.encode('utf-8').decode('cp437')), b'png')
                archive.writestr(NoFlag('fs/plain/été.txt'), b'cp437')  # a real cp437 name stays
            with zipfile.ZipFile(zip_path) as plain:
                self.assertNotIn(real, plain.namelist())
            with contextlib.redirect_stdout(io.StringIO()):
                seeker = search_files.FileSeekerZip(zip_path, os.path.join(tmp, 'out'))
                try:
                    self.assertIn(real, seeker.name_list)
                    self.assertIn('fs/plain/été.txt', seeker.name_list)
                    staged = seeker.search('*/Emoji/*/*.png', return_on_first_hit=True)
                    self.assertEqual(os.path.basename(staged), '中文.png')
                    with open(staged, 'rb') as f:
                        self.assertEqual(f.read(), b'png')
                finally:
                    seeker.cleanup()


if __name__ == '__main__':
    unittest.main()
