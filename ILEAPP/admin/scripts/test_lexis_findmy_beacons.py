"""LEXIS Find My: the beacon naming records and the safe locations, read with findMySearchpartyd's reader (patched by
patches/findMySearchpartyd.diff) and a BeaconStore key from the keychain the Keychain artifacts read. Records and
keychain items are invented, in the layout findMySearchpartyd's notes describe."""
import os
import pathlib
import plistlib
import sys
import tempfile
import unittest
from unittest import mock

from Crypto.Cipher import AES

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[2]))
# pylint: disable=wrong-import-position
from scripts.lexis_artifacts import LEXIS_FindMySearchpartyd as searchpartyd

KEY = bytes(range(32))
BEACON_STORE = {'agrp': 'com.apple.icloud.searchpartyd', 'svce': 'BeaconStore', 'acct': b'BeaconStoreKey\x00'}


class Context:
    def __init__(self, files):
        self.files = [str(f) for f in files]

    def get_files_found(self):
        return self.files

    @staticmethod
    def get_relative_path(path):
        return path


def record(folder, name, content):
    folder.mkdir(parents=True, exist_ok=True)
    nonce = os.urandom(16)
    ciphertext, tag = AES.new(KEY, AES.MODE_GCM, nonce=nonce).encrypt_and_digest(plistlib.dumps(content))
    path = folder / f'{name}.record'
    path.write_bytes(plistlib.dumps([nonce, tag, ciphertext], fmt=plistlib.FMT_BINARY))  # pylint: disable=no-member
    return path


class TestFindMy(unittest.TestCase):
    def setUp(self):
        self.store = pathlib.Path(tempfile.mkdtemp()) / 'mobile' / 'Library' / 'com.apple.icloud.searchpartyd'
        base = searchpartyd.base
        for patch in (mock.patch.object(base, 'active_keychain_path', return_value=None),
                      mock.patch.dict(base._key_cache, clear=True)):  # pylint: disable=protected-access
            patch.start()
            self.addCleanup(patch.stop)

    def keychain(self, entry):
        return mock.patch.object(searchpartyd.base._lexis_keychain_module, 'parse_keychain',  # pylint: disable=protected-access
                                 return_value=([], [entry], [], 'keychain-backup.plist'))

    def test_every_naming_record_with_the_gena_key_of_the_lexis_keychain(self):
        named = record(self.store / 'BeaconNamingRecord', 'N1', {'identifier': 'N1', 'name': 'Keys', 'emoji': 'K',
                                                                 'roleId': 3, 'associatedBeacon': 'b1'})
        orphan = record(self.store / 'BeaconNamingRecord', 'N2', {'identifier': 'N2', 'name': 'Old'})
        owned = record(self.store / 'OwnedBeacons', 'B1', {'identifier': 'B1'})
        with self.keychain(dict(BEACON_STORE, v_Data=b'', gena=KEY)):  # the key held in gena, not v_Data
            _, rows, source = searchpartyd.findMyBeaconNames.__wrapped__(Context([named, orphan, owned]))
        self.assertEqual(rows, [('Keys', 'K', 3, 'b1', 'OwnedBeacons', 'N1', str(named)),
                                ('Old', '', '', '', '', 'N2', str(orphan))])
        self.assertEqual(source, f'{named}\n{orphan}')
        self.assertEqual(searchpartyd.base._lexis_keychain['entries'], [])  # pylint: disable=protected-access
        self.assertTrue(os.path.isfile(named))

    def test_no_keychain_no_rows(self):
        named = record(self.store / 'BeaconNamingRecord', 'N1', {'name': 'Keys'})
        with mock.patch.object(searchpartyd.base._lexis_keychain_module, 'parse_keychain',  # pylint: disable=protected-access
                               return_value=([], [], [], '')):
            _, rows, _ = searchpartyd.findMyBeaconNames.__wrapped__(Context([named]))
        self.assertEqual(rows, [])

    def test_safe_locations_read_with_the_same_reader(self):
        place = record(self.store / 'SafeLocations', 'S1', {'name': 'Home', 'latitude': 1.5, 'longitude': 2.5,
                                                            'associatedBeacons': ['b1', 'b2'], 'identifier': 'S1'})
        with self.keychain(dict(BEACON_STORE, v_Data=KEY)):
            _, rows, _ = searchpartyd.findMySafeLocations.__wrapped__(Context([place]))  # pylint: disable=no-member
        # the public columns, then LEXIS's Reference Frame and Source File
        self.assertEqual((rows[0][:3], rows[0][7:]), (('Home', 1.5, 2.5), ('b1, b2', 'S1', '', str(place))))


if __name__ == '__main__':
    unittest.main()
