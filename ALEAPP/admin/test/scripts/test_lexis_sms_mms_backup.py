"""LEXIS extension of the public SMS and MMS Backup (patches/smsmmsBackup.diff): a *_backup file under a folder named
mirror is read when it is the only copy, and still left out when another copy of the same file is among the files.
The files follow TelephonyBackupAgent's format (zlib-compressed JSON array); the values are invented."""
import json
import pathlib
import sys
import tempfile
import unittest
import zlib
from types import SimpleNamespace

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_SmsMmsBackup  # pylint: disable=wrong-import-position

SMS = [{'address': '+15550100', 'body': 'test body', 'date': '1700000000000', 'date_sent': '1700000000000',
        'type': '1', 'read': '1', 'status': '-1', 'recipients': ['+15550100']}]
MMS = [{'date': '1700000000', 'date_sent': '1700000000', 'msg_box': '2', 'recipients': ['+15550101'],
        'mms_body': 'test mms', 'sub': '', 'read': '1', 'm_type': '128', 'v': '18', 'tr_id': 'T1'}]
LIVE = 'data/user_de/0/com.android.providers.telephony/files/'
MAGISK = 'sbin/.magisk/mirror/'


def rows_for(artifact, relatives):
    with tempfile.TemporaryDirectory() as folder:
        root = pathlib.Path(folder)
        files = []
        for relative in relatives:
            path = root / relative
            path.parent.mkdir(parents=True, exist_ok=True)
            content = MMS if relative.endswith('mms_backup') else SMS
            path.write_bytes(zlib.compress(json.dumps(content).encode('utf-8')))
            files.append(str(path))
        context = SimpleNamespace(get_files_found=lambda: files,
                                  get_relative_path=lambda p: pathlib.Path(p).relative_to(root).as_posix())
        headers, rows, source = getattr(LEXIS_SmsMmsBackup, artifact).__wrapped__(context)
    return headers, rows, source


class LexisSmsMmsBackupTest(unittest.TestCase):
    def test_extension_applies(self):
        self.assertTrue(LEXIS_SmsMmsBackup.base.lexis_applied)
        self.assertLessEqual({'get_sms_from_backup', 'get_mms_from_backup'}, set(LEXIS_SmsMmsBackup.__artifacts_v2__))

    def test_mirror_copy_alone_is_read(self):
        for kind, body in (('sms', 'test body'), ('mms', 'test mms')):
            with self.subTest(kind=kind):
                headers, rows, source = rows_for(f'get_{kind}_from_backup', [MAGISK + LIVE + f'000000_{kind}_backup'])
                self.assertEqual([dict(zip(headers, row))['Body'] for row in rows], [body])
                self.assertTrue(source.endswith(f'000000_{kind}_backup'))

    def test_mirror_copy_of_a_live_file_is_left_out(self):
        for kind in ('sms', 'mms'):
            with self.subTest(kind=kind):
                live = LIVE + f'000000_{kind}_backup'
                _, rows, _ = rows_for(f'get_{kind}_from_backup', [live, MAGISK + live])
                self.assertEqual(len(rows), 1)
                self.assertEqual(rows[0][-2], live)  # Source File: the live copy

    def test_mirror_copy_of_another_view_of_a_live_file_is_left_out(self):
        live = 'Dump/data_mirror/data_de/null/0/com.android.providers.telephony/files/000000_sms_backup'
        _, rows, _ = rows_for('get_sms_from_backup', [live, MAGISK + LIVE + '000000_sms_backup'])
        self.assertEqual(len(rows), 1)


if __name__ == '__main__':
    unittest.main()
