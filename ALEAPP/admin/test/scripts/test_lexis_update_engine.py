"""LEXIS_UpdateEngine: the public updateEngine with the LEXIS patch, under the public keys: preferences (one file per
key, unknown keys kept), log lines (format, odd line kept whole), log files (name time, exit code) and the LEXIS column
File Time minus Last Line Time. Invented values."""
import datetime
import fnmatch
import pathlib
import shutil
import sys
import tempfile
import types
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_UpdateEngine as ue  # pylint: disable=wrong-import-position

UTC = datetime.timezone.utc
NAME_TIME = f'{2026}{11:02d}{15:02d}-{7:02d}{30:02d}{0:02d}'
LOG_NAME = 'update_engine.' + NAME_TIME
LINES = ['[1115/073000.000001] [INFO:main.cc(55)] A/B Update Engine starting',
         '[1115/073000.000002] Binder line from a library',
         'a line in no known format',
         '',
         '[1115/073001.000003] [ERROR:x.cc(9)] something failed',
         '[1115/073005.500000] [INFO:main.cc(72)] A/B Update Engine terminating with exit code 3']
FILE_TIME = datetime.datetime(2026, 11, 15, 12, 30, 5, tzinfo=UTC)


def tree(root):
    prefs = root / 'data/misc/update_engine/prefs'
    prefs.mkdir(parents=True)
    (prefs / 'boot-id').write_text('b00t-id-for-the-test', encoding='utf-8')
    (prefs / 'previous-version').write_text('12345', encoding='utf-8')
    (prefs / 'previous-slot').write_text('1', encoding='utf-8')
    (prefs / 'some-new-key').write_text('value', encoding='utf-8')
    logs = root / 'data/misc/update_engine_log'
    logs.mkdir(parents=True)
    (logs / LOG_NAME).write_text('\n'.join(LINES) + '\n', encoding='utf-8')


class Seeker:
    def __init__(self, infos):
        self.file_infos = infos


class Context:
    def __init__(self, root, key, times=True):
        patterns = ue.__artifacts_v2__[key]['paths']
        self.found = sorted(str(p) for p in root.rglob('*') if p.is_file() and any(
            fnmatch.fnmatchcase('root/' + p.relative_to(root).as_posix(), pat) for pat in patterns))
        self.infos = {p: types.SimpleNamespace(modification_date=int(FILE_TIME.timestamp())) for p in self.found}
        self.times = times

    def get_files_found(self):
        return self.found

    def get_seeker(self):
        return Seeker(self.infos) if self.times else object()

    @staticmethod
    def get_relative_path(path):
        return path


def run(root, key, times=True):
    headers, rows, source = getattr(ue, key).__wrapped__(Context(root, key, times))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    for row in rows:
        assert len(row) == len(names)
    return [dict(zip(names, r)) for r in rows], source


class TestUpdateEngine(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)
        tree(self.root)

    def test_prefs_unknown_key_kept(self):
        rows, source = run(self.root, 'updateEnginePrefs')
        by_key = {r['Key']: r for r in rows}
        self.assertEqual(sorted(by_key), ['boot-id', 'previous-slot', 'previous-version', 'some-new-key'])
        self.assertEqual(by_key['previous-version']['Value'], '12345')
        self.assertTrue(by_key['previous-version']['AOSP Meaning (update_engine)'].startswith('kPrefsPreviousVersion'))
        self.assertEqual(by_key['some-new-key']['AOSP Meaning (update_engine)'], '')
        self.assertEqual(by_key['boot-id']['File Modified'], FILE_TIME)
        self.assertEqual(len(source.split('\n')), 4)

    def test_prefs_pattern_takes_the_folder_only(self):
        found = Context(self.root, 'updateEnginePrefs').found
        self.assertEqual(len(found), 4)
        self.assertTrue(all(pathlib.Path(p).parent.name == 'prefs' for p in found))

    def test_prefs_sub_keys_keep_their_folder(self):
        for sub in ('one', 'two'):
            (self.root / 'data/misc/update_engine/prefs' / sub).mkdir()
            (self.root / 'data/misc/update_engine/prefs' / sub / 'boot-id').write_text('same', encoding='utf-8')
        rows, _ = run(self.root, 'updateEnginePrefs')
        by_key = {r['Key']: r for r in rows}
        self.assertEqual(len(rows), 6)
        self.assertIn('one/boot-id', by_key)
        self.assertIn('two/boot-id', by_key)
        self.assertEqual(by_key['one/boot-id']['AOSP Meaning (update_engine)'], '')

    def test_log_lines(self):
        rows, _ = run(self.root, 'updateEngineLog')
        self.assertEqual(len(rows), len([line for line in LINES if line.strip()]))
        self.assertEqual((rows[0]['Line Time (as stored, zone not proven)'], rows[0]['Level'], rows[0]['Source'],
                          rows[0]['Message'], rows[0]['Log File']),
                         ('1115/073000.000001', 'INFO', 'main.cc(55)', 'A/B Update Engine starting', LOG_NAME))
        self.assertEqual((rows[1]['Level'], rows[1]['Message']), ('', 'Binder line from a library'))
        self.assertEqual((rows[2]['Line Time (as stored, zone not proven)'], rows[2]['Message']), ('', LINES[2]))
        self.assertEqual(rows[3]['Level'], 'ERROR')

    def test_log_files(self):
        rows, _ = run(self.root, 'updateEngineLogFiles')
        self.assertEqual(len(rows), 1)
        row = rows[0]
        self.assertEqual((row['Log File Name Time (as stored, zone not proven)'],
                          row['First Line Time (as stored, zone not proven)'],
                          row['Last Line Time (as stored, zone not proven)'], row['Lines'],
                          row['Exit Code (as stored)'],
                          row['Error Lines'], row['File Time minus Last Line Time']),
                         (NAME_TIME, '1115/073000.000001', '1115/073005.500000', 5, '3', 1, '+5:00:00'))
        self.assertEqual(row['File Modified'], FILE_TIME)

    def test_no_file_times(self):
        rows, _ = run(self.root, 'updateEngineLogFiles', times=False)
        self.assertEqual((rows[0]['File Modified'], rows[0]['File Time minus Last Line Time']), ('', ''))

    def test_second_root_not_doubled(self):
        shutil.copytree(self.root / 'data', self.root / 'mirror/data')
        self.assertEqual(len(run(self.root, 'updateEnginePrefs')[0]), 4)
        self.assertEqual(len(run(self.root, 'updateEngineLog')[0]), 5)

    def test_undecodable_bytes(self):
        (self.root / 'data/misc/update_engine/prefs/boot-id').write_bytes(b'\xff\xfe')
        rows, _ = run(self.root, 'updateEnginePrefs')
        self.assertEqual(({r['Key']: r for r in rows}['boot-id']['Value'],
                          {r['Key']: r for r in rows}['boot-id']['Encoding']), ('fffe', 'Hex'))

    def test_lexis_serves_the_public_keys(self):
        self.assertTrue(ue.base.lexis_applied)
        self.assertEqual(tuple(ue.__artifacts_v2__), ('updateEnginePrefs', 'updateEngineLog', 'updateEngineLogFiles'))
        for key in ue.__artifacts_v2__:
            self.assertEqual(getattr(ue, key).__wrapped__.__module__, ue.__name__)


if __name__ == '__main__':
    unittest.main()
