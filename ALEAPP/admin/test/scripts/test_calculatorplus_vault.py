"""LEXIS Calculator+ (eztools): the public calculatorPlusVault with what LEXIS adds.

Every file is synthetic, written here with the app's real layout (cal.db photo table columns, files/photo_encrypt,
shared_prefs/cal_settings.xml, .vault/password) and invented values: DES-encrypted JPEG headers, a byte-shifted video
(the app's +1 shift) in three storage views and a second user's, MD5 values of invented PINs. What the public module
does alone is tested by test_calculator_plus_vault.py; here only the LEXIS extras: Hidden Videos, the decrypted
copies (Decrypted File), Vault Folder, the cal.db join on another column, the .vault/password file and Source."""
import hashlib
import pathlib
import sqlite3
import sys
import tempfile
import unittest
from types import SimpleNamespace
from unittest.mock import patch
from Crypto.Cipher import DES
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_CalculatorPlusVault as parser  # pylint: disable=wrong-import-position

PKG = 'eztools.calculator.photo.vault'
JPEG = b'\xff\xd8\xff\xe0' + bytes(28)
AVI = b'RIFF\x00\x00\x00\x00AVI LIST' + bytes(16)


def app_hash(pin):
    return ''.join(f'{b:x}' for b in hashlib.md5(str(pin).encode('ascii')).digest())


class _Case(unittest.TestCase):
    def setUp(self):
        self.assertTrue(parser.base.lexis_applied)
        self._tmp = tempfile.TemporaryDirectory()  # pylint: disable=consider-using-with
        self.root = pathlib.Path(self._tmp.name)
        self.report = self.root / 'report'

    def tearDown(self):
        self._tmp.cleanup()

    def write(self, relative, data):
        path = self.root / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)
        return str(path)

    def context(self, paths):
        return SimpleNamespace(get_files_found=lambda: paths,
                               get_relative_path=lambda p: pathlib.Path(p).relative_to(self.root).as_posix(),
                               get_output_params=lambda: SimpleNamespace(output_folder_base=str(self.report)))


class CalculatorPlusVideosTest(_Case):
    def test_videos_are_the_files_that_become_a_video_after_the_shift(self):
        self.assertLessEqual({'calculatorplus_photos', 'calculatorplus_videos', 'calculatorplus_pin'},
                             set(parser.__artifacts_v2__))
        shifted = bytes((b + 1) & 0xFF for b in AVI)
        paths = [self.write(f'data/data/{PKG}/files/vids/v1', shifted),
                 self.write(f'data/user/0/{PKG}/files/vids/v1', shifted),
                 self.write(f'data/user/10/{PKG}/files/vids/v1', shifted),
                 self.write(f'data/data/{PKG}/files/vids/plain.jpg', JPEG),
                 self.write(f'data/data/{PKG}/files/vids/other', b'\x05\x06\x07'),
                 self.write(f'data/data/{PKG}/files/photo_encrypt/g1', shifted)]
        with patch.object(parser.base, 'check_in_embedded_media', return_value='ref') as media:
            headers, rows, source = parser.base.calculatorplus_videos.__wrapped__(self.context(paths))

        self.assertEqual(headers[-2:], ('Decryption Status', 'Decrypted File'))
        self.assertEqual(sorted((row[2], row[0]) + row[3:6] + row[7:8] for row in rows),
                         [('v1', '0', 'vids', 'video/x-msvideo', len(AVI), 'Decrypted'),
                          ('v1', '10', 'vids', 'video/x-msvideo', len(AVI), 'Decrypted')])
        self.assertEqual(media.call_args.args[1], AVI)
        self.assertEqual(len(source.split('\n')), 2)
        # each recovered video saved in clear under its own name, the second same-named one with _2
        self.assertEqual(sorted(row[8] for row in rows),
                         ['decrypted/calculator_plus/v1', 'decrypted/calculator_plus/v1_2'])
        for row in rows:
            self.assertEqual((self.report / row[8]).read_bytes(), AVI)


class CalculatorPlusPhotosTest(_Case):
    def test_decrypted_copies_vault_folder_and_join_on_another_column(self):
        enc = f'data/media/0/Android/data/{PKG}/files/photo_encrypt'
        good = self.write(f'{enc}/guid-good', DES.new(b'12345678', DES.MODE_ECB).encrypt(JPEG))
        wrong = self.write(f'{enc}/guid-wrong', DES.new(b'87654321', DES.MODE_ECB).encrypt(JPEG))
        other = self.write(f'{enc}/guid-other', DES.new(b'12345678', DES.MODE_ECB).encrypt(JPEG))
        trunc = self.write(f'{enc}/guid-trunc', b'abc')
        cal = self.root / f'data/data/{PKG}/databases/cal.db'
        cal.parent.mkdir(parents=True)
        with sqlite3.connect(cal) as db:
            db.execute('CREATE TABLE photo (_id INTEGER, name TEXT, src_photo_path TEXT, dest_photo_path TEXT, '
                       'bucket_name TEXT, deleted INTEGER)')
            db.executemany('INSERT INTO photo VALUES (?,?,?,?,?,?)', [
                (1, 'a.jpg', '/sdcard/DCIM/a.jpg', '/x/photo_encrypt/guid-good', 'Camera', 0),
                (2, 'b.jpg', '/sdcard/b.jpg', '/x/photo_encrypt/guid-wrong', 'Camera', 0),
                # dest_photo_path names no stored file; src_photo_path's file name is the stored GUID
                (3, 'c.jpg', '/old/guid-other', '/x/photo_encrypt/guid-moved', 'Camera', 0),
                # no column names a stored file
                (4, 'd.jpg', '', '/x/photo_encrypt/guid-gone', 'Camera', 0)])
        db.close()
        with patch.object(parser.base, 'check_in_embedded_media', return_value='ref'):
            headers, rows, _ = parser.base.calculatorplus_photos.__wrapped__(
                self.context([str(cal), good, wrong, other, trunc]))

        self.assertEqual(headers[-3:], ('Encrypted File', 'Vault Folder', 'Decrypted File'))
        self.assertTrue(all(len(row) == len(headers) for row in rows))
        by_guid = {row[3]: row for row in rows}
        self.assertEqual(set(by_guid), {'guid-good', 'guid-wrong', 'guid-other', 'guid-trunc', 'guid-gone'})
        self.assertEqual(by_guid['guid-good'][2], 'a.jpg')
        self.assertEqual(by_guid['guid-other'][2], 'c.jpg')
        self.assertEqual(by_guid['guid-trunc'][4:], ('Not decrypted: not a multiple of 8 bytes', '', 3,
                                                     f'{enc}/guid-trunc', 'photo_encrypt', ''))
        self.assertEqual(by_guid['guid-gone'][4], 'Not decrypted: file not found')
        self.assertEqual(by_guid['guid-gone'][8:], ('photo_encrypt', ''))
        for guid in ('guid-good', 'guid-wrong', 'guid-other'):
            row = by_guid[guid]
            self.assertEqual(row[8], 'photo_encrypt')
            self.assertEqual(row[9], f'decrypted/calculator_plus/{guid}')
        self.assertEqual(by_guid['guid-wrong'][4], 'Decrypted, not recognised')
        self.assertEqual((self.report / by_guid['guid-good'][9]).read_bytes(), JPEG)
        self.assertEqual(len((self.report / by_guid['guid-wrong'][9]).read_bytes()), len(JPEG))


class CalculatorPlusPinTest(_Case):
    def test_vault_password_file_and_source(self):
        xml = self.write(f'data/data/{PKG}/shared_prefs/cal_settings.xml',
                         f'<map><string name="vault_password">{app_hash(4729)}</string></map>'.encode())
        raw = self.write('data/media/0/.vault/password', app_hash(1000).encode())
        bad = self.write('sdcard/.vault/password', b'deadbeef' * 4)
        headers, rows, _ = parser.base.calculatorplus_pin.__wrapped__(self.context([xml, raw, bad]))

        self.assertEqual(headers[-1], 'Source')
        by_source = {row[4]: row[1:3] for row in rows}
        self.assertEqual(by_source, {f'data/data/{PKG}/shared_prefs/cal_settings.xml': ('4729', 'Recovered'),
                                     'data/media/0/.vault/password': ('1000', 'Recovered'),
                                     'sdcard/.vault/password': ('', 'Not matched')})


if __name__ == '__main__':
    unittest.main()
