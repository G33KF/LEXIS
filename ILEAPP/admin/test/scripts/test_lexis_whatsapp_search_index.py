"""LEXIS_WhatsApp: search index entries (fts/ChatSearchV5f.sqlite) whose docid no ZWAMESSAGE row holds. The
tables copy the real columns (seen on a private sample); docs_content is a plain table here, as its rows are what
is read, and every value is invented."""
import pathlib
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_WhatsApp as wa  # pylint: disable=wrong-import-position


class Context:
    def __init__(self, files):
        self.files = files

    def get_files_found(self):
        return self.files


class TestSearchIndex(unittest.TestCase):
    def test_only_entries_missing_from_chatstorage(self):
        with tempfile.TemporaryDirectory() as tmp:
            group = pathlib.Path(tmp) / 'private/var/mobile/Containers/Shared/AppGroup/ABC'
            (group / 'fts').mkdir(parents=True)
            store, index = str(group / 'ChatStorage.sqlite'), str(group / 'fts' / 'ChatSearchV5f.sqlite')
            con = sqlite3.connect(store)
            con.execute('CREATE TABLE ZWAMESSAGE (Z_PK INTEGER PRIMARY KEY, ZDOCID INTEGER, ZTEXT VARCHAR)')
            con.execute("INSERT INTO ZWAMESSAGE VALUES (1, 1, 'still here')")
            con.commit()
            con.close()
            con = sqlite3.connect(index)
            con.execute('CREATE TABLE docs_content (docid INTEGER PRIMARY KEY, c0text, c1contact, c2chat, c3documentType)')
            con.execute('CREATE TABLE metadata (docID INTEGER PRIMARY KEY, date REAL, score REAL, type INTEGER)')
            con.executemany('INSERT INTO docs_content VALUES (?, ?, ?, ?, ?)',
                            [(1, 'still here', 'k1_0', 'c1', None), (2, 'gone', 'k2_0', 'c1', None),
                             (3, 'still here', 'k1_0', 'c2', 'C')])
            con.executemany('INSERT INTO metadata VALUES (?, ?, NULL, NULL)', [(1, 7e8), (2, 7e8 + 5), (3, 7e8 + 1)])
            con.commit()
            con.close()
            headers, rows, source = wa.whatsAppSearchIndexNotInChatStorage.__wrapped__(Context([store, index]))
        self.assertEqual(headers[1], 'Text')
        self.assertEqual([(r[1], r[2], r[5], r[6]) for r in rows], [('still here', 'Yes', 'C', 3), ('gone', 'No', '', 2)])
        self.assertEqual(rows[0][0].year, 2023)
        self.assertEqual(source, index)


if __name__ == '__main__':
    unittest.main()
