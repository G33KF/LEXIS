"""LEXIS_PackageManagerLogs (public packageManagerLogs.py with the LEXIS patch): uiderrors.txt entries (time as stored, multi-line message, unmatched line kept, kind
rule) and package-watchdog.xml in plain XML and ABX (the public Android 12 image holds ABX), the file time from the
seeker, unknown attributes and elements kept, bad files logged, a second copy read once. Synthetic values only."""
import datetime
import fnmatch
import inspect
import pathlib
import shutil
import struct
import sys
import tempfile
import unittest
from unittest import mock

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_PackageManagerLogs as pm  # pylint: disable=wrong-import-position

FILE_TIME = 1_638_000_000
LONG_MAX = 2 ** 63 - 1


def _s(text):
    raw = text.encode()
    return struct.pack('>H', len(raw)) + raw


def _interned(text):
    return b'\xff\xff' + _s(text)


def abx(*tops):
    """ABX bytes of (tag, attrs, children) elements: string, long (int) and boolean attributes."""
    out = bytearray(b'ABX\x00\x10')

    def emit(tag, attrs, children):
        out.extend(b'\x32' + _interned(tag))
        for key, value in attrs.items():
            if isinstance(value, bool):
                out.extend((b'\xcf' if value else b'\xdf') + _interned(key))
            elif isinstance(value, int):
                out.extend(b'\x8f' + _interned(key) + struct.pack('>q', value))
            else:
                out.extend(b'\x2f' + _interned(key) + _s(value))
        for child in children:
            emit(*child)
        out.extend(b'\x33' + _interned(tag))
    for top in tops:
        emit(*top)
    out.extend(b'\x11')
    return bytes(out)


def plain(tag, attrs, children):
    inner = ''.join(plain(*c) for c in children)
    text = ' '.join(f'{k}="{str(v).lower() if isinstance(v, bool) else v}"' for k, v in attrs.items())
    return f'<{tag} {text}>{inner}</{tag}>'


WATCHDOG = ('package-watchdog', {'version': 1}, [
    ('observer', {'name': 'rescue-party-observer'}, [
        ('package', {'name': 'com.example.a', 'duration': 172_000_000, 'health-check-duration': LONG_MAX,
                     'passed-health-check': True, 'mitigation-calls': ''}, []),
        ('package', {'name': 'com.example.b', 'duration': 5000, 'health-check-duration': 86_000_000,
                     'passed-health-check': False, 'mitigation-calls': '-3000,-1200', 'new-attr': 'x'}, []),
    ]),
    ('observer', {'name': 'rollback-observer'}, [
        ('package', {'name': 'com.example.c', 'duration': 900_000_000, 'health-check-duration': LONG_MAX,
                     'passed-health-check': True, 'mitigation-calls': ''}, [('note', {'k2': 'w'}, [])]),
        ('future-element', {'k': 'v'}, []),
    ]),
])

LOG = ('stray line before any entry\n'
       '10/26/21 1:00 PM: No settings file; creating initial state\n'
       '10/26/21 9:53 AM: Adding duplicate app id: 10123 name=com.example.a\n'
       '  second line of the same message\n'
       '26.10.21 13:05: Package com.example.b codePath changed\n')


class Info:
    def __init__(self, seconds):
        self.modification_date = seconds


class Seeker:
    def __init__(self, infos):
        self.file_infos = infos


class Context:
    def __init__(self, root, key, with_times=True):
        patterns = pm.__artifacts_v2__[key]['paths']
        self.found = sorted(str(p) for p in root.rglob('*') if p.is_file() and any(
            fnmatch.fnmatchcase('root/' + p.relative_to(root).as_posix(), pat) for pat in patterns))
        self.infos = {p: Info(FILE_TIME) for p in self.found} if with_times else None

    def get_files_found(self):
        return self.found

    def get_seeker(self):
        return Seeker(self.infos) if self.infos is not None else object()

    @staticmethod
    def get_relative_path(path):
        return path


def run(root, key, with_times=True):
    headers, rows, source = getattr(pm, key).__wrapped__(Context(root, key, with_times))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    for row in rows:
        assert len(row) == len(names)
    return [dict(zip(names, r)) for r in rows], source


class TestCriticalLog(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)

    def write(self, base, text):
        folder = self.root / base / 'data/system'
        folder.mkdir(parents=True)
        (folder / 'uiderrors.txt').write_text(text, encoding='utf-8')

    def test_entries(self):
        self.write('', LOG)
        with mock.patch.object(pm.base, 'logfunc') as log:
            rows, source = run(self.root, 'packageManagerCriticalLog')
        self.assertTrue(source.endswith('uiderrors.txt'))
        self.assertEqual([r['Time (as stored)'] for r in rows], ['', '10/26/21 1:00 PM', '10/26/21 9:53 AM',
                                                                 '26.10.21 13:05'])
        self.assertEqual(rows[0]['Message'], 'stray line before any entry')
        self.assertEqual((rows[2]['Message'], rows[2]['Lines'], rows[2]['Line']),
                         ('Adding duplicate app id: 10123 name=com.example.a\n  second line of the same message',
                          2, 3))
        self.assertEqual([r['Kind'] for r in rows], ['stray line before any entry',
                                                     'No settings file; creating initial state',
                                                     'Adding duplicate app id',
                                                     'Package com.example.b codePath changed'])
        self.assertIn('5 lines, 4 rows', log.call_args_list[-1][0][0])

    def test_blank_lines(self):
        self.write('', '10/26/21 1:00 PM: first: a\n\n10/26/21 1:01 PM: second: b\n'
                       '  continued\n\n  after a blank\n\n')
        with mock.patch.object(pm.base, 'logfunc') as log:
            rows = run(self.root, 'packageManagerCriticalLog')[0]
        self.assertIn('7 lines, 2 rows, 2 blank lines not kept', log.call_args_list[-1][0][0])
        self.assertEqual([(r['Message'], r['Lines']) for r in rows],
                         [('first: a', 1), ('second: b\n  continued\n\n  after a blank', 4)])
        self.assertEqual(list(rows[0]), ['Time (as stored)', 'Kind', 'Message', 'Line', 'Lines'])

    def test_second_copy_not_doubled(self):
        self.write('', LOG)
        self.write('mirror', LOG)
        self.assertEqual(len(run(self.root, 'packageManagerCriticalLog')[0]), 4)

    def test_wrapper_finds_the_entry_and_file(self):
        func = getattr(pm, 'packageManagerCriticalLog').__wrapped__
        self.assertEqual(func.__globals__['__artifacts_v2__']['packageManagerCriticalLog']['name'],
                         'Package Manager - Critical Log')
        self.assertTrue(inspect.getfile(func).endswith('packageManagerLogs.py'))
        self.assertEqual(func.__module__, pm.__name__)  # reported as run by the LEXIS module
        self.assertTrue(getattr(pm.base, 'lexis_applied', False), 'patches/packageManagerLogs.diff no longer applies')
        self.assertEqual(sorted(pm.__artifacts_v2__), ['packageManagerCriticalLog', 'packageWatchdog'])


class TestWatchdog(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)

    def write(self, data, base=''):
        folder = self.root / base / 'data/system'
        folder.mkdir(parents=True)
        (folder / 'package-watchdog.xml').write_bytes(data)

    def check(self, rows):
        self.assertEqual(len(rows), 4)
        first, second, unknown, third = rows
        self.assertEqual(list(first)[8:], ['File Time (modified, UTC)', 'Version', 'Other (as stored)'])
        self.assertEqual(first['File Time (modified, UTC)'],
                         datetime.datetime.fromtimestamp(FILE_TIME, datetime.timezone.utc))
        self.assertEqual((first['Observer'], first['Package'], first['Remaining Duration (ms, as stored)'],
                          first['Health Check Duration (ms, as stored)'], first['Passed Health Check'],
                          first['Mitigation Calls (count)'], first['Version']),
                         ('rescue-party-observer', 'com.example.a', '172000000', str(LONG_MAX), 'true', 0, '1'))
        self.assertEqual((second['Mitigation Calls (uptime ms offsets, as stored)'],
                          second['Mitigation Calls (count)'], second['Passed Health Check'],
                          second['Other (as stored)']), ('-3000,-1200', 2, 'false', '{"new-attr": "x"}'))
        self.assertEqual((third['Observer'], third['Package'], third['Other (as stored)']),
                         ('rollback-observer', 'com.example.c', '<note> {"k2": "w"}'))
        self.assertEqual(unknown['Other (as stored)'], '<future-element> {"k": "v"}')

    def test_abx(self):
        self.write(abx(WATCHDOG))
        self.check(run(self.root, 'packageWatchdog')[0])

    def test_plain(self):
        self.write(("<?xml version='1.0' encoding='utf-8' standalone='yes' ?>\n" + plain(*WATCHDOG)).encode())
        self.check(run(self.root, 'packageWatchdog')[0])

    def test_no_file_time(self):
        self.write(abx(WATCHDOG))
        rows = run(self.root, 'packageWatchdog', with_times=False)[0]
        self.assertEqual(rows[0]['File Time (modified, UTC)'], '')

    def test_second_copy_not_doubled(self):
        self.write(abx(WATCHDOG))
        self.write(abx(WATCHDOG), 'other_root')
        self.assertEqual(len(run(self.root, 'packageWatchdog')[0]), 4)

    def test_malformed(self):
        for data in (abx(WATCHDOG)[:60], b'<package-watchdog><observer name="x">', b'ABX\x00\x10\x77'):
            shutil.rmtree(self.root / 'data', True)
            self.write(data)
            with mock.patch.object(pm.base, 'logfunc') as log:
                rows, source = run(self.root, 'packageWatchdog')
            self.assertEqual((rows, source), ([], ''))
            self.assertIn('not read', log.call_args[0][0])


if __name__ == '__main__':
    unittest.main()
