"""Pin that a tar member with a rooted or '..' name is staged inside the data folder.

os.path.join drops the data folder before a rooted name, so a member named
/Users/Public/... was written at the root of the output drive. Members are now
placed as the zip seeker places them: empty, '.' and '..' parts are dropped.
The archive is built here with tarfile: the names copy the shapes (an absolute
path, a climbing path, one name stored twice with different content); the
contents are invented.
"""
import io
import os
import pathlib
import shutil
import sys
import tarfile
import tempfile
import unittest
from unittest import mock

REPO_ROOT = pathlib.Path(__file__).resolve().parents[3]
sys.path.insert(0, str(REPO_ROOT))

import scripts.search_files as search_files  # pylint: disable=wrong-import-position
from scripts.search_files import FileSeekerTar  # pylint: disable=wrong-import-position


class TestTarRootedNames(unittest.TestCase):
    ENTRIES = (
        ('/lexis_test_root/app/databases/a.db', b'first'),
        ('/lexis_test_root/app/databases/a.db', b'second'),
        ('x/../../../lexis_test_up/app/databases/b.db', b'climb'),
    )

    def test_rooted_and_climbing_names_stay_in_the_data_folder(self):
        tmp = tempfile.mkdtemp(prefix='leapp_seeker_tar_rooted_')
        self.addCleanup(shutil.rmtree, tmp, True)
        path = os.path.join(tmp, 'rooted.tar')
        with tarfile.open(path, 'w') as archive:
            for name, data in self.ENTRIES:
                info = tarfile.TarInfo(name)
                info.size, info.mtime = len(data), 1_600_000_000
                archive.addfile(info, io.BytesIO(data))
        out = os.path.join(tmp, 'out')
        os.makedirs(out)
        with mock.patch.object(search_files, 'logfunc', lambda *_: None):
            seeker = FileSeekerTar(path, out)
            self.addCleanup(seeker.cleanup)
            staged = seeker.search('*/databases/*.db')
        self.assertEqual(len(staged), 2)
        root = os.path.realpath(seeker.data_folder.removeprefix('\\\\?\\'))
        for name in staged:
            self.assertEqual(os.path.commonpath([root, os.path.realpath(name.removeprefix('\\\\?\\'))]), root)
        written = sorted(p.relative_to(root).as_posix() for p in pathlib.Path(root).rglob('*.db'))
        self.assertEqual(written, ['lexis_test_root/app/databases/a.db',
                                   'lexis_test_root/app/databases/a~tar-entry-1.db',
                                   'x/lexis_test_up/app/databases/b.db'])
        anchor = pathlib.Path(tmp).anchor
        self.assertFalse(os.path.exists(os.path.join(anchor, 'lexis_test_root')))


if __name__ == '__main__':
    unittest.main()
