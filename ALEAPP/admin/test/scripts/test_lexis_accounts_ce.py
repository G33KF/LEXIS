"""LEXIS_AccountsCe (accounts_ce extension): accounts_ce_extras lists the extras table joined to its account, with
the Android user, as upstream's accounts_ce does for its two artifacts. Synthetic databases, every value invented."""
import pathlib
import sqlite3
import sys
import tempfile
import unittest
from types import SimpleNamespace

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_AccountsCe as lexis  # noqa: E402  pylint: disable=wrong-import-position


def build(path, accounts_id=True):
    path.parent.mkdir(parents=True)
    con = sqlite3.connect(path)
    con.execute('CREATE TABLE accounts (_id INTEGER PRIMARY KEY, name TEXT, type TEXT, password TEXT)')
    con.execute("INSERT INTO accounts VALUES (1, 'n', 't', NULL)")
    if accounts_id:
        con.execute('CREATE TABLE extras (_id INTEGER PRIMARY KEY, accounts_id INTEGER, key TEXT, value TEXT)')
        con.execute("INSERT INTO extras VALUES (1, 1, 'k', 'v')")
        con.execute("INSERT INTO extras VALUES (2, 9, 'orphan', 'w')")
    else:
        con.execute('CREATE TABLE extras (_id INTEGER PRIMARY KEY, key TEXT, value TEXT)')
        con.execute("INSERT INTO extras VALUES (1, 'k', 'v')")
    con.commit()
    con.close()


def run(relatives, accounts_id=True):
    with tempfile.TemporaryDirectory() as folder:
        root = pathlib.Path(folder) / 'data'
        files = []
        for relative in relatives:
            build(root / relative, accounts_id)
            files.append(str(root / relative))
        context = SimpleNamespace(get_files_found=lambda: files,
                                  get_relative_path=lambda p: str(pathlib.Path(p).relative_to(root)))
        return lexis.accounts_ce_extras.__wrapped__(context)  # pylint: disable=no-member


class AccountsCeExtras(unittest.TestCase):
    def test_extension_keeps_the_public_keys_and_adds_extras(self):
        self.assertTrue(getattr(lexis.base, 'lexis_applied', False))
        self.assertEqual(set(lexis.__artifacts_v2__), {'accounts_ce', 'accounts_ce_authtokens', 'accounts_ce_extras'})

    def test_extras_rows_name_their_user_and_account(self):
        headers, rows, source = run(['data/system_ce/0/accounts_ce.db', 'data/system_ce/10/accounts_ce.db'])
        self.assertEqual(headers, ('Android User', 'Account ID', 'Account Type', 'Account Name', 'Key', 'Value'))
        expected = [(user, *row) for user in ('0', '10') for row in ((1, 't', 'n', 'k', 'v'), (9, None, None, 'orphan', 'w'))]
        self.assertEqual(sorted(rows, key=str), sorted(expected, key=str))
        self.assertEqual(len(source.split('\n')), 2)

    def test_extras_without_accounts_id_keep_their_key_and_value(self):
        _headers, rows, _source = run(['data/system_ce/0/accounts_ce.db'], accounts_id=False)
        self.assertEqual(rows, [('0', None, None, None, 'k', 'v')])


if __name__ == '__main__':
    unittest.main()
