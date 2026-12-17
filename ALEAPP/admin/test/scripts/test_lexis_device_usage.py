"""LEXIS_DeviceUsageLogcat (public deviceUsageLogcat + patch: bug reports, extra/logcat.txt): tag-anchored rules, year and zone, screen sessions, bug reports and ALEX epoch lines,
buffer switches, file order for a log without a year, UTC order across formats and a bad zip date."""
import io
import os
import pathlib
import sys
import tempfile
import types
import unittest
import zipfile
from unittest import mock
from datetime import datetime, timezone

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
# pylint: disable=wrong-import-position
from admin.test.scripts import bugreport_fixture as base
from scripts import dumpstate_reader
from scripts.lexis_artifacts import LEXIS_DeviceUsageLogcat as usage
# the patched public module's names reach the shim at import (lexis_common.extend)
# pylint: disable=no-member

U = '  1000  1234  1250 I '


def properties(zone):
    def field(number, value):
        return bytes([number << 3 | 2, len(value)]) + value
    return field(1, field(1, b'persist.sys.timezone') + field(2, zone.encode()))


class Context:
    def __init__(self, files, infos=None):
        self.files = files
        self.seeker = types.SimpleNamespace(file_infos=infos or {})

    def get_seeker(self):
        return self.seeker

    def get_files_found(self):
        return self.files

    @staticmethod
    def get_relative_path(path):
        return path


class Tree:
    def __init__(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.files = []
        self.infos = {}

    def put(self, relative, data, mtime=None, recorded=True):
        path = self.root / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data if isinstance(data, bytes) else data.encode())
        if mtime:
            stamp = datetime.fromisoformat(mtime).replace(tzinfo=timezone.utc).timestamp()
            os.utime(path, (stamp, stamp))
            if recorded:  # the time the input records for the file, which the module reads; the staged copy's is not
                self.infos[str(path)] = types.SimpleNamespace(times=types.SimpleNamespace(modified=stamp))
        self.files.append(str(path))
        return str(path)

    def zone(self, name='Europe/Rome'):
        return self.put('data/property/persistent_properties', properties(name))

    def run(self, files=None):
        dumpstate_reader.clear_cache()
        context = Context(self.files if files is None else files, self.infos)
        return (usage.deviceUsageLogcatEvents.__wrapped__(context)[1],
                usage.deviceUsageLogcatSessions.__wrapped__(context)[1])


def log(*lines):
    return '\n'.join(lines) + '\n'


class TestDeviceUsage(unittest.TestCase):
    def test_rules_classify_only_matching_lines(self):
        self.assertEqual(usage._classify('screen_toggled', '1', 'events')[0].rule_id,  # pylint: disable=protected-access
                         'screen_toggled_on')
        cases = [('screen_toggled', '2', ''), ('Foo', 'screen_toggled: 1', ''), ('screen_toggled', '1', 'main'),
                 ('wm_set_resumed_activity', '[-1,NULL,setResumedActivity]', 'events'),
                 ('ActivityTaskManager', 'START u0 {act=android.intent.action.MAIN} from uid 1000', '')]
        for tag, message, buffer in cases:
            self.assertIsNone(usage._classify(tag, message, buffer), (tag, message))  # pylint: disable=protected-access
        rule, package = usage._classify(  # pylint: disable=protected-access
            'ActivityTaskManager', 'START u0 {act=android.intent.action.MAIN cmp=com.example.chat/.Main} from uid 1', '')
        self.assertEqual((rule.rule_id, package), ('atm_start_intent', 'com.example.chat'))
        self.assertTrue(all('/+/' in r.source or '/blob/' in r.source for r in usage.RULES))

    def test_year_from_recorded_mtime_across_a_new_year(self):
        tree = Tree()
        tree.zone('UTC')
        tree.put('data/misc/logd/logcat', log('12-31 23:59:00.000' + U + 'screen_toggled: 1',
                                              '01-01 00:01:00.000' + U + 'screen_toggled: 0',
                                              '01-01 00:01:01.000' + U + 'other: x'), mtime='2027-01-01 00:05:00')
        rows, sessions = tree.run()
        self.assertEqual([r[0] for r in rows], [datetime(2026, 12, 31, 23, 59, tzinfo=timezone.utc),
                                                datetime(2027, 1, 1, 0, 1, tzinfo=timezone.utc)])
        self.assertEqual({r[2] for r in rows}, {usage.FILE_TIME_SOURCE})
        self.assertEqual(sessions[0][4], 120.0)

    def test_staged_copy_time_is_not_a_year_source(self):
        tree = Tree()
        tree.zone('UTC')
        tree.put('data/misc/logd/logcat', log('12-31 23:59:00.000' + U + 'screen_toggled: 1',
                                              '01-01 00:01:00.000' + U + 'screen_toggled: 0',
                                              '01-01 00:02:00.000' + U + 'screen_toggled: 1'), mtime='2027-01-01 00:05:00',
                 recorded=False)
        rows, _ = tree.run()
        self.assertEqual({(r[0], r[2]) for r in rows}, {('', '')})

    def test_missing_zone_leaves_utc_empty(self):
        tree = Tree()
        tree.put('data/misc/logd/logcat', log('07-22 10:00:00.000' + U + 'screen_toggled: 1',
                                              '07-22 10:00:01.000' + U + 'x: y', '07-22 10:00:02.000' + U + 'x: y',
                                              '07-22 10:05:00.000' + U + 'screen_toggled: 0'), mtime='2026-07-23 00:00:00')
        rows, sessions = tree.run()
        self.assertEqual({(r[0], r[3]) for r in rows}, {('', '')})
        self.assertEqual(rows[0][1:3], ('07-22 10:00:00.000', usage.FILE_TIME_SOURCE))
        self.assertEqual((sessions[0][0], sessions[0][4]), ('', 300.0))

    def test_sessions_pair_on_and_off_and_keep_the_open_one(self):
        tree = Tree()
        tree.zone()
        tree.put('data/misc/logd/logcat', log(
            '--------- beginning of events',
            '2026-07-22 10:00:00.000' + U + 'screen_toggled: 1',
            '2026-07-22 10:00:01.000' + U + 'wm_resume_activity: [0,1,2,com.example.launcher/.Home]',
            '2026-07-22 10:00:02.000' + U + 'wm_set_keyguard_shown: [0,0,0,0,setKeyguardShown]',
            '2026-07-22 10:00:03.000' + U + 'wm_set_resumed_activity: [0,com.example.chat/.Main,x]',
            '2026-07-22 10:00:04.000' + U + 'wm_resume_activity: [0,1,2,com.example.chat/.Main]',
            '2026-07-22 10:00:05.000' + U + 'wm_resume_activity: [0,1,2,com.example.maps/.Map]',
            '2026-07-22 10:01:00.000' + U + 'screen_toggled: 0',
            '2026-07-22 10:01:01.000' + U + 'power_sleep_requested: 0',
            '2026-07-22 11:00:00.000' + U + 'power_screen_state: [1,0,0,0,152]',
            '2026-07-22 11:00:01.000' + U + 'screen_toggled: 1'))
        rows, sessions = tree.run()
        self.assertEqual(len(rows), 10)
        first, second = sessions
        # upstream: a keyguard-hidden line before the end moves the start there, and the resumes before it are out
        self.assertEqual(first[0], datetime(2026, 7, 22, 8, 0, 2, tzinfo=timezone.utc))
        self.assertEqual((first[4], first[5], first[7]), (58.0, 'keyguard_hidden', 'screen_toggled_off'))
        self.assertEqual(first[9], 'com.example.chat, com.example.maps')
        self.assertEqual((second[1], second[5], second[7], second[9]), ('', 'power_screen_state_on', usage.OPEN_AT_END, ''))

    def test_charger_rows_only_where_the_state_changes(self):
        tree = Tree()
        tree.put('data/log/android_logs/events', log(
            '2026-07-22 10:00:00.000' + U + 'battery_status: [2,2,1,2,Li-ion]',
            '2026-07-22 10:10:00.000' + U + 'battery_status: [5,2,1,2,Li-ion]',
            '2026-07-22 10:20:00.000' + U + 'battery_status: [3,2,1,0,Li-ion]',
            '2026-07-22 10:30:00.000' + U + 'battery_status: [3,3,1,0,Li-ion]'))
        rows, _ = tree.run()
        self.assertEqual([r[4] for r in rows], ['First charger state observed: connected', 'Charger disconnected'])

    def test_text_that_is_not_logcat_is_not_read(self):
        tree = Tree()
        tree.zone()
        tree.put('data/log/LogService/0/eventinfo.log', log('{"Eventid": 1, "screen_toggled": 1}') * 10)
        tree.put('data/log/notes.txt', log('12-31 23:59:00.000' + U + 'screen_toggled: 1', 'not a log line', 'nor this'))
        tree.put('data/log/archive.zip', b'PK\x03\x04' + log('2026-07-22 10:00:00.000' + U + 'screen_toggled: 1').encode() * 5)
        rows, sessions = tree.run()
        self.assertEqual((rows, sessions), ([], []))

    def test_bug_report_event_log_rows_are_classified(self):
        tree = Tree()
        text = (base.BANNER.format(report='2026-11-02 10:15:30') + '\n' + base.HEADER['a16'] + '\n'
                + base.properties('a16', 'Europe/Paris', 'reboot,userrequested,1')
                + '------ EVENT LOG (logcat -b events -v threadtime -v printable -v uid -d *:v) ------\n'
                + '11-01 21:05:10.100' + U + 'screen_toggled: 1\n'
                + '11-01 21:05:11.000' + U + 'am_proc_bound: [0,4321,com.example.chat]\n'
                + "------ 0.100s was the duration of 'EVENT LOG' ------\n\n== dumpstate: done (id 1)\n")
        tree.put('sdcard/bugreports/dumpstate.txt', text)
        rows, sessions = tree.run()
        self.assertEqual(len(rows), 1)
        self.assertEqual(rows[0][:5], (datetime(2026, 11, 1, 20, 5, 10, 100000, tzinfo=timezone.utc),
                                       '11-01 21:05:10.100', 'bug report time', 'Europe/Paris',
                                       'Screen on (started waking up)'))
        self.assertEqual(rows[0][9], 'events')
        self.assertEqual(sessions[0][7], usage.OPEN_AT_END)

    def test_overlapping_paths_do_not_duplicate_rows(self):
        tree = Tree()
        path = tree.put('data/misc/logd/logcat', log('2026-07-22 10:00:00.000' + U + 'screen_toggled: 1',
                                                     '2026-07-22 10:00:01.000' + U + 'x: y',
                                                     '2026-07-22 10:00:02.000' + U + 'x: y'))
        rows, _ = tree.run([path, path, path.replace('/', os.sep)])
        self.assertEqual(len(rows), 1)

    def test_alex_epoch_lines_are_classified(self):
        tree = Tree()
        tree.put('extra/logcat.txt', log('--------- beginning of system',
                                         '  1784714400.250  1000  1234  1250 I PowerManagerService: Waking up from '
                                         'Asleep (uid=1000, reason=WAKE_REASON_POWER_BUTTON, details=android.policy:POWER)...',
                                         '  1784714401.000  1234  1250 I other: x', '  1784714402.000  1234  1250 I other: y'))
        rows, _ = tree.run()
        self.assertEqual(rows[0][:4], (datetime(2026, 7, 22, 10, 0, 0, 250000, tzinfo=timezone.utc),
                                       '1784714400.250', 'epoch as printed', ''))
        self.assertEqual((rows[0][6], rows[0][9]), ('pms_waking_up', 'system'))

    def test_logcat_inside_a_zip_is_read_with_the_member_time(self):
        def archive(*members):
            data = io.BytesIO()
            with zipfile.ZipFile(data, 'w') as z:
                for name, stamp, body in members:
                    z.writestr(zipfile.ZipInfo(name, stamp), body)
            return data.getvalue()
        inner = archive(('events.log', (2026, 7, 23, 0, 0, 0),
                         log('07-22 10:00:00.000' + U + 'screen_toggled: 1', '07-22 10:00:01.000' + U + 'x: y',
                             '07-22 10:00:02.000' + U + 'x: y')))
        tree = Tree()
        tree.zone('UTC')
        zip_path = tree.put('data/log/archive.zip', archive(
            ('logcat/main.log', (2027, 1, 1, 0, 5, 0), log('12-31 23:59:00.000' + U + 'screen_toggled: 1',
                                                           '01-01 00:01:00.000' + U + 'screen_toggled: 0',
                                                           '01-01 00:01:01.000' + U + 'other: x')),
            ('notes.txt', (2027, 1, 1, 0, 5, 0), log('12-31 23:59:00.000' + U + 'screen_toggled: 1', 'not a log line')),
            ('inner.zip', (2026, 7, 23, 0, 0, 0), inner)), mtime='2030-05-05 00:00:00')
        rows, _ = tree.run()
        self.assertEqual([(r[0], r[2], r[11]) for r in rows], [
            (datetime(2026, 12, 31, 23, 59, tzinfo=timezone.utc), 'zip member modification time',
             zip_path + '!/logcat/main.log'),
            (datetime(2027, 1, 1, 0, 1, tzinfo=timezone.utc), 'zip member modification time',
             zip_path + '!/logcat/main.log'),
            (datetime(2026, 7, 22, 10, 0, tzinfo=timezone.utc), 'zip member modification time',
             zip_path + '!/inner.zip!/events.log')])


    def test_a_log_without_a_year_keeps_the_order_of_the_file(self):
        tree = Tree()
        tree.put('data/misc/logd/logcat', log('12-31 23:59:00.000' + U + 'screen_toggled: 1',
                                              '01-01 00:01:00.000' + U + 'screen_toggled: 0',
                                              '01-01 00:01:01.000' + U + 'other: x'))
        rows, sessions = tree.run()
        self.assertEqual([r[1] for r in rows], ['12-31 23:59:00.000', '01-01 00:01:00.000'])
        self.assertEqual([(s[2], s[3]) for s in sessions], [('12-31 23:59:00.000', '01-01 00:01:00.000')])

    def test_a_switch_to_line_sets_the_buffer(self):
        tree = Tree()
        tree.put('data/misc/logd/logcat', log('--------- beginning of main',
                                              '2026-07-22 10:00:00.000' + U + 'other: x',
                                              '--------- switch to events',
                                              '2026-07-22 10:00:01.000' + U + 'screen_toggled: 1',
                                              '--------- switch to main',
                                              '2026-07-22 10:00:02.000' + U + 'screen_toggled: 0',
                                              '2026-07-22 10:00:03.000' + U + 'other: y'))
        rows, _ = tree.run()
        self.assertEqual([(r[6], r[9]) for r in rows], [('screen_toggled_on', 'events')])

    def test_rows_of_two_formats_are_ordered_on_their_utc_time(self):
        tree = Tree()
        tree.zone()  # Europe/Rome, UTC+02:00 in July
        sleep = datetime(2026, 7, 22, 8, 5, tzinfo=timezone.utc).timestamp()
        tree.put('data/misc/logd/logcat', log(f'  {sleep:.3f}  1234  1250 I power_sleep_requested: 0',
                                              f'  {sleep + 1:.3f}  1234  1250 I other: x',
                                              '2026-07-22 10:00:00.000' + U + 'screen_toggled: 1',
                                              '2026-07-22 10:00:01.000' + U + 'other: y'))
        rows, sessions = tree.run()
        self.assertEqual([r[6] for r in rows], ['screen_toggled_on', 'power_sleep_requested'])
        self.assertEqual([(s[5], s[7], s[4]) for s in sessions], [('screen_toggled_on', 'power_sleep_requested', 300.0)])

    def test_a_bad_zip_date_is_logged_and_gives_no_year(self):
        lines = log('07-22 10:00:00.000' + U + 'screen_toggled: 1', '07-22 10:00:01.000' + U + 'x: y',
                    '07-22 10:00:02.000' + U + 'x: y')
        data = io.BytesIO()
        with zipfile.ZipFile(data, 'w') as z:
            z.writestr(zipfile.ZipInfo('logcat/main.log', (2026, 7, 22, 0, 0, 0)), lines)
        raw = bytearray(data.getvalue())
        # month 0 in the DOS date, in the local header and in the central directory record
        for offset in (raw.rfind(b'PK\x03\x04') + 10, raw.rfind(b'PK\x01\x02') + 12):
            raw[offset + 2:offset + 4] = (((2026 - 1980) << 9) | (0 << 5) | 22).to_bytes(2, 'little')
        tree = Tree()
        path = tree.put('data/log/archive.zip', bytes(raw))
        with mock.patch.object(usage.base, 'logfunc') as logged:  # where the patched module runs
            rows, _ = tree.run()
        self.assertEqual([(r[1], r[2], r[11]) for r in rows], [('07-22 10:00:00.000', '', path + '!/logcat/main.log')])
        self.assertTrue(any('invalid ZIP date' in str(call) for call in logged.call_args_list))


if __name__ == '__main__':
    unittest.main()
