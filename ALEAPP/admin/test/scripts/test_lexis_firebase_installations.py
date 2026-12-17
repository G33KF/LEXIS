"""LEXIS_FirebaseInstallations (firebaseInstallations extension): the public Firebase Installations rows with Auth
Token, Refresh Token and Source File after the public columns, and Package taken from a file in the app's files or
no_backup folder. The files copy the PersistedInstallation.<app name>+<app id>.json structure (base64 file name, the Fid,
Status, AuthToken, RefreshToken, TokenCreationEpochInSecs and ExpiresInSecs keys, a JWT AuthToken) with invented
values."""
import base64
import json
import pathlib
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_FirebaseInstallations as lexis  # pylint: disable=wrong-import-position
from scripts.lexis_artifacts import lexis_common  # pylint: disable=wrong-import-position


def b64(text):
    return base64.urlsafe_b64encode(text.encode()).decode().rstrip('=')


APP_ID = '1:123456789012:android:0123456789abcdef'
NAME = f'PersistedInstallation.{b64("[DEFAULT]")}+{b64(APP_ID)}.json'
TOKEN = '.'.join((b64('{"alg":"ES256","typ":"JWT"}'),
                  b64(json.dumps({'appId': APP_ID, 'exp': 1_700_604_801, 'fid': 'cExampleFid0000000001'})),
                  'c2lnbmF0dXJl'))


class Context:
    def __init__(self, root, files):
        self.root, self.files = root, [str(f) for f in files]

    def get_files_found(self):
        return self.files

    def get_relative_path(self, path):
        return pathlib.Path(path).relative_to(self.root).as_posix()


class TestLexisFirebaseInstallations(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        self.root = pathlib.Path(self.tmp.name)

    def tearDown(self):
        self.tmp.cleanup()

    def file(self, rel, content):
        path = self.root / rel / NAME
        path.parent.mkdir(parents=True)
        path.write_text(json.dumps(content), encoding='utf-8')
        return path

    def test_tokens_source_file_and_the_no_backup_package(self):
        registered = self.file('data/data/com.example.one/no_backup', {
            'Fid': 'cExampleFid0000000001', 'Status': 3, 'AuthToken': TOKEN, 'RefreshToken': '3_AS3qfwExampleRefresh',
            'TokenCreationEpochInSecs': 1_700_000_000, 'ExpiresInSecs': 604800})
        error = self.file('data/user/10/com.example.two/files', {
            'Fid': 'cExampleFid0000000002', 'Status': 4, 'FisError': 'example error'})
        with patch.object(lexis.base, 'logfunc'):
            headers, rows, _ = lexis.firebaseInstallations.__wrapped__(  # pylint: disable=no-member
                Context(self.root, [registered, error]))
        names = [h if isinstance(h, str) else h[0] for h in headers]
        self.assertEqual(names[-4:], ['Expires In (seconds)', 'Auth Token', 'Refresh Token', 'Source File'])
        rows = {r[names.index('Installation ID')]: dict(zip(names, r)) for r in rows}
        one, two = rows['cExampleFid0000000001'], rows['cExampleFid0000000002']
        self.assertEqual((one['Package'], one['Auth Token'], one['Refresh Token'], one['Source File']),
                         ('com.example.one', TOKEN, '3_AS3qfwExampleRefresh',
                          f'data/data/com.example.one/no_backup/{NAME}'))
        self.assertEqual(str(one['Token Expires (server)'])[:19], '2023-11-21 22:13:21')
        self.assertEqual((two['Android User'], two['Package'], two['Auth Token'], two['Refresh Token'],
                          two['Registration Error'], two['Source File']),
                         ('10', 'com.example.two', '', '', 'example error', f'data/user/10/com.example.two/files/{NAME}'))

    def test_the_patch_applies_and_a_failing_one_falls_back_to_the_public_module(self):
        self.assertTrue(lexis.base.lexis_applied)
        self.assertEqual(list(lexis.__artifacts_v2__), ['firebaseInstallations'])
        namespace = {'__name__': 'probe'}
        with patch.object(lexis_common, 'apply_patch', side_effect=ValueError('changed')), \
                patch.object(lexis_common, 'notice') as notice:
            module = lexis_common.extend(namespace, 'firebaseInstallations')
        self.assertFalse(getattr(module, 'lexis_applied', False))
        self.assertEqual(namespace['__artifacts_v2__'], {})
        self.assertIn('not applied', str(notice.call_args))


if __name__ == '__main__':
    unittest.main()
