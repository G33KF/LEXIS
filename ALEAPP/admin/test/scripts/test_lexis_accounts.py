"""lexis_accounts (spec 2026-11-09 multi-account, section B): an artifact whose databases carry two or more
account IDs in their paths is split per account only when the rows per account are exactly the whole run's.
Identical in ALEAPP (admin/test/scripts) and iLEAPP (admin/scripts). Synthetic trees only (tier 3)."""
import contextlib
import inspect
import pathlib
import sqlite3
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT = next(p for p in pathlib.Path(__file__).resolve().parents if (p / 'scripts' / 'plugin_loader.py').exists())
sys.path.insert(0, str(ROOT))

from scripts import plugin_loader  # noqa: E402  pylint: disable=wrong-import-position
from scripts.context import Context  # noqa: E402  pylint: disable=wrong-import-position
from scripts.ilapfuncs import artifact_processor  # noqa: E402  pylint: disable=wrong-import-position
from scripts.lexis_artifacts import lexis_accounts as accounts  # noqa: E402  pylint: disable=wrong-import-position

ORCA = 'data/data/com.facebook.orca/databases'
TG = 'data/data/org.telegram.messenger'


def _db(root, relative, texts):
    path = root / relative
    path.parent.mkdir(parents=True, exist_ok=True)
    with contextlib.closing(sqlite3.connect(path)) as db:
        db.execute('CREATE TABLE messages (text)')
        db.executemany('INSERT INTO messages VALUES (?)', [(t,) for t in texts])
        db.commit()
    return str(path)


def _messages(context):
    """An artifact reading every database it is given, one row per message."""
    rows = []
    for path in context.get_files_found():
        if path.endswith('contacts.db'):
            continue
        with contextlib.closing(sqlite3.connect(path)) as db:
            rows += [(text,) for (text,) in db.execute('SELECT text FROM messages')]
    return ('Message',), rows, '\n'.join(context.get_files_found())


def _joined(context):
    """An artifact joining each message to a shared database: no message is complete without it."""
    files = context.get_files_found()
    shared = [p for p in files if p.endswith('contacts.db')]
    if not shared:
        return ('Message', 'Contact'), [], ''
    rows = []
    for path in files:
        if path not in shared:
            with contextlib.closing(sqlite3.connect(path)) as db:
                rows += [(text, 'shared') for (text,) in db.execute('SELECT text FROM messages')]
    return ('Message', 'Contact'), rows, '\n'.join(files)


class Tree(unittest.TestCase):
    def setUp(self):
        self._folder = tempfile.TemporaryDirectory()   # pylint: disable=consider-using-with
        self.root = pathlib.Path(self._folder.name)
        self.a = _db(self.root, f'{ORCA}/msys_database_111111', ['a1', 'a2'])
        self.b = _db(self.root, f'{ORCA}/msys_database_222222', ['b1', 'b2', 'b3'])
        self.addCleanup(self._folder.cleanup)

    def run_split(self, inner, files):
        Context.set_files_found(files)
        with patch.object(accounts, 'logfunc') as log:
            result = accounts.split(inner, Context)
        self.assertEqual(Context.get_files_found(), files)   # restored after the runs per account
        return result, [c.args[0] for c in log.call_args_list]


class TestSplit(Tree):
    def test_two_accounts_are_split_and_the_total_is_kept(self):
        files = [self.a, self.b]
        Context.set_files_found(files)
        whole = _messages(Context)
        (headers, rows, source), log = self.run_split(_messages, files)
        self.assertEqual(headers, ('Message', 'Account ID', 'Account Source'))
        self.assertEqual([r[:1] for r in rows], whole[1])   # the whole run's rows, in its order
        self.assertEqual(source, whole[2])
        self.assertEqual({r[0]: r[1] for r in rows}, {'a1': '111111', 'a2': '111111', 'b1': '222222',
                                                      'b2': '222222', 'b3': '222222'})
        self.assertEqual({r[2] for r in rows}, {'Path databases/msys_database_<ID> (Facebook user ID)'})
        self.assertEqual(log, ['Accounts: split by account: 2 groups of rows (2, 3)'])

    def test_files_without_an_id_are_their_own_group(self):
        other = _db(self.root, f'{ORCA}/threads.db', ['n1'])
        (headers, rows, _), _ = self.run_split(_messages, [self.a, self.b, other])
        self.assertEqual(len(headers), 3)
        self.assertEqual([r[1:] for r in rows if r[0] == 'n1'], [('', '')])

    def test_one_account_under_two_spellings_is_one_id(self):
        user0 = _db(self.root, 'data/user/0/com.facebook.orca/databases/msys_database_111111', ['a1', 'a2'])
        self.assertEqual(accounts.account_of(self.a)[0], accounts.account_of(user0)[0])
        result, log = self.run_split(_messages, [self.a, user0])
        self.assertEqual(result[0], ('Message',))   # one ID: as today
        self.assertEqual(log, [])

    def test_a_decoy_app_gets_no_verified_label_and_adds_no_row(self):
        decoy = _db(self.root, 'data/data/com.decoy.app/databases/msys_database_333333', ['d1'])
        self.assertEqual(accounts.account_of(decoy)[1], 'Path token databases/msys_database_<ID> (not identified)')
        (_, rows, _), _ = self.run_split(_messages, [self.a, self.b, decoy])
        self.assertEqual(sorted(r[0] for r in rows), ['a1', 'a2', 'b1', 'b2', 'b3', 'd1'])

    def test_a_join_with_a_shared_database_is_not_split(self):
        shared = _db(self.root, f'{ORCA}/contacts.db', [])
        files = [self.a, self.b, shared]
        Context.set_files_found(files)
        whole = _joined(Context)
        result, log = self.run_split(_joined, files)
        self.assertEqual(result, whole)
        self.assertEqual(log, ['Accounts: not split by account: rows differ (0 vs 5)'])

    def test_an_artifact_with_an_account_column_is_left_intact(self):
        def inner(context):
            return ('Message', 'Account ID'), [(m, 'x') for (m,) in _messages(context)[1]], ''
        result, log = self.run_split(inner, [self.a, self.b])
        self.assertEqual(result[0], ('Message', 'Account ID'))
        self.assertEqual(len(result[1]), 5)
        self.assertEqual(log, [])

    def _per_database(self, context):
        """Like Telegram - Users: rows per cache4.db, with a Source File column only when several are read."""
        mains = [p for p in context.get_files_found() if p.endswith('cache4.db')]
        rows = []
        for path in mains:
            with contextlib.closing(sqlite3.connect(path)) as db:
                named = (str(pathlib.Path(path).relative_to(self.root)),) if len(mains) > 1 else ()
                rows += [(text,) + named for (text,) in db.execute('SELECT text FROM messages')]
        return ('Message',) + (('Source File',) if len(mains) > 1 else ()), rows, '\n'.join(mains)

    def _media(self, relative):
        path = self.root / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(b'\xff\xd8\xff')
        return str(path)

    def test_rows_naming_their_database_are_split_row_by_row(self):
        """Telegram slot 0 lives in files/, slot 1 in files/account1; media beside them belong to no account."""
        slot0 = _db(self.root, f'{TG}/files/cache4.db', ['t0a', 't0b'])
        slot1 = _db(self.root, f'{TG}/files/account1/cache4.db', ['t1'])
        files = [slot0, slot1, self._media(f'{TG}/cache/x.jpg')]
        (headers, rows, _), log = self.run_split(self._per_database, files)
        self.assertEqual(headers, ('Message', 'Source File', 'Account ID', 'Account Source'))
        self.assertEqual({r[0]: r[2] for r in rows}, {'t0a': '0', 't0b': '0', 't1': '1'})
        self.assertEqual(log, ['Accounts: split by account from the Source File column: 2 groups of rows (2, 1)'])

    def test_rows_naming_one_account_under_two_spellings_are_left_as_today(self):
        files = [_db(self.root, f'{TG}/files/cache4.db', ['t0']),
                 _db(self.root, 'data/user/0/org.telegram.messenger/files/cache4.db', ['t0']),
                 _db(self.root, f'{TG}/files/account1/cache4.db', [])]
        Context.set_files_found(files)
        whole = self._per_database(Context)
        result, log = self.run_split(self._per_database, files)
        self.assertEqual(result, whole)
        self.assertEqual(log, [])

    def test_an_error_of_the_layer_leaves_the_artifact_as_today(self):
        Context.set_files_found([self.a, self.b])
        whole = _messages(Context)
        with patch.object(accounts, 'account_of', side_effect=RuntimeError('boom')):
            result, log = self.run_split(_messages, [self.a, self.b])
        self.assertEqual(result, whole)
        self.assertEqual(log, ['Accounts: not split by account: RuntimeError: boom'])


class TestAccountOf(Tree):
    def test_files_outside_an_app_folder_have_no_account(self):
        for n in ('12345', '67890'):
            path = _db(self.root, f'log/thermal/thermal_trace-{n}.db', [])
            self.assertIsNone(accounts.account_of(path))

    def test_instants_are_not_accounts(self):
        for name in ('log_1699999999.db', 'log_1699999999123.db', 'cache_20231105.db', 'x_20231105101010.db'):
            self.assertIsNone(accounts.account_of(_db(self.root, f'data/data/com.x.app/databases/{name}', [])), name)

    def test_generic_token_needs_an_sqlite_file(self):
        path = self.root / 'data/data/com.x.app/files/tasks/123456/data.db'
        path.parent.mkdir(parents=True)
        path.write_bytes(b'not a database')
        self.assertIsNone(accounts.account_of(str(path)))
        sql = _db(self.root, 'data/data/com.x.app/files/tasks/654321/data.db', [])
        self.assertEqual(accounts.account_of(sql), ('654321', 'Path token files/tasks/<ID> (not identified)'))
        self.assertEqual(accounts.account_of(sql + '-wal')[0], '654321')

    def test_verified_patterns(self):
        cases = {
            'data/data/com.facebook.katana/app_mib_msys/v2/100012345/x.db': 'Facebook user ID',
            'data/data/com.facebook.orca/databases/ssus.100012345.threads_db2': 'Facebook user ID',
            'data/data/com.instagram.android/databases/direct_100012345.db': 'Instagram user ID',
            'data/data/com.zhiliaoapp.musically/databases/biz_2_100012345_im.db': 'TikTok uid',
            'data/data/org.telegram.messenger/files/account2/cache4.db': 'Telegram account slot, not an ID',
            'private/var/mobile/Containers/Shared/AppGroup/11111111-2222-3333-4444-555555555555/telegram-data/'
            'account-100012345/postbox/db/db_sqlite': 'Telegram account record ID, not the user ID',
            f'data/data/com.tencent.mm/MicroMsg/{"a" * 32}/EnMicroMsg.db':
                'WeChat account folder, md5 of mm and the uin',
            f'private/var/mobile/Containers/Data/Application/11111111-2222-3333-4444-555555555555/Documents/'
            f'{"b" * 32}/DB/MM.sqlite': 'WeChat account folder, MD5 of the account',
        }
        for path, what in cases.items():
            found = accounts.account_of(str(self.root / path))
            self.assertIsNotNone(found, path)
            self.assertTrue(found[1].endswith(f'({what})'), found[1])
            self.assertNotIn(found[0], found[1])   # the source names the place, not the ID

    def test_telegram_slots_without_and_with_a_folder(self):
        cases = {f'{TG}/files/cache4.db': '0', f'{TG}/files/cache4.db-wal': '0', f'{TG}/files/file_to_path.db': '0',
                 f'{TG}/shared_prefs/userconfing.xml': '0', f'{TG}/shared_prefs/userconfig2.xml': '2',
                 f'{TG}/files/account3/file_to_path.db': '3'}
        for path, slot in cases.items():
            found = accounts.account_of(str(self.root / path))
            self.assertEqual(found[0], slot, path)
            self.assertTrue(found[1].endswith('(Telegram account slot, not an ID)'), found[1])
            self.assertNotIn(slot, found[1])
        for path in (f'{TG}/files/other.db', f'{TG}/shared_prefs/mainconfig.xml', 'data/data/org.decoy/files/cache4.db'):
            self.assertIsNone(accounts.account_of(str(self.root / path)), path)


class TestWrap(unittest.TestCase):
    def test_the_artifact_keeps_its_name_module_file_and_globals(self):
        @artifact_processor
        def sample(context):
            return _messages(context)
        wrapped = accounts.wrap(sample, 'sample', {'name': 'Sample'})
        new = wrapped.__wrapped__
        self.assertIsNot(new, sample.__wrapped__)
        self.assertEqual((new.__name__, new.__module__), ('sample', __name__))
        self.assertEqual(inspect.getfile(new), inspect.getfile(sample.__wrapped__))
        self.assertIs(new.__globals__, sample.__wrapped__.__globals__)
        self.assertEqual(len(inspect.signature(new).parameters), 1)
        self.assertEqual(wrapped.artifact_info, {'name': 'Sample'})

    def test_a_module_set_apart_from_the_globals_is_kept(self):
        """The mister_skinnylegs copies are defined in a shared base and named after their LEXIS module."""
        def inner(context):
            return _messages(context)
        inner.__module__ = 'scripts.lexis_artifacts.LEXIS_Copy'
        new = accounts.wrap(artifact_processor(inner), 'inner', {}).__wrapped__
        self.assertEqual(new.__module__, 'scripts.lexis_artifacts.LEXIS_Copy')

    def test_four_parameter_artifacts_are_not_wrapped(self):
        @artifact_processor
        def old(files_found, report_folder, seeker, wrap_text):   # pylint: disable=unused-argument
            return (), [], ''
        self.assertIs(accounts.wrap(old, 'old', {}), old)

    def test_the_loader_wraps_every_one_parameter_artifact(self):
        with patch('builtins.print'):
            specs = list(plugin_loader.PluginLoader().plugins)
        inner = [s.method.__wrapped__ for s in specs if hasattr(s.method, '__wrapped__')]
        wrapped = [f for f in inner if f.__code__.co_freevars == ('go', 'inner')]
        self.assertGreater(len(wrapped), len(inner) * 0.8)
        for func in wrapped:
            self.assertEqual(func.__code__.co_filename, func.__closure__[1].cell_contents.__code__.co_filename)


if __name__ == '__main__':
    unittest.main()
