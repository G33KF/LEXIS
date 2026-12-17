"""Exercise the Secret Calculator Photo Vault reader: inventory, key material, deterministic unlock.

A default parse must do NO brute force. Unlock is deterministic: it decrypts only with a known
PIN supplied in LEXIS_VAULT_PIN and never searches; the PIN search lives in lexis_vault_recover.py
(see test_lexis_vault_recover.py).
"""
import base64
import contextlib
import hashlib
import importlib.util
import os
import pathlib
import sys
import tempfile
import unittest
from unittest.mock import patch
import xml.etree.ElementTree as ET
from Crypto.Cipher import AES
from Crypto.Protocol.KDF import PBKDF2
from Crypto.Hash import SHA256
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_SecretCalculatorPhotoVault as parser
from scripts.lexis_artifacts import lexis_vault_common as helper

_HERE = pathlib.Path(parser.__file__).parent / 'lexis_photovault_cipher.py'
CIPHER = None
if _HERE.exists():  # the reserved module, LE only: loaded from its source when this tree has it
    _spec = importlib.util.spec_from_file_location('lexis_photovault_cipher', _HERE)
    CIPHER = importlib.util.module_from_spec(_spec)
    _spec.loader.exec_module(CIPHER)
NO_CIPHER = 'the reserved decryption module is not in this tree (public copy)'
# pylint: disable=no-member  # the public artifacts are set at import time (lexis_common.extend)

JPEG = bytes.fromhex('ffd8ffe000104a46494600010100000100010000') + bytes(range(40))
MASTER = bytes(range(32))
SALT = b'salt-16-bytes!!!'
WRAP_IV = b'wrapiv-12byt'   # 12 bytes
FILE_IV = b'fileiv-12byt'   # 12 bytes

# PIN is the only variable the deterministic unlock reads; the legacy search vars are cleared too so a
# stray one in the real environment cannot affect a test.
_ENV_KEYS = ('LEXIS_VAULT_PIN', 'LEXIS_VAULT_UNLOCK', 'LEXIS_VAULT_DICT', 'LEXIS_VAULT_BRUTE')


@contextlib.contextmanager
def env(**values):
    """Run with a clean LEXIS_VAULT_* environment set to exactly `values`."""
    saved = {k: os.environ.get(k) for k in _ENV_KEYS}
    for key in _ENV_KEYS:
        os.environ.pop(key, None)
    os.environ.update({k: v for k, v in values.items() if v is not None})
    try:
        yield
    finally:
        for key in _ENV_KEYS:
            os.environ.pop(key, None)
            if saved[key] is not None:
                os.environ[key] = saved[key]


class _Params:
    def __init__(self, root):
        self.output_folder_base = root


class Context:
    def __init__(self, root, files):
        self.root, self.files = str(root), files

    def get_files_found(self):
        return self.files

    def get_relative_path(self, path):
        return str(pathlib.Path(path).relative_to(self.root)).replace('\\', '/')

    def get_output_params(self):
        return _Params(self.root)

    @staticmethod
    def get_seeker():
        return None     # the public inventory reads file times from the seeker when it has them


def write_prefs(root, pin, corrupt_hash=False):
    wrap_key = PBKDF2(pin.encode('utf-8'), SALT, 32, count=4096, hmac_hash_module=SHA256)
    ct, tag = AES.new(wrap_key, AES.MODE_GCM, WRAP_IV).encrypt_and_digest(MASTER)
    wrapped = b'\x00\x00' + WRAP_IV + ct + tag          # 2 + 12 + 32 + 16 = 62
    hashed = hashlib.sha256(MASTER).digest()
    if corrupt_hash:
        hashed = bytes(b ^ 0xFF for b in hashed)
    xml_path = root / 'data/data/com.photovault.secret.calculator/shared_prefs/AppPreferences.xml'
    xml_path.parent.mkdir(parents=True, exist_ok=True)
    node = ET.Element('map')
    ET.SubElement(node, 'string', name='pbkdf2_salt').text = base64.b64encode(SALT).decode()
    ET.SubElement(node, 'string', name='symmetric_encrypted_files_encryption_key').text = \
        base64.b64encode(wrapped).decode()
    ET.SubElement(node, 'string', name='hashed_files_encryption_key').text = base64.b64encode(hashed).decode()
    ET.ElementTree(node).write(xml_path, encoding='utf-8')
    return xml_path


def write_media(root, name, plaintext, key=MASTER):
    """Write a file in Conceal layout: 2-byte header, 12-byte IV, ciphertext, 16-byte GCM tag."""
    ct, tag = AES.new(key, AES.MODE_GCM, FILE_IV).encrypt_and_digest(plaintext)
    path = root / 'data/data/com.photovault.secret.calculator/files/calculator_encrypted_DoNotDelete' / name
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(b'\x00\x00' + FILE_IV + ct + tag)
    return path


class TestInventory(unittest.TestCase):
    def test_lists_encrypted_files_locked_without_any_brute(self):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            write_prefs(root, '0003')
            good = write_media(root, 'guid-1', JPEG)
            # the public inventory (patches/secretCalculatorPhotoVault.diff) reads the vault folder only; it must not
            # derive keys and must not check anything into media/
            with patch.object(parser, '_unwrap_master_key', side_effect=AssertionError('brute at parse')), \
                 patch.object(helper, 'check_in_embedded_media', side_effect=AssertionError('check-in at parse')):
                headers, rows, source = parser.secretcalcphotovault.__wrapped__(Context(root, [str(good)]))
            names = [h[0] if isinstance(h, tuple) else h for h in headers]
            # the public columns first, then the vault columns the LEXIS reader fills in (VaultOverlay)
            self.assertEqual(names[:6], ['File Modified Time', 'File Modified (no zone, as stored)', 'Android User',
                                         'File Name', 'Stored Size', 'Stored File'])
            self.assertEqual(names[6:], ['Media', 'Encrypted Source', 'Decryption Status', 'Detected Type',
                                         'Decrypted File'])
            self.assertEqual(len(rows), 1)
            row = dict(zip(names, rows[0]))
            enc = 'data/data/com.photovault.secret.calculator/files/calculator_encrypted_DoNotDelete/guid-1'
            self.assertEqual((row['Media'], row['File Name'], row['Encrypted Source'], row['Stored Size'],
                              row['Decryption Status']), ('', 'guid-1', enc, os.path.getsize(good), helper.ST_LOCKED))
            self.assertTrue(source)


class TestKey(unittest.TestCase):
    def test_reports_material_without_recovering_pin(self):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            xml_path = write_prefs(root, '0002')
            with patch.object(parser, '_unwrap_master_key', side_effect=AssertionError('brute at parse')):
                headers, rows, _ = parser.secretcalcphotovault_key.__wrapped__(Context(root, [str(xml_path)]))
            self.assertEqual(len(headers), 5)
            self.assertEqual(rows[0][0], 'Unlock in LEXIS: Vault on the inventory (LE licence)')
            self.assertEqual(rows[0][1], SALT.hex())
            self.assertEqual(rows[0][3], hashlib.sha256(MASTER).digest().hex())

    def test_bad_prefs(self):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            bad = root / 'AppPreferences.xml'
            bad.write_text('<map><string name="pbkdf2_salt">not base64!!</string></map>')
            _, rows, _ = parser.secretcalcphotovault_key.__wrapped__(Context(root, [str(bad)]))
            self.assertEqual(rows[0][0], 'Prefs unreadable')


class TestUnlock(unittest.TestCase):
    def test_gated_off_without_pin(self):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            xml_path = write_prefs(root, '0003')
            good = write_media(root, 'guid-1', JPEG)
            files = [str(xml_path), str(good)]
            # no PIN supplied -> inert, and no crypto touched
            with env(), \
                 patch.object(parser, '_unwrap_master_key', side_effect=AssertionError('crypto while gated off')):
                _, rows, source = parser.secretcalcphotovault_unlock.__wrapped__(Context(root, files))
            self.assertEqual(rows, [])
            self.assertEqual(source, '')

    @unittest.skipUnless(CIPHER, NO_CIPHER)
    def test_supplied_pin_decrypts_strips_tag_and_saves_copy(self):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            xml_path = write_prefs(root, '0003')
            good = write_media(root, 'guid-1', JPEG)
            short = good.parent / 'guid-short'
            short.write_bytes(b'\x00\x00' + FILE_IV + b'\x00\x00')          # 16 bytes, below the minimum
            garbage = good.parent / 'guid-garbage'
            garbage.write_bytes(b'\x00\x00' + FILE_IV + bytes(range(60)))   # decrypts to non-media
            files = [str(xml_path), str(good), str(short), str(garbage)]
            with env(LEXIS_VAULT_PIN='0003'), patch.object(parser, '_cipher', [CIPHER]), \
                 patch.object(helper, 'check_in_embedded_media', return_value='MEDIA_ID') as media:
                _, rows, _ = parser.secretcalcphotovault_unlock.__wrapped__(Context(root, files))
            by_name = {r[1]: r for r in rows}
            self.assertEqual(by_name['guid-1'][0], 'MEDIA_ID')
            self.assertEqual(by_name['guid-1'][5], helper.ST_DECRYPTED)
            self.assertEqual(by_name['guid-1'][6], 'image/jpeg')
            self.assertEqual(by_name['guid-1'][7], 'decrypted/secret_calculator/guid-1')
            self.assertEqual(media.call_args.args[1], JPEG)                 # tag stripped: plaintext handed over
            self.assertEqual((root / by_name['guid-1'][7]).read_bytes(), JPEG)
            self.assertIn('too short', by_name['guid-short'][5])
            self.assertEqual(by_name['guid-garbage'][5], helper.ST_UNREC)
            self.assertEqual((root / 'decrypted/secret_calculator/guid-garbage').exists(), True)

    @unittest.skipUnless(CIPHER, NO_CIPHER)
    def test_wrong_pin_lists_locked_without_search(self):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            xml_path = write_prefs(root, '0003')
            good = write_media(root, 'guid-1', JPEG)
            files = [str(xml_path), str(good)]
            # a PIN that does not verify must leave the file Locked, with no fallback search
            with env(LEXIS_VAULT_PIN='9999'), patch.object(parser, '_cipher', [CIPHER]):
                _, rows, _ = parser.secretcalcphotovault_unlock.__wrapped__(Context(root, files))
            self.assertEqual(len(rows), 1)
            self.assertEqual(rows[0][0], '')
            self.assertEqual(rows[0][5], helper.ST_LOCKED)


if __name__ == '__main__':
    unittest.main()
