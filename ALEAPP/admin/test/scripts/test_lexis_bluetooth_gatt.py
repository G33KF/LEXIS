"""LEXIS_bluetoothGatt: the public Bluetooth GATT Databases with patches/bluetoothGatt.diff, which adds Bluetooth GATT
Cache - Attributes (lexisBluetoothGattCache): GATT records decoded from bytes built by a small encoder, a gatt_hash file
and its gatt_cache link read as one database, truncated and unknown-version files, the public artifact unchanged. The
image holds one version 6 GATT cache; every value here is invented."""
import datetime
import inspect
import pathlib
import shutil
import struct
import sys
import tempfile
import unittest
import uuid

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_bluetoothGatt as bt  # pylint: disable=wrong-import-position

FILE_TIME = 1_600_000_000
HASH = '0123456789abcdef0123456789abcdef'


def u16(value):
    return uuid.UUID(int=value << 96 | 0x1000_8000_0080_5F9B_34FB).bytes


def record(handle, kind, body):
    """One 38-byte StoredAttribute: uint16 handle, 16-byte type, 20-byte union (zero padded)."""
    return struct.pack('<H', handle) + kind + body.ljust(20, b'\0')


def service(handle, declared, end):
    return record(handle, u16(0x2800), declared + struct.pack('<H', end))


def characteristic(handle, props, value_handle, declared):
    return record(handle, u16(0x2803), bytes([props, 0x4E]) + struct.pack('<H', value_handle) + declared)


def gatt(records, version=6, count=None):
    return struct.pack('<HH', version, len(records) if count is None else count) + b''.join(records)


VENDOR_ID = uuid.UUID(int=0x1234_5678_1234_5678_9ABC_DEF0_1234_5678)
VENDOR = VENDOR_ID.bytes
CACHE = gatt([service(1, u16(0x1800), 5), characteristic(2, 0x12, 3, u16(0x2A00)),
              record(4, u16(0x2902), b'\1\0'), record(5, u16(0x2900), struct.pack('<H', 3)),
              service(6, VENDOR, 9), characteristic(7, 0x02, 8, u16(0x2BFF)),
              record(9, u16(0x2802), struct.pack('<HH', 6, 9) + VENDOR)])


class Info:
    def __init__(self, when):
        self.modification_date = when


class Seeker:
    def __init__(self, root):
        self.file_infos = {str(p): Info(FILE_TIME) for p in root.rglob('*') if p.is_file()}


class Context:
    def __init__(self, root):
        self.root = root

    def get_files_found(self):
        return sorted(str(p) for p in self.root.rglob('*') if p.is_file())

    def get_seeker(self):
        return Seeker(self.root)

    @staticmethod
    def get_relative_path(path):
        return path


def run(root, key='lexisBluetoothGattCache'):
    headers, rows, _ = getattr(bt, key).__wrapped__(Context(root))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    return [dict(zip(names, r)) for r in rows]


class TestBluetoothGattAttributes(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)

    def layout(self, root, cache=CACHE, name='gatt_cache_aabbcc000001'):
        (root / 'data/misc/bluetooth').mkdir(parents=True, exist_ok=True)
        (root / 'data/misc/bluetooth' / name).write_bytes(cache)

    def test_gatt_records(self):
        self.layout(self.root)
        rows = run(self.root)
        self.assertEqual(len(rows), 7)
        self.assertEqual({r['Remote Device Addresses (from file names)'] for r in rows}, {'AA:BB:CC:00:00:01'})
        by_handle = {r['Handle']: r for r in rows}
        first = by_handle[1]
        self.assertEqual((first['Attribute Type'], first['UUID'], first['UUID Name (AOSP constant)'],
                          first['End Handle / Value Handle']),
                         ('primary service', '0x1800', 'UUID_SERVCLASS_GAP_SERVER', 5))
        self.assertEqual((by_handle[2]['UUID'], by_handle[2]['End Handle / Value Handle'],
                          by_handle[2]['Properties (as stored)']), ('0x2A00', 3, '18 (READ, NOTIFY)'))
        self.assertEqual((by_handle[4]['Attribute Type'], by_handle[4]['UUID'], by_handle[4]['Properties (as stored)']),
                         ('descriptor', '0x2902', ''))
        self.assertEqual(by_handle[5]['Properties (as stored)'], '3')
        self.assertEqual(by_handle[6]['UUID'], str(VENDOR_ID))
        self.assertEqual((by_handle[7]['UUID'], by_handle[7]['UUID Name (AOSP constant)']), ('0x2BFF', ''))
        self.assertEqual((by_handle[9]['Attribute Type'], by_handle[9]['End Handle / Value Handle']),
                         ('included service', '6-9'))
        self.assertEqual(by_handle[1]['File Modified'],
                         datetime.datetime.fromtimestamp(FILE_TIME, datetime.timezone.utc))

    def test_hash_file_and_its_address_link_are_one_database(self):
        self.layout(self.root)
        self.layout(self.root, name=f'gatt_hash_{HASH}')
        self.layout(self.root, name='gatt_cache_aabbcc000001.bak')   # not the exact name: not read, as upstream
        rows = run(self.root)
        self.assertEqual(len(rows), 7)
        self.assertEqual({(r['Remote Device Addresses (from file names)'], r['Database Hash (from file name)'])
                          for r in rows}, {('AA:BB:CC:00:00:01', HASH)})
        self.assertEqual(len(rows[0]['Source File'].split('\n')), 2)
        self.assertEqual(len(run(self.root, 'bluetoothGatt')), 1)          # the public artifact: one row

    def test_truncated_and_unknown_version(self):
        self.layout(self.root, cache=CACHE[:-5])
        self.layout(self.root, cache=gatt([b'\0' * 38], version=7), name='gatt_cache_aabbcc000009')
        rows = run(self.root)
        self.assertEqual(sorted((r['Remote Device Addresses (from file names)'], r['Attribute Type']) for r in rows),
                         [('AA:BB:CC:00:00:01', 'not decoded: count 7 needs 270 bytes, the file has 265'),
                          ('AA:BB:CC:00:00:09', 'not decoded: version 7')])
        self.assertEqual(bt.decode_attributes(gatt([], count=0)), [])

    def test_second_root_is_its_own_database_as_upstream(self):
        self.layout(self.root / 'one')
        self.layout(self.root / 'two')
        self.assertEqual(len(run(self.root)), 14)
        self.assertEqual(len(run(self.root, 'bluetoothGatt')), 2)

    def test_extension_publishes_both_artifacts(self):
        self.assertEqual(set(bt.__artifacts_v2__), {'bluetoothGatt', 'lexisBluetoothGattCache'})
        self.assertEqual(bt.__artifacts_v2__['lexisBluetoothGattCache']['name'], 'Bluetooth GATT Cache - Attributes')
        self.assertEqual(bt.__artifacts_v2__['bluetoothGatt']['author'], '@G33KF, Claude')
        func = bt.lexisBluetoothGattCache.__wrapped__
        self.assertTrue(func.__module__.endswith('LEXIS_bluetoothGatt'))     # the report names the LEXIS module
        self.assertTrue(inspect.getfile(func).endswith('bluetoothGatt.py'))


if __name__ == '__main__':
    unittest.main()
