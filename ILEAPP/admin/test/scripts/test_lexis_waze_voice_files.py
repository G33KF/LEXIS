"""LEXIS_WazeVoiceFiles: the ZSTOREDVOICEFILE table copies the real columns (seen on a private sample); every value
is invented."""
import pathlib
import plistlib
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_WazeVoiceFiles as wz  # pylint: disable=wrong-import-position


class Context:
    def __init__(self, files):
        self.files = files

    def get_files_found(self):
        return self.files


def make_container(tmp, bundle_id):
    """A data container holding the store and a metadata plist naming bundle_id; returns (store, plist)."""
    container = pathlib.Path(tmp) / 'private/var/mobile/Containers/Data/Application/ABC'
    (container / 'Documents').mkdir(parents=True)
    meta = container / '.com.apple.mobile_container_manager.metadata.plist'
    meta.write_bytes(plistlib.dumps({'MCMMetadataIdentifier': bundle_id}))
    store = str(container / 'Documents/VoiceFilesDataModel.sqlite')
    con = sqlite3.connect(store)
    con.execute('CREATE TABLE ZSTOREDVOICEFILE ( Z_PK INTEGER PRIMARY KEY, Z_ENT INTEGER, Z_OPT INTEGER, '
                'ZUPDATETIME TIMESTAMP, ZTEXT VARCHAR, ZVOICEFILEURL VARCHAR, ZVOICEID VARCHAR, ZDATA BLOB )')
    con.executemany('INSERT INTO ZSTOREDVOICEFILE VALUES (?, 1, 1, ?, ?, ?, ?, ?)',
                    [(1, 7e8 + 60, 'Turn left', 'https://example.test/b', 'v1', b'\0' * 10),
                     (2, 7e8, 'In 200 meters', 'https://example.test/a', 'v1', b'\0' * 4)])
    con.commit()
    con.close()
    return store, str(meta)


class TestWazeVoiceFiles(unittest.TestCase):
    def test_other_app_container_is_skipped(self):
        with tempfile.TemporaryDirectory() as tmp:
            store, meta = make_container(tmp, 'com.example.other')
            _, rows, source = wz.lexisWazeVoiceFiles.__wrapped__(Context([meta, store, store + '-wal']))
        self.assertEqual(rows, [])
        self.assertEqual(source, '')

    def test_rows(self):
        with tempfile.TemporaryDirectory() as tmp:
            store, meta = make_container(tmp, 'com.waze.iphone')
            headers, rows, source = wz.lexisWazeVoiceFiles.__wrapped__(Context([meta, store, store + '-wal']))
        self.assertEqual(headers[0], ('Updated', 'datetime'))
        self.assertEqual([r[1:] for r in rows], [('In 200 meters', 'https://example.test/a', 'v1', 4,
                                                  'ZSTOREDVOICEFILE (Z_PK: 2)'),
                                                 ('Turn left', 'https://example.test/b', 'v1', 10,
                                                  'ZSTOREDVOICEFILE (Z_PK: 1)')])
        self.assertEqual(rows[0][0].year, 2023)
        self.assertIsNotNone(rows[0][0].tzinfo)
        self.assertEqual(source, store)


if __name__ == '__main__':
    unittest.main()
