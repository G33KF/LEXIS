"""Guard on the public simplexChat, which LEXIS no longer patches (upstream merged the LEXIS key handling): SimpleX
Chat refuses a key that authenticates no page, and tries its own Android user's secrets.json key before the others."""
import json
import os
import sqlite3
import tempfile
import unittest
from unittest.mock import patch

from scripts.lexis_artifacts.lexis_common import HERE, load_base

# the copy LEXIS_Carved reads: the public module, no LEXIS patch left
sx = load_base('simplexChat', 'simplex_public_guard')

DB_USER0 = '/x/data/data/chat.simplex.app/files/' + sx._DATABASE  # pylint: disable=protected-access


class FakeContext:
    def __init__(self, files):
        self._files = files

    def get_files_found(self):
        return self._files

    def get_relative_path(self, path):
        return path


class SimplexKeys(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()  # pylint: disable=consider-using-with
        self.tried = []

    def tearDown(self):
        self.tmp.cleanup()

    def _fake(self, right):
        def fake(_source, key, output, **_kwargs):
            self.tried.append(key)
            if key != right:
                return 4, 0
            db = sqlite3.connect(output)
            db.execute('CREATE TABLE IF NOT EXISTS t (v)')
            db.commit()
            db.close()
            return 4, 4
        return fake

    def _secrets(self, entries):
        folder = os.path.join(self.tmp.name, 'Secrets')
        os.makedirs(folder, exist_ok=True)
        path = os.path.join(folder, 'secrets.json')
        with open(path, 'w', encoding='utf-8') as handle:
            json.dump([{'app': sx._PACKAGE, 'user_id': user,  # pylint: disable=protected-access
                        'script_output': [{'payload': {sx._PAYLOAD_KEY: key}}]}  # pylint: disable=protected-access
                       for user, key in entries], handle)
        return path

    def _databases(self, entries, right):
        context = FakeContext([self._secrets(entries), DB_USER0])
        with patch.object(tempfile, 'tempdir', self.tmp.name), \
                patch.object(sx, 'decrypt_sqlcipher_db', self._fake(right)), \
                patch.object(sx, 'unique_files', lambda c: c.get_files_found()), \
                patch.object(sx, 'logfunc'):
            opened = sx._databases(context)  # pylint: disable=protected-access
        for _, connection in opened:
            connection.close()
        return opened

    def test_no_lexis_patch_left(self):
        self.assertFalse((HERE / 'patches' / 'simplexChat.diff').exists())
        self.assertFalse(getattr(sx, 'lexis_applied', False))

    def test_wrong_key_refused(self):
        self.assertEqual(self._databases([(0, 'wrong')], 'right'), [])

    def test_own_key_first(self):
        self.assertEqual(len(self._databases([(10, 'k10'), (0, 'k0')], 'k0')), 1)
        self.assertEqual(self.tried, ['k0'])

    def test_other_key_when_own_fails(self):
        self.assertEqual(len(self._databases([(0, 'k0'), (10, 'k10')], 'k10')), 1)
        self.assertEqual(self.tried, ['k0', 'k10'])

    def test_without_secrets(self):
        context = FakeContext([DB_USER0])
        with patch.object(sx, 'unique_files', lambda c: c.get_files_found()), \
                patch.object(sx, 'decrypt_sqlcipher_db') as decrypt, patch.object(sx, 'logfunc'):
            self.assertEqual(sx._databases(context), [])  # pylint: disable=protected-access
        decrypt.assert_not_called()


if __name__ == '__main__':
    unittest.main()
