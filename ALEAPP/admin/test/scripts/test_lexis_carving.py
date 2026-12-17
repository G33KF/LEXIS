"""lexis_carving: deleted records are read with the artifact's own query, edits and live copies are
left out, a lookup table is never read as messages, and LEXIS_Carved replaces the message
artifacts of the messaging modules with a Recovered column."""
import collections
import contextlib
import importlib.util
import os
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import types
import unittest
from unittest.mock import patch

ROOT = pathlib.Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))


def _load(name):
    spec = importlib.util.spec_from_file_location(f'test_{name}', ROOT / 'scripts' / 'lexis_artifacts' / f'{name}.py')
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


carving = _load('lexis_carving')

QUERY = '''SELECT m.timestamp, c.subject, m.body, p.name, m.key_id FROM message m
           JOIN chat c ON c._id = m.chat_id LEFT JOIN person p ON p._id = m.person_id ORDER BY m.timestamp'''


def run(files):
    """A stand-in artifact: one row per message of the msgstore.db among the files."""
    rows = []
    for f in files:
        if os.path.basename(f) == 'msgstore.db':
            with contextlib.closing(sqlite3.connect(f'file:{f}?mode=ro', uri=True)) as db:
                rows += db.execute(QUERY).fetchall()
    return ('Time', 'Chat', 'Body', 'Person', 'Key'), rows, '\n'.join(files)


class Context:
    @staticmethod
    def get_relative_path(path):
        return path


def build(folder):
    path = os.path.join(folder, 'data', 'data', 'com.example', 'databases', 'msgstore.db')
    os.makedirs(os.path.dirname(path))
    db = sqlite3.connect(path)
    db.execute('PRAGMA secure_delete = 0')
    db.execute('CREATE TABLE chat (_id INTEGER PRIMARY KEY, subject TEXT)')
    db.execute('CREATE TABLE person (_id INTEGER PRIMARY KEY, name TEXT)')
    db.execute('CREATE TABLE message (_id INTEGER PRIMARY KEY, chat_id INTEGER, person_id INTEGER, timestamp INTEGER, '
               'body TEXT, key_id TEXT UNIQUE)')
    db.execute("INSERT INTO chat VALUES (1, 'family')")
    db.executemany('INSERT INTO person VALUES (?, ?)', [(i, f'person name number {i}') for i in range(1, 30)])
    db.executemany('INSERT INTO message VALUES (?, 1, ?, ?, ?, ?)',
                   [(i, i % 29 + 1, 1700000000 + i, f'message body number {i} ' * 3, f'KEY{i:020d}') for i in range(1, 41)])
    db.commit()
    db.execute("UPDATE message SET body = 'edited' WHERE _id = 5")
    db.commit()
    db.execute('DELETE FROM message WHERE _id IN (10, 20)')
    db.execute('DELETE FROM person WHERE _id IN (3, 4)')
    db.commit()
    db.close()
    return path


class TestCarving(unittest.TestCase):
    def test_deleted_messages_only_once_with_the_query_rules(self):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as folder:
            path = build(folder)
            live = run([path])[1]
            with patch.object(carving, 'logfunc'):
                found, sources = carving.recovered(run, [path], live, Context())
            self.assertEqual(sorted(r[0] - 1700000000 for r, _, _ in found), [10, 20])
            self.assertTrue(all(r[1] == 'family' for r, _, _ in found))      # joined with the live chat table
            self.assertNotIn('edited', [r[2] for r, _, _ in found])
            self.assertTrue(all(level in carving.TIERS for _, level, _ in found))
            self.assertEqual(sources, [path])
            self.assertIn('msgstore.db', carving.note(found[0][1], path))
            # The deleted persons (a LEFT JOIN lookup) change live rows: never read as messages.
            self.assertEqual(len(found), 2)

    def test_unique_key_in_another_database_counts_as_present(self):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as folder:
            path = build(folder)
            other = os.path.join(folder, 'backup.db')
            db = sqlite3.connect(other)
            db.execute('CREATE TABLE message (_id INTEGER PRIMARY KEY, key_id TEXT UNIQUE)')
            db.execute("INSERT INTO message VALUES (99, ?)", (f'KEY{10:020d}',))
            db.commit()
            db.close()
            carving._CARVED.clear()  # pylint: disable=protected-access
            with patch.object(carving, 'logfunc'):
                found, _ = carving.recovered(run, [path], run([path])[1], Context(), others=[other])
            self.assertEqual([r[0] - 1700000000 for r, _, _ in found], [20])

    def test_write_ahead_log_edit_left_out_deletion_high(self):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as folder:
            path = os.path.join(folder, 'msgstore.db')
            db = sqlite3.connect(path)
            db.execute('PRAGMA journal_mode = WAL')
            db.execute('PRAGMA wal_autocheckpoint = 0')
            db.execute('CREATE TABLE chat (_id INTEGER PRIMARY KEY, subject TEXT)')
            db.execute('CREATE TABLE person (_id INTEGER PRIMARY KEY, name TEXT)')
            db.execute('CREATE TABLE message (_id INTEGER PRIMARY KEY, chat_id INTEGER, person_id INTEGER, '
                       'timestamp INTEGER, body TEXT, key_id TEXT UNIQUE)')
            db.execute("INSERT INTO chat VALUES (1, 'work')")
            db.executemany('INSERT INTO message VALUES (?, 1, NULL, ?, ?, ?)',
                           [(i, i, f'first {i}', f'K{i:020d}') for i in range(1, 11)])
            db.commit()
            db.execute("UPDATE message SET body = 'second' WHERE _id = 7")
            db.execute('DELETE FROM message WHERE _id = 8')
            db.commit()
            reader = sqlite3.connect(f'file:{path}?mode=ro', uri=True)
            reader.execute('SELECT count(*) FROM message').fetchone()  # keeps the log on disk past close()
            db.close()
            carving._CARVED.clear()  # pylint: disable=protected-access
            with patch.object(carving, 'logfunc'):
                found, _ = carving.recovered(run, [path], run([path])[1], Context())
            reader.close()
            self.assertEqual([(r[0], r[2], level) for r, level, _ in found], [(8, 'first 8', 'high')])

    def test_no_sqlite_no_rows(self):
        with tempfile.TemporaryDirectory() as folder:
            text = os.path.join(folder, 'msgstore.db')
            pathlib.Path(text).write_text('not a database', encoding='utf-8')
            self.assertEqual(carving.recovered(run, [text], [], Context()), ([], []))

    def test_working_copies_live_under_the_report(self):
        with tempfile.TemporaryDirectory() as folder, patch.object(carving, '_TEMP', []), \
                patch.object(carving.Context, 'get_output_params', return_value=types.SimpleNamespace(output_folder_base=folder)):
            self.assertEqual(os.path.dirname(carving.temp()), folder)

    def test_names_with_a_double_quote_are_carved(self):
        # invented table and column names holding '"', two invented rows: the deleted one comes back
        with tempfile.TemporaryDirectory() as folder:
            path = os.path.join(folder, 'q.db')
            with contextlib.closing(sqlite3.connect(path)) as db:
                db.execute('PRAGMA secure_delete = 0')
                db.execute('CREATE TABLE "no""te" (_id INTEGER PRIMARY KEY, "bo""dy" TEXT)')
                db.executemany('INSERT INTO "no""te" VALUES (?, ?)', [(1, 'first invented note'), (2, 'second invented note')])
                db.commit()
                db.execute('DELETE FROM "no""te" WHERE _id = 2')
                db.commit()
            found = carving.carve(path)
            self.assertIn(('no"te', 'second invented note'), [(r['table'], r['values'].get('bo"dy')) for r in found])


class TestWithOrigin(unittest.TestCase):
    def test_rows_the_artifact_recovered_are_not_repeated(self):
        headers = (('Time', 'datetime'), 'Body', 'Record Origin', 'Recovery Method')
        rows = [(1, 'live', 'Live', '', ''), (2, 'wal', 'Recovered', 'WAL committed states', '')]
        found = [((2, 'wal', 'Live', ''), 'high', 'db'), ((3, 'carved', 'Live', ''), 'medium', 'db')]
        self.assertEqual(carving.with_origin(headers, rows, found),
                         [((3, 'carved', 'Recovered', 'LEXIS carving'), 'medium', 'db')])

    def test_artifact_without_record_origin_unchanged(self):
        found = [((3, 'carved'), 'medium', 'db')]
        self.assertIs(carving.with_origin(('Time', 'Body'), [(3, 'carved', '')], found), found)


class TestLoader(unittest.TestCase):
    def test_message_artifacts_replaced_with_recovered(self):
        from scripts import plugin_loader  # pylint: disable=import-outside-toplevel
        with patch('builtins.print'):
            loader = plugin_loader.PluginLoader()
        specs = {spec.name: spec for spec in loader.plugins}
        carved = _load('LEXIS_Carved')
        self.assertIn('get_sms_mms', carved.__artifacts_v2__)
        self.assertNotIn('get_whatsapp_messages', carved.__artifacts_v2__)
        for key in carved.__artifacts_v2__:
            self.assertEqual(specs[key].module_name, 'LEXIS_Carved', key)
            paths = carved.__artifacts_v2__[key]['paths']   # a pattern of one character, '*', matches every file
            self.assertNotIsInstance(paths, str, key)
            self.assertTrue(all(len(p) > 1 for p in paths), key)
            name = carved.__artifacts_v2__[key]['name']
            if name.endswith((' - Recovered Chats', ' - Unattributed Carved Records')):
                self.assertNotIn('data_views', carved.__artifacts_v2__[key])
            elif key in carved._ALSO:  # pylint: disable=protected-access
                pass   # carved tables that are not chats (Instagram calls and threads)
            else:
                self.assertIn('conversation', carved.__artifacts_v2__[key]['data_views'])
        names = [info['name'] for info in carved.__artifacts_v2__.values()]
        self.assertEqual(len(names), len(set(names)))
        self.assertIn('SMS & MMS - Unattributed Carved Records', names)


CHATS = '''SELECT m.timestamp, c.subject, m.body, m.key_id FROM message m
           {join} chat c ON c._id = m.chat_id ORDER BY m.timestamp'''


def chat_run(join):
    def run_chats(files):
        rows = []
        for f in files:
            if os.path.basename(f) == 'chats.db':
                with contextlib.closing(sqlite3.connect(f'file:{f}?mode=ro', uri=True)) as db:
                    rows += db.execute(CHATS.format(join=join)).fetchall()
        return ('Time', 'Chat', 'Body', 'Key'), rows, '\n'.join(files)
    return run_chats


def build_chats(folder):
    """Chat 2 (the even messages) deleted with ten of its twenty messages; the other ten are still live."""
    path = os.path.join(folder, 'chats.db')
    db = sqlite3.connect(path)
    db.execute('PRAGMA secure_delete = 0')
    db.execute('CREATE TABLE chat (_id INTEGER PRIMARY KEY, subject TEXT)')
    db.execute('CREATE TABLE message (_id INTEGER PRIMARY KEY, chat_id INTEGER, timestamp INTEGER, body TEXT, '
               'key_id TEXT UNIQUE)')
    db.executemany('INSERT INTO chat VALUES (?, ?)', [(1, 'the first chat of the case'), (2, 'the second chat of the case')])
    db.executemany('INSERT INTO message VALUES (?, ?, ?, ?, ?)',
                   [(i, 2 - i % 2, i, f'message body number {i} ' * 3, f'KEY{i:020d}') for i in range(1, 41)])
    db.commit()
    db.execute('DELETE FROM chat WHERE _id = 2')
    db.execute('DELETE FROM message WHERE _id % 4 = 2')
    db.commit()
    db.close()
    return path


DELETED, LIVE = list(range(2, 41, 4)), list(range(4, 41, 4))


def _recover(path, run_records, **kwargs):
    carving._CARVED.clear()  # pylint: disable=protected-access
    with patch.object(carving, 'logfunc'):
        return carving.recovered(run_records, [path], run_records([path])[1], Context(), **kwargs)


def _folder(test):
    folder = tempfile.mkdtemp()
    test.addCleanup(shutil.rmtree, folder, True)
    return folder


class TestChats(unittest.TestCase):
    def test_deleted_chat_comes_back_with_its_messages_inner_join(self):
        path = build_chats(_folder(self))
        result = _recover(path, chat_run('JOIN'), chat_tables=('chat',))
        deleted = sorted((f for f in result[0] if f.status == 'Deleted'), key=lambda f: f[0][0])
        self.assertEqual([f[0][0] for f in deleted], DELETED)
        self.assertTrue(all(f[0][1] == 'the second chat of the case' for f in deleted))
        self.assertTrue(all({t for t, _ in f.tables} == {'chat', 'message'} for f in deleted))
        self.assertEqual({carving.chat_state(f.tables, ('chat',), False) for f in deleted}, {'No'})
        # the live messages of the deleted chat: in the active database, their chat carved
        chat_deleted = [f for f in result[0] if f.status == 'Chat deleted']
        self.assertEqual(sorted(f[0][0] for f in chat_deleted), LIVE)
        self.assertTrue(all([t for t, _ in f.tables] == ['chat'] for f in chat_deleted))
        self.assertIn('Message in the active database; its chat carved from chats.db, table chat',
                      carving.note(chat_deleted[0][1], path, chat_deleted[0].tables, 'Chat deleted'))
        self.assertEqual([(c['table'], c['record']['values']['subject'], c['messages']) for c in result.chats],
                         [('chat', 'the second chat of the case', 20)])

    def test_deleted_chat_comes_back_with_its_messages_left_join(self):
        result = _recover(build_chats(_folder(self)), chat_run('LEFT JOIN'), chat_tables=('chat',))
        self.assertEqual(sorted(f[0][0] for f in result[0]), DELETED)   # live rows never enriched
        self.assertTrue(all(f[0][1] == 'the second chat of the case' and f.status == 'Deleted' for f in result[0]))
        self.assertEqual({carving.chat_state(f.tables, ('chat',), False) for f in result[0]}, {'No'})
        self.assertEqual([c['messages'] for c in result.chats], [10])

    def test_without_chat_tables_no_chat_records(self):
        result = _recover(build_chats(_folder(self)), chat_run('JOIN'))
        self.assertEqual(result.chats, [])
        self.assertTrue(all(f.status == 'Deleted' for f in result[0]))


IDS = 'SELECT _id, status, body, key_id FROM message ORDER BY _id'
NAMES = ['ID', 'Status', 'Body', 'Key']


def id_run(files):
    rows = []
    for f in files:
        if os.path.basename(f) == 'ids.db':
            with contextlib.closing(sqlite3.connect(f'file:{f}?mode=ro', uri=True)) as db:
                rows += db.execute(IDS).fetchall()
    return tuple(NAMES), rows, '\n'.join(files)


def build_ids(test, autoincrement=False, unique=False):
    """In the write-ahead log: row 5 deleted and its row id given to another message; row 3 edited;
    row 4 only its status. The older page versions keep the row ids."""
    path = os.path.join(_folder(test), 'ids.db')
    db = sqlite3.connect(path)
    db.execute('PRAGMA journal_mode = WAL')
    db.execute('PRAGMA wal_autocheckpoint = 0')
    db.execute(f'CREATE TABLE message (_id INTEGER PRIMARY KEY{" AUTOINCREMENT" if autoincrement else ""}, '
               f'status INTEGER, body TEXT, key_id TEXT{" UNIQUE" if unique else ""})')
    db.executemany('INSERT INTO message VALUES (?, 0, ?, ?)', [(i, f'original body {i} ' * 4, f'K{i:04d}') for i in range(1, 11)])
    db.commit()
    db.execute('DELETE FROM message WHERE _id = 5')
    db.execute("INSERT INTO message VALUES (5, 0, ?, 'K9999')", ('a much longer new message under the old row id ' * 5,))
    db.execute('UPDATE message SET body = ? WHERE _id = 3', ('the edited text of message three ' * 4,))
    db.execute('UPDATE message SET status = 1 WHERE _id = 4')
    db.commit()
    reader = sqlite3.connect(f'file:{path}?mode=ro', uri=True)
    reader.execute('SELECT count(*) FROM message').fetchone()  # keeps the log on disk past close()
    test.addCleanup(reader.close)
    db.close()
    return path


class TestClassify(unittest.TestCase):
    IDENTITY = {'message': ('key_id',)}

    def test_reused_row_id_is_a_deleted_record_read_under_a_new_row_id(self):
        result = _recover(build_ids(self), id_run, identity=self.IDENTITY)
        reused = [f for f in result[0] if f[0][3] == 'K0005']
        self.assertEqual([f[1] for f in reused], ['reused'])
        self.assertLess(reused[0][0][0], 0)          # never joined through the newer row's id
        self.assertNotIn('K0003', [f[0][3] for f in result[0]])   # an edit is not a reuse

    def test_without_identity_or_with_autoincrement_a_live_row_id_is_an_edit(self):
        self.assertNotIn('K0005', [f[0][3] for f in _recover(build_ids(self), id_run)[0]])
        result = _recover(build_ids(self, True), id_run, identity=self.IDENTITY)
        self.assertNotIn('K0005', [f[0][3] for f in result[0]])

    def test_earlier_text_placed_status_only_change_no_entry(self):
        result = _recover(build_ids(self), id_run, identity=self.IDENTITY)
        edits = {key[0]: versions for key, versions in result.edits.items()}
        self.assertRegex(carving.history(NAMES, edits[3]), r'^Earlier Body \(WAL frame \d+ page 2, older page version, reliability high, [^)]*\): ' + 'original body 3 ' * 4 + '$')
        self.assertNotIn(4, edits)
        self.assertNotIn(5, edits)    # reused, not an earlier version

    def test_earlier_text_of_a_row_with_a_unique_key_placed(self):
        result = _recover(build_ids(self, unique=True), id_run, identity=self.IDENTITY)
        edits = {key[0]: versions for key, versions in result.edits.items()}
        self.assertRegex(carving.history(NAMES, edits[3]), r'^Earlier Body \(WAL frame \d+ page 2, older page version, reliability high, [^)]*\): ' + 'original body 3 ' * 4 + '$')
        self.assertEqual([f[0][3] for f in result[0]], ['K0005'])   # the reused row id: still a deleted record

    def test_edit_history_only_for_the_edit_tables(self):
        self.assertEqual(_recover(build_ids(self), id_run, identity=self.IDENTITY, edit_tables=()).edits, {})

    def test_identity_column_is_never_an_earlier_text(self):
        """AUTOINCREMENT: row 5's older version (other key, other body) is an edit; only its body is an earlier text.
        A marker in the identity column would change the row the artifact's query returns (WhatsApp joins on
        key_id), so no earlier text of that row would be placed."""
        result = _recover(build_ids(self, True), id_run, identity=self.IDENTITY)
        edits = {key[0]: versions for key, versions in result.edits.items()}
        self.assertRegex(carving.history(NAMES, edits[5]), r'^Earlier Body \([^)]*\): ' + 'original body 5 ' * 4 + '$')


def rec(table, rowid, values, **extra):
    return {'table': table, 'rowid': rowid, 'values': values, 'origin': 'main', 'page': 2, 'offset': 100,
            'kind': 'free space', 'truncated': False, 'attributed': 'schema', **extra}


class TestCraftedRecords(unittest.TestCase):
    """Records as the carver returns them, to test the rules on their own."""

    def recover(self, records, identity=None):
        path = os.path.join(_folder(self), 'ids.db')
        db = sqlite3.connect(path)
        db.execute('CREATE TABLE message (_id INTEGER PRIMARY KEY, status INTEGER NOT NULL, body TEXT, key_id TEXT)')
        db.executemany('INSERT INTO message VALUES (?, 0, ?, ?)', [(i, f'body {i}', f'K{i:04d}') for i in range(1, 4)])
        db.commit()
        db.close()
        with patch.object(carving, 'carve', return_value=records):
            return _recover(path, id_run, identity=identity)

    def test_not_null_violator_goes_to_unattributed(self):
        result = self.recover([rec('message', 7, {'_id': 7, 'status': None, 'body': 'x', 'key_id': 'K7'})])
        self.assertEqual(result[0], [])
        self.assertEqual([(u['candidates'], u['reason']) for u in result.unattributed],
                         [(['message'], 'NULL in the NOT NULL column status')])

    def test_freelist_records_attributed_or_unattributed(self):
        result = self.recover([
            rec('message', 2, {'_id': 2, 'status': 0, 'body': 'older text of 2', 'key_id': 'K0002'},
                kind='freelist page', attributed='shape', candidates=['message']),
            rec(None, None, [None, 0, 'two tables', 'K8'], kind='freelist page', attributed=None,
                candidates=['message', 'other'])], identity={'message': ('key_id',)})
        self.assertEqual([(f[0][2], f[1]) for f in result[0]], [('older text of 2', 'freelist')])  # never an edit
        self.assertLess(result[0][0][0][0], 0)
        self.assertEqual(result.edits, {})
        self.assertEqual([u['candidates'] for u in result.unattributed], [['message', 'other']])

    def test_records_with_and_without_row_id_both_inserted(self):
        result = self.recover([rec('message', None, {'_id': None, 'status': 0, 'body': 'lost id', 'key_id': 'K8'}),
                               rec('message', 4, {'_id': 4, 'status': 0, 'body': 'kept id', 'key_id': 'K9'})])
        self.assertEqual(sorted(f[0][2] for f in result[0]), ['kept id', 'lost id'])
        self.assertEqual([f[0][0] for f in result[0] if f[0][2] == 'kept id'], [4])

    def test_row_id_lost_matching_one_live_identity_is_an_edit(self):
        result = self.recover([rec('message', None, {'_id': None, 'status': 0, 'body': 'old body 1', 'key_id': 'K0001'})],
                              identity={'message': ('key_id',)})
        self.assertEqual(result[0], [])
        self.assertEqual([carving.history(NAMES, v) for v in result.edits.values()],
                         [f"Earlier Body (main page 2, free space, reliability {carving.TIERS['low']}): old body 1"])

    def test_records_the_artifact_fails_on_are_unattributed_the_others_read(self):
        """An artifact that fails on one carved record (len() of a NULL blob, as Discord's KV storage did)
        still gets the other records of the same tier; the failing one is listed with the reason."""
        def strict_run(files):
            headers, rows, source = id_run(files)
            return headers, [r[:2] + (len(r[2]) and r[2],) + r[3:] for r in rows], source   # TypeError on NULL

        path = os.path.join(_folder(self), 'ids.db')
        db = sqlite3.connect(path)
        db.execute('CREATE TABLE message (_id INTEGER PRIMARY KEY, status INTEGER NOT NULL, body TEXT, key_id TEXT)')
        db.execute("INSERT INTO message VALUES (1, 0, 'body 1', 'K0001')")
        db.commit()
        db.close()
        records = [rec('message', i, {'_id': i, 'status': 0, 'body': None if i == 6 else f'carved {i}', 'key_id': f'K{i}'})
                   for i in range(4, 9)]
        with patch.object(carving, 'carve', return_value=records):
            result = _recover(path, strict_run)
        self.assertEqual(sorted(f[0][2] for f in result[0]), ['carved 4', 'carved 5', 'carved 7', 'carved 8'])
        self.assertEqual([(u['rowid'], u['candidates'], u['reason']) for u in result.unattributed],
                         [(6, ['message'], 'the artifact fails reading this record as a row of message')])
        self.assertEqual(len(carving.classify(path).deleted['message']), 5)   # the cache other artifacts read: unchanged

    def test_note_names_every_table(self):
        text = carving.note('medium', '/x/chats.db', (('message', 'high'), ('chat', 'medium')))
        self.assertIn('table message, reliability high', text)
        self.assertIn('table chat, reliability medium', text)


class TestColumns(unittest.TestCase):
    """The columns the modules write (marked, unattributed, chat_rows)."""

    def test_live_rows_get_their_edit_history_and_carved_rows_their_marks(self):
        path = build_ids(self)
        result = _recover(path, id_run, identity={'message': ('key_id',)})
        headers, rows = carving.marked(NAMES, id_run([path])[1], result[0], result.edits)
        self.assertEqual(headers[-5:], carving.RECOVERY)
        self.assertEqual([r[-5:-1] for r in rows if r[0] == 3], [('', '', '', '')])
        self.assertRegex(next(r[-1] for r in rows if r[0] == 3), r'^Earlier Body \(WAL frame \d+ page 2, older page version, reliability high, [^)]*\): ' + 'original body 3 ' * 4 + '$')
        self.assertEqual([r[-1] for r in rows if r[0] == 4], [''])
        carved = [r for r in rows if r[3] == 'K0005']
        self.assertEqual([r[-4:] for r in carved], [('Deleted', 'carving', '', '')])
        self.assertIn(carving.TIERS['reused'], carved[0][-5])

    def test_chat_in_active_database_only_with_chat_cells(self):
        result = _recover(build_chats(_folder(self)), chat_run('JOIN'), chat_tables=('chat',))
        _, rows = carving.marked(('Time', 'Chat', 'Body', 'Key'), [], result[0], {}, ('chat',), ('Chat',))
        self.assertEqual({(r[-4], r[-2]) for r in rows}, {('Deleted', 'No'), ('Chat deleted', 'No')})
        _, rows = carving.marked(('Time', 'Chat', 'Body', 'Key'), [], result[0], {}, ('chat',))
        self.assertEqual({r[-2] for r in rows}, {''})

    def test_recovered_chat_rows(self):
        path = build_chats(_folder(self))
        result = _recover(path, chat_run('JOIN'), chat_tables=('chat',))
        rows = carving.chat_rows(result.chats, {'chat': ('_id', 'subject')})
        self.assertEqual([(r[1], r[7], r[8]) for r in rows], [('the second chat of the case', 20, 'chats.db')])
        self.assertEqual(len(rows[0]), len(carving.CHATS))

    def test_unattributed_rows(self):
        record = rec(None, None, [None, 0, 'two tables'], kind='freelist page', attributed=None, tier='freelist',
                     candidates=['message', 'other'], reason='freelist page: fits more than one table')
        rows = carving.unattributed('data/com.app/databases/ids.db', [record])
        self.assertEqual(rows, [('data/com.app/databases/ids.db', 'message, other', 'freelist page: fits more than one table', 'main, freelist page',
                                 2, 100, None, "0: None; 1: 0; 2: 'two tables'", carving._AMBIGUOUS)])  # pylint: disable=protected-access
        self.assertEqual(len(rows[0]), len(carving.UNATTRIBUTED))

    def test_databases_skips_sidecars_and_other_files(self):
        folder = _folder(self)
        path = build_chats(folder)
        other = os.path.join(folder, 'notes.txt')
        with open(other, 'w', encoding='utf-8') as handle:
            handle.write('not a database')
        self.assertEqual(carving.databases([path, path + '-wal', other, path]), [path])


class FilesContext(Context):
    def __init__(self, files):
        self.files = files

    def get_files_found(self):
        return self.files


class TestCarvedModule(unittest.TestCase):
    def test_rows_marked_recovered_chats_and_unattributed_artifacts(self):
        carved = _load('LEXIS_Carved')
        context = FilesContext([build_chats(_folder(self))])

        def lexis_test_chats(context):
            return chat_run('JOIN')([str(f) for f in context.get_files_found()])
        func = lambda context: None  # pylint: disable=unnecessary-lambda-assignment
        func.__name__, func.__wrapped__ = 'lexis_test_chats', lexis_test_chats
        with patch.dict(carved._CHATS, {'lexis_test_chats': ({'chat': ('_id', 'subject')}, ('Chat',))}), \
                patch.object(carved.carving, 'logfunc'):  # pylint: disable=protected-access
            headers, rows, _ = carved._with_recovered(func, context)  # pylint: disable=protected-access
            chats = carved._recovered_chats(func, 'x').__wrapped__(context)  # pylint: disable=protected-access
            unattributed = carved._unattributed('y').__wrapped__(context)  # pylint: disable=protected-access
        self.assertEqual(headers[-5:], carving.RECOVERY)
        self.assertEqual(collections.Counter((r[-4], r[-2]) for r in rows),
                         {('', ''): 20, ('Deleted', 'No'): 10, ('Chat deleted', 'No'): 10})
        self.assertEqual([r[1] for r in chats[1]], ['the second chat of the case'])
        self.assertEqual(unattributed[1], [])


class TestKnownLimit(unittest.TestCase):
    def test_rowid_lost_chat_does_not_join(self):
        """A chat record without its row id is read under a new one: its messages cannot join it."""
        path = build_chats(_folder(self))
        with patch.object(carving, 'carve', return_value=[rec('chat', None, {'_id': None, 'subject': 'the second chat'})]):
            result = _recover(path, chat_run('JOIN'), chat_tables=('chat',))
        self.assertEqual(result[0], [])
        self.assertEqual([c['messages'] for c in result.chats], [0])
        self.assertIn('row id was lost', carving.KNOWN_LIMIT)


if __name__ == '__main__':
    unittest.main()
