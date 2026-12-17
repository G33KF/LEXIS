"""LEXIS_BackupManager: the public backupManager with the LEXIS patch, served under the public keys. fb-schedule,
pending journals and backup_enabled built with DataOutputStream-style bytes (invented values), the user taken from the
path, the file time from the seeker, bad files logged, and the LEXIS extras: bytes after the schedule entries logged,
a byte-identical copy under a second root read once."""
import datetime
import fnmatch
import pathlib
import shutil
import struct
import sys
import tempfile
import unittest
from unittest import mock

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_BackupManager as backup  # pylint: disable=wrong-import-position

T0 = 1_637_000_000_000
FILE_TIME = 1_638_000_000
KEYS = ('backupFullSchedule', 'backupPending', 'backupEverBackedUp', 'backupEnabled')


def utf(text):
    raw = text.encode()
    return struct.pack('>H', len(raw)) + raw


def schedule(entries, version=1):
    return struct.pack('>ii', version, len(entries)) + b''.join(utf(n) + struct.pack('>q', t) for n, t in entries)


def journal(*names):
    return b''.join(utf(n) for n in names)


def lay(root, base='data/backup', sched=None, journals=None, enabled=b'\x01'):
    folder = root / base
    (folder / 'pending').mkdir(parents=True)
    (folder / 'fb-schedule').write_bytes(schedule([('com.example.a', T0), ('com.example.b', 0)])
                                         if sched is None else sched)
    for name, data in (journals or {'journal1.tmp': journal('com.example.a', '@pm@', 'com.example.a')}).items():
        (folder / 'pending' / name).write_bytes(data)
    if enabled is not None:
        (folder / 'backup_enabled').write_bytes(enabled)


class Info:
    def __init__(self, seconds):
        self.modification_date = seconds


class Seeker:
    def __init__(self, infos):
        self.file_infos = infos


class Context:
    """The files the artifact's paths match, as the seeker gives them (fnmatch on root/ + the path)."""
    def __init__(self, root, key, with_times=True):
        patterns = backup.__artifacts_v2__[key]['paths']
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
    headers, rows, _ = getattr(backup, key).__wrapped__(Context(root, key, with_times))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    for row in rows:
        assert len(row) == len(names)
    return [dict(zip(names, r)) for r in rows]


class TestBackup(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)

    def test_lexis_serves_the_public_keys(self):
        self.assertTrue(backup.base.lexis_applied)
        self.assertEqual(tuple(backup.__artifacts_v2__), KEYS)
        for key in KEYS:
            self.assertEqual(getattr(backup, key).__wrapped__.__module__, backup.__name__)

    def test_schedule(self):
        lay(self.root)
        rows = run(self.root, 'backupFullSchedule')
        self.assertEqual([(r['Package'], r['Number (as stored)'], r['Android User']) for r in rows],
                         [('com.example.a', T0, '0'), ('com.example.b', 0, '0')])
        self.assertEqual(rows[0]['Time (UTC)'], datetime.datetime.fromtimestamp(T0 / 1000, datetime.timezone.utc))
        self.assertEqual(rows[1]['Time (UTC)'], '')

    def test_bytes_after_the_schedule_are_logged(self):
        lay(self.root, sched=schedule([('com.example.a', T0)]) + b'\x00\x01')
        with mock.patch.object(backup.base, 'logfunc') as log:
            self.assertEqual([r['Package'] for r in run(self.root, 'backupFullSchedule')], ['com.example.a'])
        self.assertTrue(any('2 bytes after the 1 entries' in str(c) for c in log.call_args_list))

    def test_journal_counts_and_file_time(self):
        lay(self.root)
        rows = {r['Package']: r for r in run(self.root, 'backupPending')}
        self.assertEqual((rows['com.example.a']['Times Recorded'], rows['@pm@']['Times Recorded']), (2, 1))
        self.assertEqual(rows['@pm@']['Journal'], 'journal1.tmp')
        self.assertEqual(rows['@pm@']['File Time (modified, UTC)'],
                         datetime.datetime.fromtimestamp(FILE_TIME, datetime.timezone.utc))
        no_time = run(self.root, 'backupPending', with_times=False)
        self.assertEqual({r['File Time (modified, UTC)'] for r in no_time}, {''})

    def test_enabled(self):
        lay(self.root, enabled=b'\x00')
        lay(self.root, base='data/system_ce/10/backup', enabled=b'\x01')
        rows = {r['Android User']: r for r in run(self.root, 'backupEnabled')}
        self.assertEqual((rows['0']['Backup Enabled'], rows['0']['Stored Byte']), ('no', 0))
        self.assertEqual((rows['10']['Backup Enabled'], rows['10']['Stored Byte']), ('yes', 1))

    def test_enabled_empty_file_reads_as_enabled(self):
        lay(self.root, enabled=b'')
        with mock.patch.object(backup.base, 'logfunc') as log:
            rows = run(self.root, 'backupEnabled')
        self.assertEqual([(r['Backup Enabled'], r['Stored Byte']) for r in rows], [('yes (empty file)', '')])
        self.assertTrue(any('empty' in str(c) for c in log.call_args_list))

    def test_bad_files_logged(self):
        lay(self.root, sched=schedule([('com.example.a', T0)])[:-3],
            journals={'journal2.tmp': journal('com.example.c') + b'\x00\x09com'})
        with mock.patch.object(backup.base, 'logfunc') as log:
            self.assertEqual(run(self.root, 'backupFullSchedule'), [])
            self.assertEqual([r['Package'] for r in run(self.root, 'backupPending')], ['com.example.c'])
        self.assertEqual(len(log.call_args_list), 2)
        lay(self.root, base='other/data/backup', sched=schedule([('com.example.a', T0)], version=2))
        with mock.patch.object(backup.base, 'logfunc') as log:
            self.assertEqual(run(self.root, 'backupFullSchedule'), [])
        self.assertTrue(any('version 2' in str(c) for c in log.call_args_list))

    def test_second_copy_read_once(self):
        lay(self.root)
        lay(self.root, base='data_mirror/data_ce/null/0/backup')
        lay(self.root, base='copy/data/backup')
        self.assertEqual(len(run(self.root, 'backupFullSchedule')), 2)
        self.assertEqual(len(run(self.root, 'backupPending')), 2)
        self.assertEqual(len(run(self.root, 'backupEnabled')), 1)


if __name__ == '__main__':
    unittest.main()
