"""LEXIS_ProcessExitInfo (public processExitInfo.py with the LEXIS patch): AppsExitInfoProto records decoded (names beside numbers, zero defaults, negative int32),
unknown fields reported, a second copy not doubling the rows, a malformed file logged, the per-package summary.
The image holds the file as protobuf (no XML form exists); the bytes here come from a tiny encoder."""
import datetime
import inspect
import pathlib
import shutil
import sys
import tempfile
import unittest
from unittest import mock

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_ProcessExitInfo as pei  # pylint: disable=wrong-import-position


def varint(value):
    value &= (1 << 64) - 1
    out = bytearray()
    while True:
        byte = value & 0x7f
        value >>= 7
        if value:
            out.append(byte | 0x80)
        else:
            out.append(byte)
            return bytes(out)


def num(field, value):
    return varint(field << 3) + varint(value)


def blob(field, data):
    data = data.encode() if isinstance(data, str) else data
    return varint(field << 3 | 2) + varint(len(data)) + data


def record(**kw):
    order = ('pid', 'real_uid', 'package_uid', 'defining_uid', 'process_name', 'connection_group', 'reason',
             'sub_reason', 'status', 'importance', 'pss', 'rss', 'timestamp', 'description', 'state', 'trace_file')
    out = b''
    for number, name in enumerate(order, 1):
        if name in kw:
            out += blob(number, kw[name]) if name in ('process_name', 'description', 'state', 'trace_file') \
                else num(number, kw[name])
    return out + kw.get('extra', b'')


def store(packages, last_update=1_700_000_100_000):
    out = num(1, last_update)
    for name, users in packages:
        pkg = blob(1, name)
        for uid, recs in users:
            user = (num(1, uid) if uid else b'') + b''.join(blob(2, r) for r in recs)
            pkg += blob(2, user)
        out += blob(2, pkg)
    return out


T0 = 1_700_000_000_000


def sample():
    return store([
        ('com.example.alpha', [(10_123, [
            record(pid=4321, real_uid=10_123, package_uid=10_123, defining_uid=10_123, process_name='com.example.alpha',
                   reason=3, sub_reason=3, importance=400, pss=1200, rss=3400, timestamp=T0,
                   description='empty #17', state=b'\x01\x02'),
            record(pid=4400, real_uid=10_123, package_uid=10_123, defining_uid=10_123,
                   process_name='com.example.alpha:remote', reason=2, status=9, importance=125, timestamp=T0 + 60_000,
                   connection_group=1, trace_file='/data/system/procexitstore/anr_x.gz'),
        ])]),
        ('com.example.beta', [(0, [
            record(pid=77, real_uid=1_099_005, package_uid=1_010_200, defining_uid=1_010_200,
                   process_name='com.example.beta', reason=99, sub_reason=77, importance=777, status=-1,
                   timestamp=T0 + 5000, extra=num(30, 5)),
        ])]),
    ])


class Seeker:
    def __init__(self, root):
        self.root = root
        self.file_infos = {}


class Context:
    def __init__(self, root):
        self.root = root
        self.found = sorted(str(p) for p in root.rglob('procexitinfo'))

    def get_files_found(self):
        return self.found

    def get_seeker(self):
        return Seeker(self.root)

    @staticmethod
    def get_relative_path(path):
        return path


def run(root, key='processExitRecords'):
    headers, rows, source = getattr(pei, key).__wrapped__(Context(root))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    for row in rows:
        assert len(row) == len(names)
    return [dict(zip(names, r)) for r in rows], source


class TestProcessExitInfo(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)

    def write(self, data, where='data/system/procexitstore'):
        folder = self.root / where
        folder.mkdir(parents=True, exist_ok=True)
        (folder / 'procexitinfo').write_bytes(data)
        return folder / 'procexitinfo'

    def test_records_decode(self):
        path = self.write(sample())
        rows, source = run(self.root)
        self.assertEqual(source, str(path))
        by_pid = {r['PID']: r for r in rows}
        first = by_pid[4321]
        self.assertEqual(first['Exit Time'], datetime.datetime.fromtimestamp(T0 / 1000, datetime.timezone.utc))
        self.assertEqual((first['Package'], first['Reason (as stored)'], first['Reason (AOSP)'],
                          first['Sub-reason (AOSP)'], first['Importance (AOSP)'], first['Status (as stored)']),
                         ('com.example.alpha', 3, 'REASON_LOW_MEMORY', 'SUBREASON_TOO_MANY_EMPTY',
                          'IMPORTANCE_CACHED', 0))
        self.assertEqual((first['PSS (kB)'], first['RSS (kB)'], first['Description'],
                          first['Process State Summary (hex)'], first['Container UID (as stored)'],
                          first['Android User']),
                         (1200, 3400, 'empty #17', '0102', 10_123, 0))
        second = by_pid[4400]
        self.assertEqual((second['Reason (AOSP)'], second['Sub-reason (as stored)'], second['Sub-reason (AOSP)'],
                          second['Status (as stored)'], second['Connection Group'], second['Trace File'],
                          second['PSS (kB)']),
                         ('REASON_SIGNALED', 0, 'SUBREASON_UNKNOWN', 9, 1, '/data/system/procexitstore/anr_x.gz', 0))

    def test_unknown_codes_and_fields_kept(self):
        self.write(sample())
        beta = {r['PID']: r for r in run(self.root)[0]}[77]
        self.assertEqual((beta['Reason (as stored)'], beta['Reason (AOSP)'], beta['Sub-reason (as stored)'],
                          beta['Sub-reason (AOSP)'], beta['Importance (as stored)'], beta['Importance (AOSP)']),
                         (99, '', 77, '', 777, ''))
        self.assertEqual(beta['Status (as stored)'], -1)
        self.assertEqual(beta['Unknown Fields'], 'field 30 (wire 0) x1')
        self.assertEqual(list(beta)[-1], 'Unknown Fields')
        self.assertEqual((beta['Container UID (as stored)'], beta['Android User'], beta['Real UID']),
                         (0, 10, 1_099_005))

    def test_fixed_and_wrong_wire_fields_counted(self):
        extra = varint(31 << 3 | 5) + b'\x01\x02\x03\x04' + varint(32 << 3 | 1) + bytes(8) + blob(7, 'x')
        self.write(store([('com.example.alpha', [(10_123, [record(pid=5, reason=3, extra=extra)])])]))
        row = run(self.root)[0][0]
        self.assertEqual((row['PID'], row['Reason (as stored)'], row['Unknown Fields']),
                         (5, 3, 'field 31 (wire 5) x1; field 32 (wire 1) x1; field 7 (wire 2) x1'))

    def test_second_copy_not_doubled(self):
        self.write(sample())
        self.write(sample(), 'mirror/data/system/procexitstore')
        rows, source = run(self.root)
        self.assertEqual(len(rows), 3)
        self.assertEqual(len(source.split('\n')), 2)

    def test_malformed_file_logged(self):
        self.write(sample()[:-7])
        self.write(sample(), 'other/data/system/procexitstore')
        with mock.patch.object(pei.base, 'logfunc') as log:
            rows, _ = run(self.root)
        self.assertEqual(len(rows), 3)
        self.assertTrue(any('not read' in str(c) for c in log.call_args_list))

    def test_out_of_range_times_left_empty(self):
        self.write(store([('com.example.alpha', [(10_123, [record(pid=1, timestamp=(1 << 63) - 1)])])],
                         last_update=(1 << 63)))
        with mock.patch.object(pei.base, 'logfunc'):
            rows, _ = run(self.root)
            by_package = run(self.root, 'processExitByPackage')[0]
        self.assertEqual(rows[0]['Exit Time'], '')
        self.assertEqual(by_package[0]['Last Exit'], '')

    def test_by_package(self):
        self.write(sample())
        rows = {r['Package']: r for r in run(self.root, 'processExitByPackage')[0]}
        alpha = rows['com.example.alpha']
        self.assertEqual((alpha['Exit Records'], alpha['Exits by Reason'], alpha['Process Names']),
                         (2, 'REASON_LOW_MEMORY 1; REASON_SIGNALED 1', 'com.example.alpha, com.example.alpha:remote'))
        self.assertEqual(alpha['Last Exit'] - alpha['First Exit'], datetime.timedelta(minutes=1))
        self.assertEqual(rows['com.example.beta']['Exits by Reason'], '99 1')

    def test_wrapper_finds_the_entry_and_file(self):
        for key, name in (('processExitRecords', 'Process Exit Info - Records'),
                          ('processExitByPackage', 'Process Exit Info - By Package')):
            func = getattr(pei, key).__wrapped__
            self.assertEqual(func.__globals__['__artifacts_v2__'][key]['name'], name)
            self.assertTrue(inspect.getfile(func).endswith('processExitInfo.py'))
            self.assertEqual(func.__module__, pei.__name__)  # reported as run by the LEXIS module
        self.assertTrue(getattr(pei.base, 'lexis_applied', False), 'patches/processExitInfo.diff no longer applies')
        self.assertEqual(sorted(pei.__artifacts_v2__), ['processExitByPackage', 'processExitRecords'])

    def test_no_file(self):
        self.assertEqual(run(self.root), ([], ''))


if __name__ == '__main__':
    unittest.main()
