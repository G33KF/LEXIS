"""LEXIS_SyncStatus: the public syncAccounts with the LEXIS patch under the public keys, plus the LEXIS key Sync
Statistics - Days. status and stats protobuf built with a tiny encoder (invented values), authorities joined to
accounts.xml (plain XML here; parse_settings_root also reads ABX), the LEXIS columns after the public ones, unknown or
undecodable fields kept, bad files logged, a mirror copy read once."""
import datetime
import pathlib
import shutil
import sys
import tempfile
import unittest
from unittest import mock

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_SyncStatus as sync  # pylint: disable=wrong-import-position

T0 = 1_637_000_000_000


def varint(value):
    value &= (1 << 64) - 1
    out = b''
    while True:
        byte = value & 0x7f
        value >>= 7
        if value:
            out += bytes([byte | 0x80])
        else:
            return out + bytes([byte])


def num(field, value):
    return varint(field << 3) + varint(value)


def msg(field, payload):
    payload = payload.encode() if isinstance(payload, str) else payload
    return varint(field << 3 | 2) + varint(len(payload)) + payload


def event(when, text):
    return msg(12, num(1, when) + msg(2, text))


ACCOUNTS = ('<?xml version="1.0" encoding="utf-8"?><accounts version="3" nextAuthorityId="9">'
            '<authority id="0" user="0" account="ann@example.org" type="com.example" authority="com.example.mail" '
            'enabled="true" syncable="true" />'
            '<authority id="3" user="10" account="bob@example.com" type="com.example" '
            'authority="com.example.contacts" enabled="true" syncable="1" /></accounts>')


def status_bytes():
    rec3 = (num(2, 3) + num(3, T0) + num(4, 4) + num(5, T0 + 5) + num(6, 3) + msg(7, 'io-error') + num(8, T0 + 1)
            + num(9, 1) + num(11, T0 + 9) + event(T0, 'success Source=PERIODIC Elapsed=0s')
            + event(T0 + 5, 'io-error Source=USER Elapsed=2s') + num(13, T0 - 7)
            + msg(14, num(1, 1500) + num(2, 7) + num(3, 1) + num(4, 2) + num(8, 1) + num(9, 6))
            + msg(15, num(1, 20) + num(2, 1) + num(9, 1)) + b''.join(num(17, v) for v in (0, 0, 0, 0, T0, 0))
            + num(99, 42))
    rec0 = num(3, T0 + 2) + num(6, -1) + event(T0 + 2, 'success Source=OTHER Elapsed=0s')
    rec_lost = num(2, 57) + num(3, T0 + 3) + num(4, 1)
    return msg(1, rec3) + msg(1, rec0) + msg(1, rec_lost)


def stats_bytes():
    day = 18_978
    return (msg(1, num(1, day) + num(2, 55) + num(3, 1234) + num(4, 5) + num(5, 99))
            + msg(1, num(1, day - 1) + num(2, 9) + num(3, 50)))


def tree(root, sub='data/system/sync', status=None, stats=None):
    folder = root / sub
    folder.mkdir(parents=True)
    (folder / 'accounts.xml').write_text(ACCOUNTS, encoding='utf-8')
    (folder / 'status').write_bytes(status_bytes() if status is None else status)
    (folder / 'stats').write_bytes(stats_bytes() if stats is None else stats)


class Seeker:
    file_infos = {}


class Context:
    def __init__(self, root):
        self.found = sorted(str(p) for p in root.rglob('*') if p.is_file())

    def get_files_found(self):
        return self.found

    @staticmethod
    def get_seeker():
        return Seeker()

    @staticmethod
    def get_relative_path(path):
        return path


def run(root, key):
    headers, rows, _ = getattr(sync, key).__wrapped__(Context(root))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    for row in rows:
        assert len(row) == len(names)
    return [dict(zip(names, r)) for r in rows]


class TestSync(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)

    def test_status_rows(self):
        tree(self.root)
        rows = {r['Authority ID']: r for r in run(self.root, 'syncStatusAuthorities')}
        self.assertEqual(sorted(rows), [0, 3, 57])
        row = rows[3]
        self.assertEqual((row['User'], row['Account'], row['Authority']), ('10', 'bob@example.com',
                                                                            'com.example.contacts'))
        self.assertEqual(row['Last Success Time'],
                         datetime.datetime.fromtimestamp(T0 / 1000, datetime.timezone.utc))
        self.assertEqual((row['Last Success Source'], row['Last Failure Source'], row['Last Failure Message']),
                         ('PERIODIC', 'USER', 'io-error'))
        self.assertEqual((row['Pending'], row['Initialize'], row['Events Kept']), ('true', 'false', 2))
        self.assertEqual((row['Total Syncs'], row['Total Failures'], row['Total Cancels'],
                          row['Total Elapsed (as stored)']), (7, 1, 2, 1500))
        self.assertEqual(row['Total Syncs by Source'], 'USER=1; PERIODIC=6')
        self.assertEqual(row['Today'], 'syncs=1; failures=0; cancels=0; elapsed=20; PERIODIC=1')
        self.assertTrue(row['Last Success by Source'].startswith('PERIODIC: '))
        self.assertTrue(row['Periodic Sync Times'])
        self.assertEqual(row['Other Fields (as stored)'], '99=42')

    def test_defaults_and_unjoined(self):
        tree(self.root)
        rows = {r['Authority ID']: r for r in run(self.root, 'syncStatusAuthorities')}
        self.assertEqual((rows[0]['Account'], rows[0]['Last Success Source'], rows[0]['Last Failure Source']),
                         ('ann@example.org', 'OTHER', ''))  # no failure time: the public module leaves it blank
        self.assertEqual((rows[57]['Account'], rows[57]['Last Success Source']), ('', 'LOCAL'))

    def test_events(self):
        tree(self.root)
        rows = run(self.root, 'syncEvents')
        self.assertEqual(len(rows), 3)
        failed = [r for r in rows if r['Result'] == 'io-error'][0]
        self.assertEqual((failed['Source'], failed['Account'], failed['Event (as stored)']),
                         ('USER', 'bob@example.com', 'io-error Source=USER Elapsed=2s'))

    def test_statistics(self):
        tree(self.root)
        rows = run(self.root, 'lexisSyncStatistics')
        self.assertEqual([(r['Date (derived, UTC)'], r['Successful Syncs'], r['Failed Syncs']) for r in rows],
                         [('2021-12-16', 55, 5), ('2021-12-15', 9, 0)])

    def test_bad_files_logged(self):
        tree(self.root, status=status_bytes()[:-3], stats=b'\x0a\x7f\x08')
        with mock.patch.object(sync.base, 'logfunc') as log:
            self.assertEqual(run(self.root, 'syncStatusAuthorities'), [])
        self.assertTrue(any('does not parse' in str(c) for c in log.call_args_list))
        with mock.patch.object(sync, 'logfunc') as log:
            self.assertEqual(run(self.root, 'lexisSyncStatistics'), [])
        self.assertTrue(any('does not parse' in str(c) for c in log.call_args_list))

    def test_undecodable_lexis_field_keeps_the_public_row(self):
        tree(self.root, status=msg(1, num(2, 3) + num(3, T0) + msg(14, b'\x0a\x7f')))
        rows = run(self.root, 'syncStatusAuthorities')
        self.assertEqual([(r['Authority ID'], r['Account'], r['Other Fields (as stored)']) for r in rows],
                         [(3, 'bob@example.com', '14=0a7f')])

    def test_mirror_and_copy_read_once(self):
        tree(self.root)
        tree(self.root, 'data_mirror/data_ce/null/0/system/sync')
        tree(self.root, 'extra/data/system/sync')
        self.assertEqual(len(run(self.root, 'syncStatusAuthorities')), 3)
        self.assertEqual(len(run(self.root, 'lexisSyncStatistics')), 2)

    def test_lexis_serves_the_public_keys(self):
        self.assertTrue(sync.base.lexis_applied)
        self.assertEqual(tuple(sync.__artifacts_v2__),
                         ('syncAccountsXml', 'syncStatusAuthorities', 'syncEvents', 'lexisSyncStatistics'))
        for key in sync.__artifacts_v2__:
            self.assertEqual(getattr(sync, key).__wrapped__.__module__, sync.__name__)
        names = [entry['name'] for entry in sync.base.__artifacts_v2__.values()]
        self.assertNotIn(sync.__artifacts_v2__['lexisSyncStatistics']['name'], names[:3])


if __name__ == '__main__':
    unittest.main()
