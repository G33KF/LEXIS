"""The public telegramDeviceContacts, which LEXIS_TelegramDeviceContacts replaced until upstream read a Postbox without
t54 itself (2026-11-20): such a Postbox adds no rows and no error, one with it is read, each account apart. Synthetic
values only."""
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[2]))
from scripts.artifacts import telegramAccounts as tg  # pylint: disable=wrong-import-position


class Context:
    def __init__(self, files):
        self.files = files

    def get_files_found(self):
        return self.files

    @staticmethod
    def get_relative_path(path):
        return path


def postbox(root, account, *sql):
    path = root / 'telegram-data' / f'account-{account}' / 'postbox' / 'db' / 'db_sqlite'
    path.parent.mkdir(parents=True)
    con = sqlite3.connect(path)
    con.execute('CREATE TABLE t2 (key BLOB PRIMARY KEY, value BLOB)')
    for s in sql:
        con.execute(*s) if isinstance(s, tuple) else con.execute(s)  # pylint: disable=expression-not-assigned
    con.commit()
    con.close()
    return str(path)


class DeviceContactsTests(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())

    def tearDown(self):
        shutil.rmtree(self.root, ignore_errors=True)

    def test_a_postbox_without_t54_adds_none_and_one_with_it_is_read(self):
        without = postbox(self.root, '111')
        with_t54 = postbox(self.root, '222', 'CREATE TABLE t54 (key BLOB PRIMARY KEY, value BLOB)',
                           ('INSERT INTO t54 VALUES (?, ?)', (b'\x00555-01', 'x')),
                           ('INSERT INTO t54 VALUES (?, ?)', (b'\x01ignored', 'x')))
        headers, rows, source = tg.telegramDeviceContacts.__wrapped__(Context([without, with_t54]))
        self.assertEqual(len(headers), 8)
        self.assertEqual([r[:2] for r in rows], [('222', '555-01')])
        self.assertEqual(source.split('\n'), [with_t54])  # upstream cites the store it read; the other is logged
        _, rows, _ = tg.telegramDeviceContacts.__wrapped__(Context([without]))
        self.assertEqual(rows, [])


if __name__ == '__main__':
    unittest.main()
