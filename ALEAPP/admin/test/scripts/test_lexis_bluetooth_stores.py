"""LEXIS_BluetoothStores: bt_config.bak compared with bt_config.conf (identical, differs, absent), a second root not
doubled, the file time found under the forms the seeker records. The image holds plain text bt_config files; every
value here is invented. The GATT cache attributes are tested in test_lexis_bluetooth_gatt.py."""
import datetime
import inspect
import pathlib
import shutil
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_BluetoothStores as bt  # pylint: disable=wrong-import-position

SECONDS = 1_700_000_000
FILE_TIME = 1_600_000_000
CREATED = '-'.join(('2026', '01', '02')) + ' ' + ':'.join(('03', '04', '05'))


def ini(sections):
    return ''.join(f'[{name}]\n' + ''.join(f'{k} = {v}\n' for k, v in keys.items()) + '\n'
                   for name, keys in sections.items())


DEVICE_A = {'Name': 'Watch', 'Timestamp': str(SECONDS), 'LinkKey': 'ab' * 16}
BACKUP = {'Info': {'FileSource': 'Empty', 'TimeCreated': CREATED}, 'Metrics': {'Salt256Bit': 'cd' * 32},
          'Adapter': {'Name': 'Phone', 'Address': 'aa:bb:cc:00:11:22'},
          'aa:bb:cc:00:00:01': DEVICE_A,
          'aa:bb:cc:00:00:02': {'Name': 'Buds', 'LinkKey': 'ef' * 16, 'Odd': '1'},
          'aa:bb:cc:00:00:03': {'Name': 'Gone'}, 'Unknown Section': {'NewKey': 'x'}}
CURRENT = {'Info': BACKUP['Info'], 'Metrics': BACKUP['Metrics'], 'Adapter': BACKUP['Adapter'],
           'aa:bb:cc:00:00:01': DEVICE_A, 'aa:bb:cc:00:00:02': {'Name': 'Buds 2', 'LinkKey': 'ef' * 16},
           'Unknown Section': {'NewKey': 'x'}}


class Info:
    def __init__(self, when):
        self.modification_date = when


class Staged:
    """A staged file's record: times.modified and no modification_date."""
    def __init__(self, when):
        self.times = type('Times', (), {'modified': when})()
        self.modification_date = None


class Seeker:
    def __init__(self, root, windows=False):
        # windows: the seeker recorded the path with backslashes and times.modified, as a Windows run does
        self.file_infos = {(str(p).replace('/', '\\') if windows else str(p)):
                           (Staged(FILE_TIME) if windows else Info(FILE_TIME))
                           for p in root.rglob('*') if p.is_file()}


class Context:
    def __init__(self, root, windows=False):
        self.root, self.windows = root, windows

    def get_files_found(self):
        return sorted(str(p).replace('\\', '/') if self.windows else str(p)
                      for p in self.root.rglob('*') if p.is_file())

    def get_seeker(self):
        return Seeker(self.root, self.windows)

    @staticmethod
    def get_relative_path(path):
        return path


def run(root, key, windows=False):
    headers, rows, _ = getattr(bt, key).__wrapped__(Context(root, windows))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    return [dict(zip(names, r)) for r in rows]


class TestBluetoothStores(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)

    def layout(self, root):
        (root / 'data/misc/bluedroid').mkdir(parents=True)
        (root / 'data/misc/bluedroid/bt_config.bak').write_text(ini(BACKUP), encoding='utf-8')
        (root / 'data/misc/bluedroid/bt_config.conf').write_text(ini(CURRENT), encoding='utf-8')

    def test_backup_compared(self):
        self.layout(self.root)
        rows = {r['Section']: r for r in run(self.root, 'lexisBluetoothConfigBackup')}
        self.assertNotIn('Metrics', rows)
        self.assertEqual(len(rows), 6)
        first = rows['AA:BB:CC:00:00:01']
        self.assertEqual((first['Compared with bt_config.conf'], first['Name'], first['Link Key']),
                         ('identical', 'Watch', 'ab' * 16))
        self.assertEqual(first['Timestamp'], datetime.datetime.fromtimestamp(SECONDS, datetime.timezone.utc))
        self.assertEqual(first['bt_config.bak File Time (seeker)'],
                         datetime.datetime.fromtimestamp(FILE_TIME, datetime.timezone.utc))
        self.assertEqual((rows['AA:BB:CC:00:00:02']['Compared with bt_config.conf'],
                          rows['AA:BB:CC:00:00:02']['Keys That Differ']), ('differs', 'Name, Odd'))
        self.assertEqual(rows['AA:BB:CC:00:00:03']['Compared with bt_config.conf'], 'absent from bt_config.conf')
        self.assertEqual(rows['Unknown Section']['Compared with bt_config.conf'], 'identical')
        self.assertEqual((rows['Info']['TimeCreated (local time, as stored)'], rows['Info']['FileSource (as stored)']),
                         (CREATED, 'Empty'))

    def test_file_time_under_the_windows_key_and_times_modified(self):
        self.layout(self.root)
        row = run(self.root, 'lexisBluetoothConfigBackup', windows=True)[0]
        self.assertEqual((row['bt_config.bak File Time (seeker)'], row['bt_config.conf File Time (seeker)']),
                         (datetime.datetime.fromtimestamp(FILE_TIME, datetime.timezone.utc),) * 2)

    def test_second_root_not_doubled(self):
        self.layout(self.root / 'one')
        self.layout(self.root / 'two')
        self.assertEqual(len(run(self.root, 'lexisBluetoothConfigBackup')), 6)

    def test_no_current_file(self):
        self.layout(self.root)
        (self.root / 'data/misc/bluedroid/bt_config.conf').unlink()
        rows = run(self.root, 'lexisBluetoothConfigBackup')
        self.assertEqual({r['Compared with bt_config.conf'] for r in rows}, {'no bt_config.conf in the folder'})

    def test_wrapper_finds_the_entry_and_file(self):
        func = bt.lexisBluetoothConfigBackup.__wrapped__
        self.assertEqual(func.__globals__['__artifacts_v2__']['lexisBluetoothConfigBackup']['name'],
                         'Bluetooth Config Backup - Devices')
        self.assertEqual(inspect.getfile(func), bt.__file__)
        self.assertNotIn('lexisBluetoothGattCache', bt.__artifacts_v2__)


if __name__ == '__main__':
    unittest.main()
