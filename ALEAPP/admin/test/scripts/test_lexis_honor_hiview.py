"""LEXIS_HonorLogServiceEvents reads HiView eventinfo lines loose and inside nested zips, once per line."""
import io
import json
import pathlib
import sys
import tempfile
import unittest
from unittest import mock
import zipfile
from datetime import datetime, timezone

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_HonorLogServiceEvents as hiview  # pylint: disable=wrong-import-position

HEADER = {'Base': 'x', 'C1': '', 'LogVersion': '1', 'OSVersion': 'y'}
NOTE = {'Eventid': 990220344, 'HappenTime': '20260722120000', 'Ms': '7', 'PKG': 'com.example.chat', 'PNAMEID': 'com.example.sys',
        'PVERSIONID': '1.0', 'CHANNELNAME': 'a; b', 'COMMONPARA_SENSITIVE_INFO': {'k': 1}}
USE = {'Eventid': 990000016, 'HappenTime': '20260722130000', 'Ms': '250', 'PN': 'com.example.maps', 'COUNT': 3}
USE2 = {'Eventid': 990000016, 'HappenTime': '20260722090000', 'Ms': '0', 'PN': 'com.example.chat', 'TIME': 9}
DEEP = {'Eventid': 1, 'HappenTime': '20260722100000', 'Ms': '1'}


def lines(*events):
    return '\n'.join(json.dumps(e) for e in events).encode()


def zipped(name, data):
    out = io.BytesIO()
    with zipfile.ZipFile(out, 'w') as z:
        z.writestr(name, data)
    return out.getvalue()


def properties(zone):
    def field(number, value):
        return bytes([number << 3 | 2, len(value)]) + value
    record = field(1, b'persist.sys.timezone') + field(2, zone.encode())
    return field(1, record)


class Context:
    def __init__(self, files):
        self.files = files

    def get_files_found(self):
        return self.files

    @staticmethod
    def get_relative_path(path):
        return path


def tree(zone='Europe/Rome'):
    root = pathlib.Path(tempfile.mkdtemp())
    service = root / 'log/LogService/0'
    (service / 'done').mkdir(parents=True)
    files = []

    def put(path, data):
        path.write_bytes(data)
        files.append(str(path))
    put(service / 'eventinfo.log1', lines(HEADER, NOTE, USE))
    # the same NOTE line packed later into a zip of a zip, beside a line only the zip holds
    put(service / 'done/Eventid_x_eventinfo_NORMAL.zip',
        zipped('Eventid_x_eventinfo_ALL.zip', zipped('Eventid_x_eventinfo_NORMAL.log', lines(HEADER, NOTE, USE2))))
    # four zip levels: deeper than the module reads
    put(service / 'done/deep.zip', zipped('a.zip', zipped('b.zip', zipped('c.zip', zipped('eventinfo.log', lines(DEEP))))))
    put(service / 'vibration_info.txt', b'1;VibrationEffect{...};0;com.example')
    put(service / 'hiview_quota.db', b'SQLite format 3\x00')
    if zone:
        (root / 'data/property').mkdir(parents=True)
        put(root / 'data/property/persistent_properties', properties(zone))
    return files


def run(files):
    hiview._CACHE.clear()  # pylint: disable=protected-access
    context = Context(files)
    return (hiview.honorHiViewEvents.__wrapped__(context), hiview.honorHiViewEventSummary.__wrapped__(context))


class TestEvents(unittest.TestCase):
    def test_one_row_per_line_with_copies_and_no_header(self):
        (headers, rows, sources), _ = run(tree())
        self.assertEqual(len(headers), len(rows[0]))
        self.assertEqual([r[3] for r in rows], ['990000016', '990220344', '990000016'])
        note = rows[1]
        self.assertEqual(note[9], 2)
        # files are read in path order: done/... before eventinfo.log1, so the zip member is the first copy
        self.assertTrue(note[10].endswith('Eventid_x_eventinfo_ALL.zip!/Eventid_x_eventinfo_NORMAL.log'))
        self.assertTrue(rows[0][10].endswith('Eventid_x_eventinfo_ALL.zip!/Eventid_x_eventinfo_NORMAL.log'))
        self.assertTrue(rows[2][10].endswith('eventinfo.log1'))
        self.assertEqual(sorted(pathlib.Path(s).name for s in sources.split('\n')),
                         ['Eventid_x_eventinfo_NORMAL.zip', 'eventinfo.log1'])

    def test_local_time_converted_with_the_device_zone(self):
        (_, rows, _), _ = run(tree())
        note = rows[1]
        self.assertEqual(note[1], '2026-07-22 12:00:00.007')
        self.assertEqual(note[0], datetime(2026, 7, 22, 10, 0, 0, 7000, tzinfo=timezone.utc))
        self.assertEqual(note[2], 'Europe/Rome')

    def test_no_zone_leaves_utc_empty(self):
        (_, rows, _), _ = run(tree(zone=''))
        self.assertEqual({(r[0], r[2]) for r in rows}, {('', '')})
        self.assertEqual(rows[2][1], '2026-07-22 13:00:00.250')

    def test_package_fields_and_other_fields(self):
        (_, rows, _), _ = run(tree())
        note, use = rows[1], rows[2]
        self.assertEqual((note[4], note[5], note[6], note[7]), ('com.example.chat', 'PKG', 'com.example.sys', '1.0'))
        self.assertEqual(note[8], 'CHANNELNAME=a; b; COMMONPARA_SENSITIVE_INFO={"k": 1}')
        self.assertEqual((use[4], use[5], use[8]), ('com.example.maps', 'PN', 'COUNT=3'))

    def test_summary_per_event_id(self):
        _, (headers, summary, _) = run(tree())
        self.assertEqual(len(headers), len(summary[0]))
        first = summary[0]
        self.assertEqual((first[0], first[1]), ('990000016', 2))
        self.assertEqual((first[4], first[5]), ('2026-07-22 09:00:00.000', '2026-07-22 13:00:00.250'))
        self.assertEqual(first[6], 'COUNT, Eventid, HappenTime, Ms, PN, TIME')
        self.assertEqual(first[7], 'com.example.chat, com.example.maps')
        self.assertEqual(summary[1][7], 'com.example.chat')

    def test_lines_that_are_not_json_are_logged(self):
        files = tree()
        cut = pathlib.Path(files[0]).with_name('eventinfo.log2')
        cut.write_bytes(lines(USE) + b'\n{"Eventid": 990220344, "Happen')   # truncated last line
        with mock.patch.object(hiview, 'logfunc') as log:
            (_, rows, _), _ = run(files + [str(cut)])
        self.assertEqual(len(rows), 3)
        self.assertTrue(any('1 lines that are not JSON' in str(c) for c in log.call_args_list))

    def test_two_zones_give_no_utc(self):
        files = tree()
        extra = pathlib.Path(files[0]).parents[2] / 'other/data/property'
        extra.mkdir(parents=True)
        (extra / 'persistent_properties').write_bytes(properties('Asia/Shanghai'))
        (_, rows, _), _ = run(files + [str(extra / 'persistent_properties')])
        self.assertEqual({r[0] for r in rows}, {''})


if __name__ == '__main__':
    unittest.main()
