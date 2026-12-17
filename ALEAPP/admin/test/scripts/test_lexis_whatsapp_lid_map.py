"""WhatsApp - LID Map, the public artifact run by LEXIS_WhatsApp once per app data directory: one row per msgstore.db
jid_map row, the LID jid, the phone jid it maps to and that contact's wa.db name, then Account ID and App. Real
schema (jid, jid_map, wa_contacts) with two rows of invented values (no real evidence bytes)."""
import pathlib
import sqlite3
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_WhatsApp as lexis  # pylint: disable=wrong-import-position

# synthetic identifiers, built from parts: all zeros but the last digit
ALICE_PN, ALICE_LID = '0' * 11 + '1@s.whatsapp.net', '1' + '0' * 13 + '1@lid'
BOB_PN, BOB_LID = '0' * 11 + '2@s.whatsapp.net', '1' + '0' * 13 + '2@lid'


class Context:
    def __init__(self, root, files):
        self.root, self.files = root, [str(f) for f in files]

    def get_files_found(self):
        return self.files

    def get_relative_path(self, path):
        return str(pathlib.Path(path).relative_to(self.root)).replace('\\', '/')


def database(path, sql):
    path.parent.mkdir(parents=True, exist_ok=True)
    db = sqlite3.connect(path)
    db.executescript(sql)
    db.commit()
    db.close()
    return path


class TestLidMap(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        self.root = pathlib.Path(self.tmp.name)
        self.dbs = self.root / 'data/data/com.whatsapp/databases'

    def tearDown(self):
        self.tmp.cleanup()

    def rows(self, files):
        with patch.object(lexis, 'logfunc'), patch.object(lexis.wa, 'logfunc'):
            headers, rows, _ = getattr(lexis, 'get_whatsapp_lid_map').__wrapped__(Context(self.root, files))
        return [h if isinstance(h, str) else h[0] for h in headers], rows

    def msgstore(self, jid_map=True):
        return database(self.dbs / 'msgstore.db', f'''
            CREATE TABLE jid (_id INTEGER PRIMARY KEY, raw_string TEXT);
            INSERT INTO jid VALUES (1, '{ALICE_PN}'), (2, '{ALICE_LID}'), (3, '{BOB_PN}'), (4, '{BOB_LID}');
            ''' + ('''CREATE TABLE jid_map (lid_row_id INTEGER, jid_row_id INTEGER);
            INSERT INTO jid_map VALUES (2, 1), (4, 3);''' if jid_map else ''))

    def test_each_lid_with_its_phone_jid_and_name(self):
        wa = database(self.dbs / 'wa.db', f'''CREATE TABLE wa_contacts (jid TEXT, wa_name TEXT);
            INSERT INTO wa_contacts VALUES ('{ALICE_PN}', 'Alice');''')
        names, rows = self.rows([self.msgstore(), wa])
        self.assertEqual(names[:4], ['Android User', 'LID JID', 'Phone JID', 'WhatsApp Name'])
        self.assertEqual([r[:4] for r in rows], [('0', ALICE_LID, ALICE_PN, 'Alice'), ('0', BOB_LID, BOB_PN, None)])
        self.assertEqual(names[-1], 'App')
        self.assertEqual({r[-1] for r in rows}, {'WhatsApp'})

    def test_without_wa_db_the_map_still_reads(self):
        _, rows = self.rows([self.msgstore()])
        self.assertEqual([r[1:4] for r in rows], [(ALICE_LID, ALICE_PN, None), (BOB_LID, BOB_PN, None)])

    def test_older_database_without_jid_map_gives_no_row(self):
        _, rows = self.rows([self.msgstore(jid_map=False)])
        self.assertEqual(rows, [])

    def test_registered(self):
        info = lexis.__artifacts_v2__['get_whatsapp_lid_map']
        self.assertEqual(info['name'], 'WhatsApp - LID Map')
        self.assertIn('*/com.whatsapp.w4b/databases/msgstore.db*', info['paths'])


if __name__ == '__main__':
    unittest.main()
