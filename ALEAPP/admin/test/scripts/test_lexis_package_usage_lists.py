"""LEXIS_PackageUsageLists (public packageUsageLists.py with the LEXIS patch): package-usage.list, package-dcl.list and diskstats_cache.json decoded from synthetic
files laid out as /data/system; unknown codes kept, malformed files logged, a second copy not doubled. The image
holds these files as plain text and JSON."""
import inspect
import json
import pathlib
import shutil
import sys
import tempfile
import unittest
from datetime import datetime, timezone
from unittest import mock

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_PackageUsageLists as mod  # pylint: disable=wrong-import-position

T0 = 1_784_721_600_000


def at(millis):
    return datetime.fromtimestamp(millis / 1000, timezone.utc)


def line(package, *times):
    return package + ' ' + ' '.join(map(str, times)) + '\n'


class Info:
    modification_date = 1_784_721_700


class Seeker:
    def __init__(self, infos):
        self.file_infos = infos


class Context:
    def __init__(self, files, infos=None):
        self.files = [str(f) for f in files]
        self.infos = infos

    def get_files_found(self):
        return self.files

    def get_seeker(self):
        return Seeker(self.infos) if self.infos is not None else object()

    @staticmethod
    def get_relative_path(path):
        return path


def run(key, files, infos=None):
    headers, rows, source = getattr(mod, key).__wrapped__(Context(files, infos))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    for row in rows:
        assert len(row) == len(names)
    return [dict(zip(names, r)) for r in rows], source


class Base(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)

    def put(self, name, text, root='data/system'):
        path = self.root / root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding='utf-8')
        return path


class TestUsage(Base):
    def test_rows(self):
        path = self.put('package-usage.list', 'PACKAGE_USAGE__VERSION_1\n'
                        + line('com.example.one', 0, T0, 0, 0, 0, 0, T0 + 5, 0)
                        + line('com.example.two', T0 + 1, *[0] * 7, T0 + 9)
                        + line('com.example.idle', *[0] * 8))
        logged = []
        with mock.patch.object(mod.base, 'logfunc', logged.append):
            rows, source = run('packageUsage', [path], {str(path): Info()})
        got = sorted((r['Package'], r['Reason Index (as stored)'], r['Reason'], r['Last Use']) for r in rows)
        self.assertEqual(got, [('com.example.one', 1, 'service', at(T0)),
                               ('com.example.one', 6, 'cross package', at(T0 + 5)),
                               ('com.example.two', 0, 'activity', at(T0 + 1)),
                               ('com.example.two', 8, 'index 8', at(T0 + 9))])  # extra kept by position
        self.assertEqual(source, str(path))
        self.assertEqual(list(rows[0]), ['Last Use', 'Package', 'Reason', 'Reason Index (as stored)', 'Source File'])
        self.assertIn(f'Package Usage: {path} modified {Info.modification_date}', logged)
        self.assertTrue(any('line 3: 9 times' in line for line in logged))

    def test_no_file_time(self):
        path = self.put('package-usage.list', 'PACKAGE_USAGE__VERSION_1\n' + line('com.example.one', T0, *[0] * 7))
        logged = []
        with mock.patch.object(mod.base, 'logfunc', logged.append):
            rows, _ = run('packageUsage', [path])
        self.assertEqual(len(rows), 1)
        self.assertIn(f'Package Usage: {path}: no modification time recorded', logged)

    def test_version0_and_unknown_header(self):
        path = self.put('package-usage.list', f'com.example.old {T0}\n')
        rows, _ = run('packageUsage', [path])
        self.assertEqual([(r['Package'], r['Reason'], r['Reason Index (as stored)']) for r in rows],
                         [('com.example.old', '', 'none (version 0)')])
        path.write_text(f'PACKAGE_USAGE__VERSION_9\ncom.example.x {T0}\n', encoding='utf-8')
        self.assertEqual(run('packageUsage', [path])[0], [])

    def test_bad_time_and_second_copy(self):
        text = f'PACKAGE_USAGE__VERSION_1\ncom.example.one {T0} x 0\n'
        one = self.put('package-usage.list', text)
        two = self.put('package-usage.list', text, 'copy/data/system')
        rows, source = run('packageUsage', [one, two])
        self.assertEqual(len(rows), 1)
        self.assertEqual(source.count('\n'), 1)

    def test_wrapper_finds_the_entry_and_file(self):
        for key, name in (('packageUsage', 'Package Usage - Last Use by Reason'),
                          ('packageDynamicCode', 'Dynamic Code Loading - Loaded Files'),
                          ('packageDiskStats', 'Disk Stats - App Sizes at Last Query')):
            func = getattr(mod, key).__wrapped__
            self.assertEqual(func.__globals__['__artifacts_v2__'][key]['name'], name)
            self.assertTrue(inspect.getfile(func).endswith('packageUsageLists.py'))
            self.assertEqual(func.__module__, mod.__name__)  # reported as run by the LEXIS module
        self.assertTrue(getattr(mod.base, 'lexis_applied', False), 'patches/packageUsageLists.diff no longer applies')
        self.assertEqual(sorted(mod.__artifacts_v2__), ['packageDiskStats', 'packageDynamicCode', 'packageUsage'])


class TestDynamicCode(Base):
    def test_rows(self):
        path = self.put('package-dcl.list', 'DCL1\nP:com.example.owner\n'
                        'D:0:com.example.owner:/data/user/0/com.example.owner/code_cache/a:b.dex\n'
                        'N:10:com.example.owner,com.example.other:/data/data/com.example.owner/lib\\\\x\\nz.so\n'
                        'X:0:com.example.owner:/data/data/com.example.owner/q.bin\n'
                        'D:0:com.example.owner:/data/bad\\q\n'
                        'garbage line\n')
        rows, _ = run('packageDynamicCode', [path])
        got = [(r['File Type'], r['Android User'], r['Loading Package'], r['File Path']) for r in rows]
        self.assertEqual(got, [
            ('D (dex)', '0', 'com.example.owner', '/data/user/0/com.example.owner/code_cache/a:b.dex'),
            ('N (native)', '10', 'com.example.owner', '/data/data/com.example.owner/lib\\x\nz.so'),
            ('N (native)', '10', 'com.example.other', '/data/data/com.example.owner/lib\\x\nz.so'),
            ('X', '0', 'com.example.owner', '/data/data/com.example.owner/q.bin'),
            ('D (dex)', '0', 'com.example.owner', '/data/bad\\q')])
        self.assertEqual({r['Owning Package'] for r in rows}, {'com.example.owner'})

    def test_bad_header_and_copy(self):
        bad = self.put('package-dcl.list', 'DCL9\nP:com.example.a\nD:0:com.example.a:/x\n')
        self.assertEqual(run('packageDynamicCode', [bad])[0], [])
        text = 'DCL1\nP:com.example.a\nD:0:com.example.a:/x\n'
        one = self.put('package-dcl.list', text, 'a/system')
        two = self.put('package-dcl.list', text, 'b/system')
        self.assertEqual(len(run('packageDynamicCode', [one, two])[0]), 1)

    def test_no_loading_package_kept(self):
        path = self.put('package-dcl.list', 'DCL1\nP:com.example.a\nD:0::/x\n')
        rows, _ = run('packageDynamicCode', [path])
        self.assertEqual([(r['Android User'], r['Owning Package'], r['Loading Package'], r['File Path'],
                           r['Source File']) for r in rows], [('0', 'com.example.a', '', '/x', str(path))])


class TestDiskStats(Base):
    def test_rows(self):
        doc = {'queryTime': T0, 'packageNames': ['com.example.a', 'com.example.b'], 'appSizes': [4096, 0],
               'appDataSizes': [8192, 0], 'cacheSizes': [12, 0, 7], 'photosSize': 1}
        path = self.put('diskstats_cache.json', json.dumps(doc))
        rows, _ = run('packageDiskStats', [path], {})
        self.assertEqual([(r['Package'], r['App Size (as stored)'], r['App Data Size (as stored)'],
                           r['Cache Size (as stored)'], r['Query Time']) for r in rows],
                         [('com.example.a', 4096, 8192, 12, at(T0)), ('com.example.b', 0, 0, 0, at(T0))])

    def test_truncated(self):
        path = self.put('diskstats_cache.json', '{"queryTime": 1, "packageNames": ["a"')
        rows, source = run('packageDiskStats', [path])
        self.assertEqual((rows, source), ([], ''))


if __name__ == '__main__':
    unittest.main()
