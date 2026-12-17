"""The examiner-supplied keychain is read (upstream merged this; the LEXIS fallback was retired and these tests now
guard the public reader through LEXIS_Keychain), and LEXIS_Keychain's Keychain Record Metadata adds Label, Description
and Data after the public columns. Plists written here with real keychain attribute names and invented values."""
import pathlib
import plistlib
import sys
import tempfile
import unittest
from unittest import mock

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[2]))
from scripts import ios_keychain  # pylint: disable=wrong-import-position
from scripts.artifacts import keychain as public  # pylint: disable=wrong-import-position
from scripts.lexis_artifacts.LEXIS_Keychain import base as lexis  # pylint: disable=wrong-import-position

DATA_FOLDER = tempfile.mkdtemp()


class Context:
    @staticmethod
    def get_seeker():
        return object()

    @staticmethod
    def get_source_file_path(_name):
        return None

    @staticmethod
    def get_data_folder():
        return DATA_FOLDER


def supplied(content, name='supplied_keychain.plist'):
    path = pathlib.Path(tempfile.mkdtemp()) / name
    path.write_bytes(plistlib.dumps(content))
    return str(path)


class TestSuppliedKeychain(unittest.TestCase):
    def setUp(self):
        for module in (lexis, public):
            module._keychain_cache.clear()  # pylint: disable=protected-access
            module._supplied_keychain_cache.clear()  # pylint: disable=protected-access

    def supply(self, path):
        return mock.patch.object(ios_keychain.Context, 'get_keychain_path', return_value=path)

    def test_a_decrypted_dump_gives_its_records(self):
        path = supplied({'genp': [{'agrp': 'com.example.app', 'acct': 'a', 'v_Data': b'secret'}],
                         'inet': [{'agrp': 'com.apple.cfnetwork', 'srvr': 'example.org'}]})
        with self.supply(path):
            inet, genp, keys, source = lexis.parse_keychain(Context())
        self.assertEqual((len(inet), len(genp), len(keys), source), (1, 1, 0, 'supplied_keychain.plist'))
        self.assertEqual(genp[0]['agrp'], 'com.example.app')

    def test_an_encrypted_ufed_dump_goes_to_the_keychain_entries_parser(self):
        path = supplied({'keychainEntries': [], 'classKeyIdxToUnwrappedMetadataClassKey': {}})
        with self.supply(path), \
                mock.patch.object(lexis, '_parse_teamred_keychain', return_value=([], [{'agrp': 'x'}], [])) as parse:
            _, genp, _, source = lexis.parse_keychain(Context())
        parse.assert_called_once()
        self.assertEqual((genp, source), ([{'agrp': 'x'}], 'supplied_keychain.plist'))

    def test_a_dump_without_access_groups_is_not_read(self):
        path = supplied({'genp': [{'acct': 'x'}]}, name='keychain-backup.plist')  # as an encrypted iTunes keychain
        with self.supply(path):
            self.assertEqual(lexis.parse_keychain(Context()), ([], [], [], ''))

    def test_nothing_supplied_gives_nothing(self):
        with self.supply(None):
            self.assertEqual(lexis.parse_keychain(Context()), ([], [], [], ''))

    def test_record_metadata_adds_label_description_and_data_after_the_public_columns(self):
        path = supplied({'genp': [{'agrp': 'com.example.app', 'svce': 's', 'acct': 'a', 'labl': 'L', 'desc': 'D',
                                   'v_Data': b'secret'}],
                         'inet': [{'agrp': 'com.apple.cfnetwork', 'srvr': 'example.org', 'v_Data': b'\x00\x01'}]})
        with self.supply(path):
            headers, rows, _ = lexis.keychain_generic.__wrapped__(Context())
            self.assertTrue(lexis.lexis_applied)
            public._keychain_cache.clear()  # pylint: disable=protected-access
            pub_headers, pub_rows, _ = public.keychain_generic.__wrapped__(Context())
        self.assertEqual(headers, (*pub_headers, 'Label', 'Description', 'Data'))
        self.assertEqual([r[:len(pub_headers)] for r in rows], pub_rows)
        self.assertEqual([r[len(pub_headers):] for r in rows], [('L', 'D', 'secret'), ('', '', 'AAE=')])


if __name__ == '__main__':
    unittest.main()
