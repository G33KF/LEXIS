"""Exercise the shared LEXIS vault view helper: saved copies, sanitisation, check-in."""
import pathlib
import sys
import tempfile
import unittest
from unittest.mock import patch
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import lexis_vault_common as helper

JPEG = bytes.fromhex('ffd8ffe000104a46494600010100000100010000') + bytes(range(40))
NOT_MEDIA = bytes(range(40))


class _Params:
    def __init__(self, root):
        self.output_folder_base = root


class Context:
    def __init__(self, root):
        self.root = root

    def get_output_params(self):
        return _Params(self.root)


class TestVaultMediaRow(unittest.TestCase):
    def test_row_matches_header_arity_and_defaults(self):
        row = helper.vault_media_row('REF', 'pic.jpg', '', 'a/pic.enc', 120, helper.ST_DECRYPTED,
                                     mime='image/jpeg', decrypted_rel='decrypted/x/pic.jpg')
        self.assertEqual(len(row), len(helper.VAULT_MEDIA_HEADERS))
        self.assertEqual(row[0], 'REF')
        self.assertEqual(row[8], 'a/pic.enc')          # source_rel falls back to encrypted_rel

    def test_empty_media_and_source_fallback(self):
        row = helper.vault_media_row('', 'f', None, 'enc', 0, helper.ST_LOCKED)
        self.assertEqual(row[0], '')
        self.assertEqual(row[2], '')                    # folder None -> ''
        self.assertEqual(row[8], 'enc')


class TestSaveDecryptedCopy(unittest.TestCase):
    def test_writes_under_decrypted_app_and_returns_relative_posix(self):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            rel = helper.save_decrypted_copy(Context(str(root)), 'secret_calculator', 'pic.jpg', JPEG)
            self.assertEqual(rel, 'decrypted/secret_calculator/pic.jpg')
            self.assertFalse(pathlib.PurePath(rel).is_absolute())
            self.assertEqual((root / 'decrypted/secret_calculator/pic.jpg').read_bytes(), JPEG)

    def test_hostile_names_cannot_escape_decrypted_app(self):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            app_dir = (root / 'decrypted' / 'app').resolve()
            for hostile in ('../../etc/passwd', r'..\..\win.ini', '..', '.', '/abs', '', 'a/b/c'):
                rel = helper.save_decrypted_copy(Context(str(root)), 'app', hostile, b'data')
                if not rel:
                    continue                            # a dir-collision name fails safely, that is fine
                written = (root / rel).resolve()
                self.assertTrue(str(written).startswith(str(app_dir)),
                                f'{hostile!r} escaped to {written}')

    def test_same_name_from_another_folder_gets_its_own_copy(self):
        # two vault folders holding the same file name (invented values): neither row may point at the other's bytes
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            first = helper.save_decrypted_copy(Context(str(root)), 'app', 'IMG_0001.jpg', b'one', '/v/A/IMG_0001.jpg')
            second = helper.save_decrypted_copy(Context(str(root)), 'app', 'IMG_0001.jpg', b'two', '/v/B/IMG_0001.jpg')
            self.assertEqual(first, 'decrypted/app/IMG_0001.jpg')
            self.assertNotEqual(first, second)
            self.assertEqual(((root / first).read_bytes(), (root / second).read_bytes()), (b'one', b'two'))

    def test_failure_returns_empty(self):
        # report root under a file (not a dir) -> makedirs raises -> '' and no exception
        with tempfile.TemporaryDirectory() as directory:
            blocker = pathlib.Path(directory) / 'blocker'
            blocker.write_bytes(b'x')
            rel = helper.save_decrypted_copy(Context(str(blocker)), 'app', 'pic.jpg', JPEG)
            self.assertEqual(rel, '')


class TestCheckInDecrypted(unittest.TestCase):
    def test_media_bytes_check_in_and_copy(self):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            with patch.object(helper, 'check_in_embedded_media', return_value='MEDIA_ID') as media:
                ref, mime, rel = helper.check_in_decrypted(
                    Context(str(root)), '/evidence/src.enc', JPEG, 'pic', 'secret_calculator')
            self.assertEqual(ref, 'MEDIA_ID')
            self.assertEqual(mime, 'image/jpeg')
            self.assertEqual(rel, 'decrypted/secret_calculator/pic')
            self.assertEqual(media.call_args.args[1], JPEG)      # the plaintext is handed over, not the cipher
            self.assertEqual((root / rel).read_bytes(), JPEG)

    def test_non_media_bytes_no_check_in_but_copy_written(self):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            with patch.object(helper, 'check_in_embedded_media') as media:
                ref, mime, rel = helper.check_in_decrypted(
                    Context(str(root)), '/evidence/src.enc', NOT_MEDIA, 'blob', 'app')
            media.assert_not_called()
            self.assertEqual((ref, mime), ('', ''))
            self.assertEqual(rel, 'decrypted/app/blob')
            self.assertEqual((root / rel).read_bytes(), NOT_MEDIA)


if __name__ == '__main__':
    unittest.main()
