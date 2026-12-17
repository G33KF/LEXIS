"""Signal opens its database with its own Android user's secrets.json key first,
and tries the other entries only when that key does not authenticate it."""
import json
import os
import tempfile
import unittest
from unittest.mock import patch

from scripts.lexis_artifacts import LEXIS_Signal

sig = LEXIS_Signal.sig  # the public module with patches/signalAndroid.diff

DB_USER0 = '/x/data/data/org.thoughtcrime.securesms/databases/signal.db'
DB_USER10 = '/x/data/user/10/org.thoughtcrime.securesms/databases/signal.db'


class FakeContext:
    def __init__(self, files):
        self._files = files

    def get_files_found(self):
        return self._files

    def get_relative_path(self, path):
        return path


def _secrets(folder, entries):
    os.makedirs(os.path.join(folder, 'Secrets'), exist_ok=True)
    path = os.path.join(folder, 'Secrets', 'secrets.json')
    with open(path, 'w', encoding='utf-8') as handle:
        json.dump([{'app': sig.SIGNAL_PACKAGE, 'user_id': user,
                    'script_output': [{'payload': {'sqlite db key': key,
                                                   'signal attachment key': {'modernKey': att}}}]}
                   for user, key, att in entries], handle)
    return path


class SignalKeyOrder(unittest.TestCase):
    def setUp(self):
        sig._decrypted_cache.clear()  # pylint: disable=protected-access
        sig._secrets_cache.clear()  # pylint: disable=protected-access
        sig._container_keys.clear()  # pylint: disable=protected-access
        self.tmp = tempfile.TemporaryDirectory()  # pylint: disable=consider-using-with
        self.tried = []

    def tearDown(self):
        self.tmp.cleanup()

    def _decrypt(self, right):
        def fake(_path, key, _out, **_kwargs):
            self.tried.append(key)
            return (5, 5) if key == right else (5, 0)
        return fake

    def _open(self, entries, right, database):
        secrets = _secrets(self.tmp.name, entries)
        context = FakeContext([secrets, database])
        with patch.object(sig, 'decrypt_sqlcipher_db', side_effect=self._decrypt(right)), \
                patch.object(sig, 'logfunc'):
            return context, sig._decrypted_database(context, database)  # pylint: disable=protected-access

    def test_own_key_first_and_only(self):
        _, out = self._open([(10, 'k10', 'YQ=='), (0, 'k0', 'Yg==')], 'k0', DB_USER0)
        self.assertTrue(out)
        self.assertEqual(self.tried, ['k0'])

    def test_other_entry_only_when_own_fails(self):
        context, out = self._open([(0, 'k0', 'YQ=='), (10, 'k10', 'Yg==')], 'k10', DB_USER0)
        self.assertTrue(out)
        self.assertEqual(self.tried, ['k0', 'k10'])
        # the attachment key is the one stored with the database key that worked
        self.assertEqual(sig._modern_key(context, DB_USER0), b'b')  # pylint: disable=protected-access

    def test_second_user_database(self):
        _, out = self._open([(0, 'k0', 'YQ=='), (10, 'k10', 'Yg==')], 'k10', DB_USER10)
        self.assertTrue(out)
        self.assertEqual(self.tried, ['k10'])

    def test_entry_without_user_id(self):
        # the secrets.json of a public test image carries no user_id: no claim of another user's key
        secrets = _secrets(self.tmp.name, [(None, 'k', 'YQ==')])
        context = FakeContext([secrets, DB_USER0])
        with patch.object(sig, 'decrypt_sqlcipher_db', side_effect=self._decrypt('k')),                 patch.object(sig, 'logfunc') as log:
            self.assertTrue(sig._decrypted_database(context, DB_USER0))  # pylint: disable=protected-access
        self.assertFalse([c for c in log.call_args_list if 'not of user' in str(c)])

    def test_no_key_authenticates(self):
        _, out = self._open([(0, 'k0', 'YQ==')], 'other', DB_USER0)
        self.assertIsNone(out)

    def test_without_secrets(self):
        context = FakeContext([DB_USER0])
        with patch.object(sig, 'decrypt_sqlcipher_db') as decrypt, patch.object(sig, 'logfunc'):
            self.assertIsNone(sig._decrypted_database(context, DB_USER0))  # pylint: disable=protected-access
            self.assertIsNone(sig._modern_key(context))  # pylint: disable=protected-access
        decrypt.assert_not_called()


if __name__ == '__main__':
    unittest.main()
