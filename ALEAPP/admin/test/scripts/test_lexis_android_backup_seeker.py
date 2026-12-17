"""LEXIS: an adb backup whose decoded payload is not a tar is refused, not a crash.

The decoder is replaced here: it writes a spool that is not a tar and returns a header as
android_backup.decode returns it, with invented values.
"""
import os
import pathlib
import sys
import tempfile
import types
import unittest
from unittest import mock

REPO_ROOT = pathlib.Path(__file__).resolve().parents[3]
sys.path.insert(0, str(REPO_ROOT))

import aleapp  # pylint: disable=wrong-import-position


class AndroidBackupSeekerTest(unittest.TestCase):
    def test_a_payload_that_is_not_a_tar_is_logged_and_its_spool_removed(self):
        with tempfile.TemporaryDirectory() as tmp:
            os.makedirs(os.path.join(tmp, '_HTML', '_Script_Logs'))
            out = types.SimpleNamespace(output_folder_base=tmp, data_folder=os.path.join(tmp, 'data'))

            def decode(_input, spool, _password):
                with open(spool, 'wb') as f:
                    f.write(b'not a tar' * 200)
                return {'version': 5, 'compressed': False, 'encryption': 'none'}, [('apps/a/x', 'apps/a/x')], False

            logged = []
            with mock.patch.object(aleapp.android_backup, 'decode', decode), \
                    mock.patch.object(aleapp, 'logfunc', logged.append):
                self.assertIsNone(aleapp._android_backup_seeker('in.ab', out, None))  # pylint: disable=protected-access
            self.assertFalse(os.path.exists(os.path.join(tmp, '_android_backup.tar')))
            self.assertTrue(logged[-1].startswith('Android backup: '), logged)


if __name__ == '__main__':
    unittest.main()
