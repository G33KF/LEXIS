"""FileSeekerZip stages the files of an encrypted "Backup Service" branch as their plaintext."""
import hashlib
import os
import pathlib
import plistlib
import struct
import sys
import tempfile
import unittest
import zipfile
from unittest import mock

import cryptography.hazmat.primitives.keywrap as crypt
from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[2]))
from scripts import search_files  # pylint: disable=wrong-import-position

BRANCH = 'iPhoneDump/Backup Service/'
BACKUP = BRANCH + 'var/root/Library/Caches/Backup/GUID/Manifest.'
PLAIN = b'SQLite format 3\x00' + b'row' * 11
CLASS_KEY = b'C' * 32


def tlv(tag, value):
    value = value if isinstance(value, bytes) else value.to_bytes(4, 'big')
    return tag + len(value).to_bytes(4, 'big') + value


def text(value):
    return struct.pack('>H', len(value)) + value


def record(domain, path, file_key):
    return (text(domain) + text(path) + b'\xff\xff' * 2
            + text((4).to_bytes(4, 'little') + crypt.aes_key_wrap(CLASS_KEY, file_key))
            + struct.pack('>HQIIIIIQBB', 0o100644, 1, 501, 501, 0, 0, 0, len(PLAIN), 4, 0))


def stored(file_key):
    padding = 16 - len(PLAIN) % 16
    encryptor = Cipher(algorithms.AES(file_key), modes.CBC(bytes(16))).encryptor()
    return encryptor.update(PLAIN + bytes([padding]) * padding) + encryptor.finalize()


def branch_zip(password):
    derived = hashlib.pbkdf2_hmac('sha1', password.encode(), b'S' * 20, 10, dklen=32)
    keybag = (tlv(b'VERS', 3) + tlv(b'TYPE', 1) + tlv(b'UUID', b'U' * 16) + tlv(b'WRAP', 0)
              + tlv(b'SALT', b'S' * 20) + tlv(b'ITER', 10)
              + tlv(b'UUID', b'V' * 16) + tlv(b'CLAS', 4) + tlv(b'WRAP', 2)
              + tlv(b'WPKY', crypt.aes_key_wrap(derived, CLASS_KEY)))
    manifest = {'IsEncrypted': True, 'BackupKeyBag': keybag,
                'Applications': {'com.example.app': {'Path': '/var/mobile/Applications/APPGUID/Example.app'}}}
    path = os.path.join(tempfile.mkdtemp(), 'dump.zip')
    with zipfile.ZipFile(path, 'w') as archive:
        archive.writestr(BACKUP + 'plist',
                         plistlib.dumps(manifest, fmt=plistlib.FMT_BINARY))  # pylint: disable=no-member
        archive.writestr(BACKUP + 'mbdb', b'mbdb\x05\x00'
                         + record(b'HomeDomain', b'Library/SMS/sms.db', b'F' * 32)
                         + record(b'AppDomain-com.example.app', b'Documents/app.db', b'G' * 32)
                         + record(b'HomeDomain', b'Library/not-in-the-archive.db', b'H' * 32))
        archive.writestr(BRANCH + 'var/mobile/Library/SMS/sms.db', stored(b'F' * 32))
        archive.writestr(BRANCH + 'var/mobile/Applications/APPGUID/Documents/app.db', stored(b'G' * 32))
        archive.writestr('iPhoneDump/Applications/readable.db', PLAIN)
    return path


class TestEncryptedBackupBranch(unittest.TestCase):
    def setUp(self):
        self.log = []

    def staged(self, zip_password, given=None):
        with mock.patch.object(search_files, 'logfunc', self.log.append):
            seeker = search_files.FileSeekerZip(branch_zip(zip_password), tempfile.mkdtemp(), backup_password=given)
            try:
                found = seeker.search('*.db')
                return {seeker.file_infos[p].source_path.rsplit('/', 1)[1]:
                        (pathlib.Path(p).read_bytes(), seeker.file_infos[p].kind) for p in found}
            finally:
                seeker.cleanup()

    def test_the_password_the_acquisition_tool_sets_opens_the_backup(self):
        files = self.staged('1234')
        self.assertEqual(files['sms.db'], (PLAIN, 'decrypted file'))
        self.assertEqual(files['app.db'], (PLAIN, 'decrypted file'))
        self.assertEqual(files['readable.db'], (PLAIN, 'file'))
        self.assertTrue(any('2 of the 3 files' in line and 'the password 1234' in line for line in self.log))

    def test_the_password_given_opens_the_backup_and_is_not_logged(self):
        files = self.staged('the owner chose this', given='the owner chose this')
        self.assertEqual(files['sms.db'], (PLAIN, 'decrypted file'))
        self.assertFalse(any('the owner chose this' in line for line in self.log))

    def test_without_its_password_the_files_stay_as_stored_and_the_log_says_so(self):
        files = self.staged('the owner chose this')
        self.assertEqual(files['sms.db'], (stored(b'F' * 32), 'file'))
        self.assertTrue(any('no password opened its keybag' in line for line in self.log))


if __name__ == '__main__':
    unittest.main()
