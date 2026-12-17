"""LEXIS_GoogleWalletTapAndPay: the payment methods cache decoded without a schema, synced cards, transactions and
taps of three tables, stored value transactions, Smart Tap history and passes; a store named after its account, one
store per Android user, an older schema, deleted taps carved."""
import inspect
import json
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_GoogleWalletTapAndPay as wallet  # pylint: disable=wrong-import-position
# the patched public module's names reach the shim at import (lexis_common.extend)
# pylint: disable=no-member

PKG = 'com.google.android.apps.walletnfcrel'
NAME = 'feedface' * 4 + '_tapandpay.db'
BASE = 1_784_721_600_000
CACHE = b'\x0a\x04Visa\x12\x04' + b'4321' + b'\x18\x05'
SCHEMA = (
    'CREATE TABLE keys_values (key TEXT PRIMARY KEY, value BLOB)',
    'CREATE TABLE synced_payment_cards (_id INTEGER PRIMARY KEY AUTOINCREMENT, payment_card_id TEXT DEFAULT NULL, '
    'last_sync_time INTEGER DEFAULT 0, last_sync_token_last_digits TEXT, sync_card_at_next_chance INTEGER DEFAULT 0)',
    'CREATE TABLE google_pay_transactions (transaction_id text PRIMARY KEY, timestamp_ms integer NOT NULL, hash '
    'integer NOT NULL, proto blob NOT NULL,user_action_required integer NOT NULL, transaction_display_status integer '
    'NOT NULL, type_specific_details_indicator integer, user_visible_id text, se_card_id TEXT DEFAULT NULL, '
    'se_transaction_id INT)',
    'CREATE TABLE transactions (_id INTEGER PRIMARY KEY AUTOINCREMENT, transaction_id TEXT DEFAULT NULL, '
    'payment_card_id TEXT DEFAULT NULL, sort_key INTEGER DEFAULT 0, hash INTEGER DEFAULT 0, proto BLOB DEFAULT NULL)',
    'CREATE TABLE nfc_taps (tap_id text primary key, payment_card_id text not null, sort_key int not null, proto blob '
    'not null)',
    'CREATE TABLE "se_transactions" (_id INTEGER PRIMARY KEY AUTOINCREMENT, card_id TEXT DEFAULT NULL, transaction_id '
    'INTEGER DEFAULT 0, transaction_time_ms INTEGER DEFAULT 0, amount INTEGER DEFAULT 0, currency TEXT DEFAULT NULL, '
    'type INTEGER DEFAULT 0, upload_pending INTEGER DEFAULT 1, remaining_balance INTEGER DEFAULT 0, additional_data '
    'BLOB DEFAULT NULL, UNIQUE (card_id,transaction_id,type))',
    'CREATE TABLE smart_tap_history (_id INTEGER PRIMARY KEY AUTOINCREMENT, valuable_id TEXT DEFAULT NULL, service_id '
    'TEXT DEFAULT NULL, tap_id BLOB DEFAULT NULL, merchant_id INTEGER DEFAULT 0, merchant_name TEXT DEFAULT NULL, '
    'terminal_id BLOB DEFAULT NULL, location_id BLOB DEFAULT NULL, tap_time_millis INTEGER DEFAULT 0, '
    'transaction_counter INTEGER DEFAULT 0)',
    'CREATE TABLE valuables (_id INTEGER PRIMARY KEY AUTOINCREMENT, valuable_id TEXT DEFAULT NULL UNIQUE, category_id '
    'INTEGER DEFAULT 0, vertical_id INTEGER DEFAULT 0, sort_key TEXT DEFAULT NULL, class_id TEXT DEFAULT NULL, '
    'transaction_counter INTEGER DEFAULT 0, last_transaction_sync_epoch_time_millis INTEGER DEFAULT 0, hash INTEGER '
    'DEFAULT 0, proto BLOB DEFAULT NULL, external_object_id TEXT, grouping_id TEXT)',
    'CREATE TABLE loyalty_transactions (_id INTEGER PRIMARY KEY AUTOINCREMENT, transaction_id TEXT DEFAULT NULL, '
    'loyalty_id TEXT DEFAULT NULL, sort_key INTEGER DEFAULT 0, hash INTEGER DEFAULT 0, proto BLOB DEFAULT NULL)',
)
OLD_PAY = ('CREATE TABLE google_pay_transactions (transaction_id text PRIMARY KEY, timestamp_ms integer NOT NULL, '
           'proto blob NOT NULL, transaction_display_status integer NOT NULL)')


def store(folder, taps, deleted=(), schema=SCHEMA):
    folder.mkdir(parents=True)
    db = sqlite3.connect(folder / NAME)
    db.execute('PRAGMA secure_delete = OFF')
    for create in schema:
        db.execute(create)
    db.execute("INSERT INTO keys_values VALUES ('payment_methods_cache_data', ?)", (CACHE,))
    db.execute("INSERT INTO keys_values VALUES ('place_notification_source', x'')")
    db.executemany('INSERT INTO nfc_taps VALUES (?, ?, ?, ?)',
                   [(f'tap-{i}-' + 'z' * 40, 'card-one', i, CACHE) for i in taps])
    if len(schema) > 3:
        db.execute("INSERT INTO synced_payment_cards (payment_card_id, last_sync_time, last_sync_token_last_digits) "
                   "VALUES ('card-one', ?, '9876')", (BASE,))
        db.execute("INSERT INTO google_pay_transactions VALUES ('tx-1', ?, 7, ?, 0, 3, NULL, 'V-1', 'se-1', 4)",
                   (BASE, CACHE))
        db.execute("INSERT INTO se_transactions (card_id, transaction_id, transaction_time_ms, amount, currency, type, "
                   "remaining_balance) VALUES ('se-1', 4, ?, 250, 'EUR', 2, 1000)", (BASE,))
        db.execute("INSERT INTO smart_tap_history (valuable_id, merchant_name, tap_id, tap_time_millis) "
                   "VALUES ('pass-1', 'Example Cafe', x'0a0b', ?)", (BASE,))
        db.execute("INSERT INTO valuables (valuable_id, class_id, category_id, proto) VALUES ('pass-1', 'cls', 3, ?)",
                   (CACHE,))
        db.execute("INSERT INTO loyalty_transactions (transaction_id, loyalty_id, sort_key, proto) "
                   "VALUES ('ltx-1', 'pass-1', 9, ?)", (CACHE,))
    for i in deleted:
        db.execute('DELETE FROM nfc_taps WHERE sort_key = ?', (i,))
    db.commit()
    db.close()


class Seeker:
    def __init__(self, root):
        self.root = root

    def search(self, pattern):
        return [str(p) for p in self.root.rglob('*')
                if p.is_file() and pathlib.PurePath(str(p).replace('\\', '/')).match(pattern)]


class Context:
    def __init__(self, root):
        self.root = root
        self.found = sorted(str(p) for p in root.rglob('*.db'))

    def get_files_found(self):
        return self.found

    def get_seeker(self):
        return Seeker(self.root)

    @staticmethod
    def get_relative_path(path):
        return path


def run(root, key):
    headers, rows, _ = getattr(wallet, key).__wrapped__(Context(root))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    return [dict(zip(names, r)) for r in rows]


class TestDecoded(unittest.TestCase):
    def test_blob(self):
        found = json.loads(wallet.decoded(CACHE))
        self.assertEqual(sorted(found), ['1', '2', '3'])
        self.assertEqual((found['1'], found['2'], found['3']), ('Visa', '4321', 5))
        self.assertEqual(json.loads(wallet.decoded(b'\x0a\x02\xff\x00'))['1'], 'ff00')
        self.assertEqual(wallet.decoded(b''), '')
        self.assertTrue(wallet.decoded(b'\x0f\x01').startswith('not decoded: '))


class TestWalletArtifacts(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)
        self.folder = self.root / f'data/data/{PKG}/databases'

    def test_rows(self):
        store(self.folder, [1])
        cache = run(self.root, 'google_wallet_payment_methods')
        self.assertEqual([r['Size (bytes)'] for r in cache], [len(CACHE)])
        card = run(self.root, 'google_wallet_synced_cards')[0]
        self.assertEqual((card['Token Last Digits (as stored)'], card['Last Sync'].year), ('9876', 2026))
        moves = {r['Source Table']: r for r in run(self.root, 'google_wallet_transactions')}
        self.assertEqual(sorted(moves), ['google_pay_transactions', 'loyalty_transactions', 'nfc_taps'])
        pay = moves['google_pay_transactions']
        self.assertEqual((pay['Time'].year, pay['Card or Pass ID'], moves['nfc_taps']['Time'],
                          moves['nfc_taps']['Sort Key (as stored)']), (2026, 'se-1', '', 1))
        self.assertEqual((moves['loyalty_transactions']['Card or Pass ID'],
                          moves['loyalty_transactions']['Transaction or Tap ID']), ('pass-1', 'ltx-1'))
        value = run(self.root, 'google_wallet_stored_value_transactions')[0]
        self.assertEqual((value['Amount (as stored)'], value['Currency'], value['Remaining Balance (as stored)']),
                         (250, 'EUR', 1000))
        tap = run(self.root, 'google_wallet_smart_taps')[0]
        self.assertEqual((tap['Merchant Name'], tap['Tap ID (hex)'], tap['Pass ID']),
                         ('Example Cafe', '0a0b', 'pass-1'))
        valuable = run(self.root, 'google_wallet_passes')[0]
        self.assertEqual((valuable['Pass ID'], valuable['Category (as stored)']), ('pass-1', 3))
        self.assertIn('"3": 5', valuable['Decoded (as stored)'])

    def test_public_columns_first(self):
        # the extension keeps the public module's columns, in its order and with its values, then Source File
        from scripts.artifacts import googleWalletTapAndPay  # pylint: disable=import-outside-toplevel
        store(self.folder, [1])
        for key in googleWalletTapAndPay.__artifacts_v2__:
            pub_headers, pub_rows, _ = getattr(googleWalletTapAndPay, key).__wrapped__(Context(self.root))
            headers, rows, _ = getattr(wallet, key).__wrapped__(Context(self.root))
            width = len(pub_headers)
            self.assertEqual(tuple(headers[:width]), tuple(pub_headers), key)
            self.assertEqual([tuple(r[:width]) for r in rows], [tuple(r) for r in pub_rows], key)
            self.assertEqual(headers[width], 'Source File', key)
            self.assertIn('Record Status', headers[width:], key)

    def test_wrapper_finds_the_entry_and_file(self):
        for key in wallet.__artifacts_v2__:
            func = getattr(wallet, key).__wrapped__
            self.assertIn(key, func.__globals__['__artifacts_v2__'])
            self.assertEqual(inspect.getfile(func), wallet.__file__)

    def test_one_store_per_android_user(self):
        store(self.folder, [1, 2])
        shutil.copytree(self.root / f'data/data/{PKG}', self.root / f'data/user/0/{PKG}')
        store(self.root / f'data/user/10/{PKG}/databases', [1])
        taps = [r for r in run(self.root, 'google_wallet_transactions') if r['Source Table'] == 'nfc_taps']
        self.assertEqual(len(taps), 2 + 1)

    def test_older_schema(self):
        store(self.folder, [1], schema=SCHEMA[:1] + SCHEMA[4:5])
        self.assertEqual(len(run(self.root, 'google_wallet_transactions')), 1)
        self.assertEqual(run(self.root, 'google_wallet_smart_taps'), [])

    def test_older_transaction_table_lacking_columns(self):
        store(self.folder, [1], schema=SCHEMA[:1] + (OLD_PAY,) + SCHEMA[4:5])
        db = sqlite3.connect(self.folder / NAME)
        db.execute("INSERT INTO google_pay_transactions VALUES ('tx-1', ?, ?, 3)", (BASE, CACHE))
        db.commit()
        db.close()
        moves = {r['Source Table']: r for r in run(self.root, 'google_wallet_transactions')}
        self.assertEqual(sorted(moves), ['google_pay_transactions', 'nfc_taps'])
        self.assertEqual((moves['google_pay_transactions']['Card or Pass ID'],
                          moves['google_pay_transactions']['Display Status (as stored)']), ('', 3))

    def test_deleted_tap_carved(self):
        store(self.folder, [1, 2, 3], deleted=[2])
        carved = [r for r in run(self.root, 'google_wallet_transactions') if r['Record Status'] == 'Deleted']
        self.assertEqual([r['Transaction or Tap ID'] for r in carved], ['tap-2-' + 'z' * 40])


if __name__ == '__main__':
    unittest.main()
