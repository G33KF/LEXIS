"""lexis_common.protected: a reserved module sealed by LEXIS-Licenze for one licence (fixtures/le_vector, made with a
throwaway key pair by `LexisLicenze test-vector`) runs only with that licence's key and its signature, from the folder
LEXIS writes the licence's modules to, and the key never reaches the log. No sealed module ships in the tree."""
import base64
import os
import pathlib
import shutil
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
# pylint: disable=wrong-import-position
from scripts import plugin_loader
from scripts.lexis_artifacts import lexis_common
# pylint: enable=wrong-import-position

VECTOR = pathlib.Path(__file__).resolve().parent / 'fixtures' / 'le_vector'
KEY = (VECTOR / 'module-key.b64').read_text(encoding='ascii').strip()
PEM = (VECTOR / 'le-public.pem').read_text(encoding='ascii')
BLOB = (VECTOR / 'TEST_LE.lxp').read_bytes()
TEXT = '# LEXIS LE TEST_LE: licence 00000000-0000-4000-8000-000000000001, Prova \u00c0ccentata\nVALUE = 42\n'  # watermark first


class UnsealTest(unittest.TestCase):
    def test_opens_with_key_code_and_signature(self):
        self.assertEqual(lexis_common.unseal(BLOB, 'TEST_LE', base64.b64decode(KEY), PEM), TEXT)

    def test_refuses_other_key_renamed_blob_altered_byte_and_foreign_signature(self):
        key = base64.b64decode(KEY)
        with self.assertRaisesRegex(ValueError, 'another licence'):
            lexis_common.unseal(BLOB, 'TEST_LE', bytes(32), PEM)
        with self.assertRaisesRegex(ValueError, 'altered'):
            lexis_common.unseal(BLOB, 'WCdec_LE', key, PEM)
        altered = bytearray(BLOB)
        altered[40] ^= 1
        with self.assertRaisesRegex(ValueError, 'altered'):
            lexis_common.unseal(bytes(altered), 'TEST_LE', key, PEM)
        from Crypto.PublicKey import ECC  # pylint: disable=import-outside-toplevel
        with self.assertRaisesRegex(ValueError, 'signed'):
            lexis_common.unseal(BLOB, 'TEST_LE', key, ECC.generate(curve='P-256').public_key().export_key(format='PEM'))


class ProtectedTest(unittest.TestCase):
    def setUp(self):
        self.notices = patch.object(plugin_loader, 'NOTICES', [])
        self.notices.start()
        self.folder = patch.object(lexis_common, 'PROTECTED', VECTOR)
        self.folder.start()
        self.licence = patch.dict(lexis_common.LE_ENVIRONMENT, clear=True)
        self.licence.start()
        self.trusted = patch.object(lexis_common, 'LE_PUBLIC_KEY', PEM)
        self.trusted.start()

    def tearDown(self):
        self.trusted.stop()
        self.licence.stop()
        self.folder.stop()
        self.notices.stop()

    def test_loaded_with_licence_and_key_never_logged(self):
        with patch.dict(os.environ, {'LEXIS_LE_KEY': KEY, 'LEXIS_LE_LICENSE': 'id1 (Prova)'}):
            module = lexis_common.protected('TEST_LE')
            self.assertNotIn('LEXIS_LE_KEY', os.environ)  # taken out at first use: no other module or subprocess sees it
            self.assertNotIn('LEXIS_LE_LICENSE', os.environ)
            self.assertEqual(lexis_common.protected('TEST_LE').VALUE, 42)  # a second module asking still gets it
        self.assertEqual(module.VALUE, 42)
        self.assertIn('unlocked by licence id1 (Prova)', '\n'.join(plugin_loader.NOTICES))
        self.assertNotIn(KEY, '\n'.join(plugin_loader.NOTICES))

    def test_none_without_licence_or_with_bad_key_or_missing_file(self):
        with patch.dict(os.environ, {}):
            os.environ.pop('LEXIS_LE_KEY', None)
            lexis_common.LE_ENVIRONMENT.clear()
            self.assertIsNone(lexis_common.protected('TEST_LE'))
        with patch.dict(os.environ, {'LEXIS_LE_KEY': 'not base64!'}):
            lexis_common.LE_ENVIRONMENT.clear()
            self.assertIsNone(lexis_common.protected('TEST_LE'))
        with patch.dict(os.environ, {'LEXIS_LE_KEY': KEY}):
            lexis_common.LE_ENVIRONMENT.clear()
            self.assertIsNone(lexis_common.protected('MISSING_LE'))
        self.assertEqual(len(plugin_loader.NOTICES), 3)
        self.assertNotIn(KEY, '\n'.join(plugin_loader.NOTICES))

    def test_modules_come_from_the_folder_lexis_writes_for_the_licence(self):
        with tempfile.TemporaryDirectory() as folder, patch.object(lexis_common, 'PROTECTED', pathlib.Path(folder) / 'none'):
            shutil.copy(VECTOR / 'TEST_LE.lxp', folder)
            with patch.dict(os.environ, {'LEXIS_LE_KEY': KEY, 'LEXIS_LE_DIR': folder}):
                self.assertEqual(lexis_common.protected('TEST_LE').VALUE, 42)
                self.assertNotIn('LEXIS_LE_DIR', os.environ)
                self.assertIsNone(lexis_common.protected('OTHER_LE'))
        self.assertIn('does not carry it', '\n'.join(plugin_loader.NOTICES))

    def test_no_trusted_key_in_the_engine_opens_nothing(self):
        with patch.dict(os.environ, {'LEXIS_LE_KEY': KEY}), patch.object(lexis_common, 'LE_PUBLIC_KEY', None):
            self.assertIsNone(lexis_common.protected('TEST_LE'))
        self.assertIn('carries no licence key', '\n'.join(plugin_loader.NOTICES))


class NothingSealedShipsTest(unittest.TestCase):
    def test_no_sealed_module_in_the_tree(self):
        """The reserved modules are not published: they travel only inside each licence (LexisLicenze issue)."""
        root = pathlib.Path(__file__).resolve().parents[4]
        found = [p for d in ('ALEAPP/scripts', 'ILEAPP/scripts', 'src') for p in (root / d).rglob('*.lxp')]
        self.assertEqual(found, [])


if __name__ == '__main__':
    unittest.main()
