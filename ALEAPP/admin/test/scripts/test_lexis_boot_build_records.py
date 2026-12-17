"""LEXIS_BootBuildRecords: last-header.txt fields under the file's names, odd lines kept, copies under a second root
once; the /data/misc/recovery copies are left to the public bootBuildRecords. The files follow the real layout and
"Name: value" lines; every value is invented."""
import datetime
import fnmatch
import inspect
import pathlib
import shutil
import sys
import tempfile
import types
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_BootBuildRecords as bb  # pylint: disable=wrong-import-position

UTC = datetime.timezone.utc
FILE_TIME = datetime.datetime(2026, 11, 15, 9, 0, 0, tzinfo=UTC)
HEADER = ('Build: vendor/dev/dev:12/AB1/2:user/release-keys\nHardware: board\nRevision: R1\nBootloader: bl-1\n'
          'Radio: radio-1\nKernel: Linux version 5.0 (builder: host) #1 SMP\n\nno colon here\n\n')


def tree(root):
    recovery = root / 'data/misc/recovery'
    (recovery / 'proc').mkdir(parents=True)
    (recovery / 'ro.build.fingerprint').write_text('vendor/dev/dev:12/AB2/3:user/release-keys', encoding='utf-8')
    (recovery / 'ro.build.fingerprint.1').write_text('vendor/dev/dev:12/AB1/2:user/release-keys', encoding='utf-8')
    (recovery / 'proc/version').write_text('Linux version 5.0 #1\n', encoding='utf-8')
    (recovery / 'proc/version.1').write_text('Linux version 5.0 #1\n', encoding='utf-8')
    (root / 'data/system').mkdir(parents=True)
    (root / 'data/system/last-header.txt').write_text(HEADER, encoding='utf-8')


class Seeker:
    def __init__(self, infos):
        self.file_infos = infos


class Context:
    def __init__(self, root, key):
        patterns = bb.__artifacts_v2__[key]['paths']
        self.found = sorted(str(p) for p in root.rglob('*') if p.is_file() and any(
            fnmatch.fnmatchcase('root/' + p.relative_to(root).as_posix(), pat) for pat in patterns))
        self.infos = {p: types.SimpleNamespace(modification_date=int(FILE_TIME.timestamp())) for p in self.found}

    def get_files_found(self):
        return self.found

    def get_seeker(self):
        return Seeker(self.infos)

    @staticmethod
    def get_relative_path(path):
        return path


def run(root, key):
    headers, rows, _ = getattr(bb, key).__wrapped__(Context(root, key))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    for row in rows:
        assert len(row) == len(names)
    return [dict(zip(names, r)) for r in rows]


class TestBootBuildRecords(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)
        tree(self.root)

    def test_header_fields(self):
        rows = run(self.root, 'lexisBootBuildHeader')
        self.assertEqual([r['Field'] for r in rows],
                         ['Build', 'Hardware', 'Revision', 'Bootloader', 'Radio', 'Kernel', ''])
        self.assertEqual(rows[5]['Value'], 'Linux version 5.0 (builder: host) #1 SMP')
        self.assertEqual(rows[6]['Value'], 'no colon here')
        self.assertEqual(rows[0]['File Time (modified, UTC)'], FILE_TIME)

    def test_second_root_not_doubled(self):
        shutil.copytree(self.root / 'data', self.root / 'data_mirror/data')
        self.assertEqual(len(run(self.root, 'lexisBootBuildHeader')), 7)

    def test_recovery_copies_left_to_the_public_module(self):
        self.assertEqual(list(bb.__artifacts_v2__), ['lexisBootBuildHeader'])

    def test_malformed_bytes(self):
        (self.root / 'data/system/last-header.txt').write_bytes(b'Build: \xff\x00')
        rows = run(self.root, 'lexisBootBuildHeader')
        self.assertEqual((rows[0]['Field'], len(rows)), ('Build', 1))

    def test_wrapper_finds_the_entry_and_file(self):
        func = getattr(bb, 'lexisBootBuildHeader').__wrapped__
        self.assertEqual(func.__globals__['__artifacts_v2__']['lexisBootBuildHeader']['name'],
                         'Boot Build Records - Last Header')
        self.assertEqual(inspect.getfile(func), bb.__file__)


if __name__ == '__main__':
    unittest.main()
