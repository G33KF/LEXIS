"""LEXIS_SmsViews: 'SMS Messages - Recovered Records' gets Record Status from lexis_carving's
classification of the same carver record and In SMS Messages from the rows LEXIS_Carved's
recovered() returned for 'SMS and MMS Messages'. Synthetic databases only."""
import importlib.util
import os
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import unittest
from unittest.mock import DEFAULT, patch

ROOT = pathlib.Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))


def _load(name):
    spec = importlib.util.spec_from_file_location(f'test_{name}', ROOT / 'scripts' / 'lexis_artifacts' / f'{name}.py')
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


class Context:
    def __init__(self, files):
        self.files = files

    def get_files_found(self):
        return self.files

    @staticmethod
    def get_relative_path(path):
        return path


def _edit_and_delete(db):
    db.execute("UPDATE sms SET body = 'edited text' WHERE _id = 3")
    db.execute('DELETE FROM sms WHERE _id IN (5, 7)')


def _reuse(db):
    """SMS 10 deleted, then a new SMS (other address, date, thread and body) takes its _id."""
    db.execute('DELETE FROM sms WHERE _id = 10')
    db.commit()
    db.execute("INSERT INTO sms (thread_id, address, date, type, body) VALUES (2, '+15550000002', 1800000000000, 1, "
               "'a newer message in the reused row')")
    assert db.execute("SELECT _id FROM sms WHERE address = '+15550000002'").fetchone()[0] == 10


def build(folder, change=_edit_and_delete):
    """In the write-ahead log: SMS 3 edited, SMS 5 and 7 deleted (or `change`); the main file keeps the older page."""
    base = os.path.join(folder, 'data', 'user_de', '0', 'com.android.providers.telephony', 'databases')
    os.makedirs(base)
    path = os.path.join(base, 'mmssms.db')
    db = sqlite3.connect(path)
    db.execute('PRAGMA secure_delete = 0')
    db.execute('PRAGMA journal_mode = WAL')
    db.execute('PRAGMA wal_autocheckpoint = 0')
    db.execute('CREATE TABLE sms (_id INTEGER PRIMARY KEY, thread_id INTEGER, address TEXT, person INTEGER, date INTEGER, '
               'date_sent INTEGER, read INTEGER, type INTEGER, body TEXT, service_center TEXT, error_code INTEGER)')
    db.execute('CREATE TABLE pdu (_id INTEGER PRIMARY KEY, thread_id INTEGER, date INTEGER, date_sent INTEGER, read INTEGER, '
               'msg_box INTEGER)')
    db.execute('CREATE TABLE part (_id INTEGER PRIMARY KEY, mid INTEGER, seq INTEGER, ct TEXT, cl TEXT, _data TEXT, text TEXT)')
    db.execute('CREATE TABLE addr (_id INTEGER PRIMARY KEY, msg_id INTEGER, address TEXT, type INTEGER)')
    db.executemany('INSERT INTO sms VALUES (?, 1, ?, NULL, ?, 0, 1, 1, ?, NULL, 0)',
                   [(i, '+15550000001', 1700000000000 + i * 1000, f'text message number {i} ' * 3) for i in range(1, 11)])
    db.commit()
    change(db)
    db.commit()
    reader = sqlite3.connect(f'file:{path}?mode=ro', uri=True)
    reader.execute('SELECT count(*) FROM sms').fetchone()  # keeps the log on disk past close()
    db.close()
    return reader, [path, path + '-wal']


class TestRecoveredSmsStatus(unittest.TestCase):
    def run_view(self, change=_edit_and_delete, second_view=False, **patches):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as folder:
            reader, files = build(folder, change)
            if second_view:  # the same database under a second storage path
                view = os.path.join(folder, 'data', 'data', 'com.android.providers.telephony', 'databases')
                os.makedirs(view)
                files += [shutil.copy(f, view) for f in files]
            try:
                views = _load('LEXIS_SmsViews')
                carved = views._load('LEXIS_Carved', 'lexis_artifacts')  # pylint: disable=protected-access
                with patch.object(views, 'logfunc'), patch.multiple(carved.carving, logfunc=DEFAULT, **patches):
                    headers, rows, _ = views.recoveredSms.__wrapped__(Context(files))
            finally:
                reader.close()
        names = [h[0] if isinstance(h, tuple) else h for h in headers]
        return names, [dict(zip(names, r)) for r in rows]

    @staticmethod
    def marks(rows, body):
        return [(r['Record Status'], r['In SMS Messages']) for r in rows if r['Body'] == body]

    def test_deleted_and_earlier_records(self):
        names, rows = self.run_view()
        self.assertEqual(names[-2:], ['Record Status', 'In SMS Messages'])
        for i in (5, 7):
            self.assertEqual(self.marks(rows, f'text message number {i} ' * 3), [('Deleted', 'Yes')])
        self.assertEqual(self.marks(rows, 'text message number 3 ' * 3), [('Earlier version', 'No')])
        self.assertTrue(all(r['Record Status'] in ('', 'Deleted', 'Earlier version') for r in rows))

    def test_reused_row_id_is_deleted_not_an_edit(self):
        # sms has no AUTOINCREMENT: the deleted SMS 10 is a deletion, and 'SMS and MMS Messages' (the same
        # sms identity in LEXIS_Carved) lists it among its carved rows
        _, rows = self.run_view(_reuse)
        self.assertEqual(set(self.marks(rows, 'text message number 10 ' * 3)), {('Deleted', 'Yes')})
        self.assertNotIn('Earlier version', {r['Record Status'] for r in rows})

    def test_second_storage_view_matched_by_fingerprint(self):
        _, rows = self.run_view(second_view=True)
        for i in (5, 7):
            marks = self.marks(rows, f'text message number {i} ' * 3)
            self.assertEqual(marks, [('Deleted', 'Yes')] * 2)

    def test_unreadable_active_database_not_compared(self):
        _, rows = self.run_view(_connect=lambda path: None)
        self.assertTrue(rows)
        self.assertEqual({(r['Record Status'], r['In SMS Messages']) for r in rows}, {('Not compared', 'No')})

    def test_classification_error_keeps_the_records(self):
        def fail(*args, **kwargs):
            raise sqlite3.DatabaseError('database disk image is malformed')
        _, rows = self.run_view(classify=fail)
        self.assertTrue(rows)
        self.assertEqual({(r['Record Status'], r['In SMS Messages']) for r in rows}, {('Not compared', '')})

    def test_registered_with_the_new_columns_in_the_notes(self):
        views = _load('LEXIS_SmsViews')
        notes = views.__artifacts_v2__['recoveredSms']['notes']
        self.assertIn('Record Status', notes)
        self.assertIn('In SMS Messages', notes)
        self.assertIn('tier 3', notes)
        self.assertNotIn('smsbackuprestore_messages', views.__artifacts_v2__)  # the public artifact has its own view


if __name__ == '__main__':
    unittest.main()
