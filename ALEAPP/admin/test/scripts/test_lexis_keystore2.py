"""LEXIS_Keystore2: the public Keystore Key Entries and Keystore Legacy Store with the deleted records carved, the
legacy entries without the profile. Rows are constructed (invented aliases and uids)."""
import inspect
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_Keystore2 as ks  # pylint: disable=wrong-import-position

SCHEMA = ('CREATE TABLE keyentry (id INTEGER UNIQUE, key_type INTEGER, domain INTEGER, namespace INTEGER, '
          'alias BLOB, state INTEGER, km_uuid BLOB)',
          'CREATE TABLE keymetadata (keyentryid INTEGER, tag INTEGER, data ANY, UNIQUE (keyentryid, tag))',
          'CREATE TABLE "grant" (id INTEGER UNIQUE, grantee INTEGER, keyentryid INTEGER, access_vector INTEGER)',
          'CREATE TABLE blobentry (id INTEGER PRIMARY KEY, subcomponent_type INTEGER, keyentryid INTEGER, blob BLOB)')
VPN = 'CREATE TABLE profiles (owner INTEGER, alias BLOB, profile BLOB, UNIQUE(owner, alias))'
CREATED = 1_700_000_000_000
ALIAS = 'example_alias_' + 'k' * 30 + '_'


def store(folder, name, schema, statements):
    folder.mkdir(parents=True, exist_ok=True)
    db = sqlite3.connect(folder / name)
    db.execute('PRAGMA secure_delete = OFF')
    for sql in schema + tuple(statements):
        db.execute(sql)
    db.commit()
    db.close()


def keys(count, deleted=()):
    rows = []
    for i in range(1, count + 1):
        rows += [f"INSERT INTO keyentry VALUES ({i}, 0, {0 if i % 2 else 2}, {10_100 + i}, '{ALIAS}{i}', 1, x'01')",
                 f'INSERT INTO keymetadata VALUES ({i}, 0, {CREATED + i})',
                 f"INSERT INTO blobentry VALUES ({i}, 0, {i}, x'00112233')"]
    rows.append('INSERT INTO "grant" VALUES (77, 10_555, 1, 261)')
    rows += [f'DELETE FROM keyentry WHERE id = {i}' for i in deleted]
    return rows


class Context:
    def __init__(self, root):
        self.root = root
        self.found = sorted(str(p) for p in root.rglob('*') if p.is_file())

    def get_files_found(self):
        return self.found

    @staticmethod
    def get_relative_path(path):
        return path


def run(root, key):
    headers, rows, _ = getattr(ks, key).__wrapped__(Context(root))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    return [dict(zip(names, r)) for r in rows]


class TestKeystore2(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)
        self.folder = self.root / 'data/misc/keystore'

    def test_only_the_public_keys(self):
        self.assertEqual(set(ks.__artifacts_v2__), {'androidKeystoreLegacyStore', 'androidKeystore2Keys'})
        for key, info in ks.__artifacts_v2__.items():
            self.assertEqual(info['name'], ks._std.__artifacts_v2__[key]['name'])  # pylint: disable=protected-access
            self.assertIn('@G33KF', info['author'])

    def test_live_keys_are_the_public_rows_plus_empty_recovery_columns(self):
        store(self.folder, 'persistent.sqlite', SCHEMA, keys(2))
        rows = {r['Key Entry ID']: r for r in run(self.root, 'androidKeystore2Keys')}
        public = ks._std.androidKeystore2Keys.__wrapped__(Context(self.root))  # pylint: disable=protected-access
        self.assertEqual(len(rows), len(public[1]))
        self.assertEqual((rows[1]['Alias'], rows[1]['Record Status'], rows[1]['Recovered']), (ALIAS + '1', '', ''))
        self.assertIn('10555', rows[1]['Grants'])
        self.assertNotIn('00112233', repr(rows))

    def test_deleted_key_carved_with_its_owner(self):
        store(self.folder, 'persistent.sqlite', SCHEMA, keys(3, deleted=[3]))
        packages = self.root / 'data/system/packages.list'
        packages.parent.mkdir(parents=True)
        packages.write_text('com.example.one 10101 0 /data/user/0/com.example.one\n'
                            'com.example.three 10103 0 /data/user/0/com.example.three\n', encoding='utf-8')
        rows = run(self.root, 'androidKeystore2Keys')
        carved = [r for r in rows if r['Record Status'] == 'Deleted']
        self.assertEqual([(r['Alias'], r['Owner'], r['Recovered Via']) for r in carved],
                         [(ALIAS + '3', 'com.example.three', 'carving')])
        self.assertEqual([(r['Key Entry ID'], r['Owner']) for r in rows if not r['Record Status']],
                         [(1, 'com.example.one'), (2, '')])

    def test_a_deleted_grant_of_a_live_key_is_not_a_row(self):
        store(self.folder, 'persistent.sqlite', SCHEMA,
              keys(2) + ['INSERT INTO "grant" VALUES (78, 10_666, 2, 5)', 'DELETE FROM "grant" WHERE id = 78'])
        rows = run(self.root, 'androidKeystore2Keys')
        self.assertEqual([(r['Key Entry ID'], r['Grants'], r['Record Status']) for r in rows],
                         [(1, '10555, access vector 261', ''), (2, '', '')])

    def test_legacy_entry_not_decoded_and_deleted_one_carved(self):
        store(self.folder, 'vpnprofilestore.sqlite', (VPN,), [
            "INSERT INTO profiles VALUES (1000, 'VPN_example', x'aabbccddeeff00')",
            "INSERT INTO profiles VALUES (1010, 'WIFI_example_" + 'w' * 40 + "', x'00112233')",
            'DELETE FROM profiles WHERE owner = 1010'])
        rows = run(self.root, 'androidKeystoreLegacyStore')
        self.assertEqual([(r['Owner UID'], r['Alias'], r['Entry Size (bytes)'], r['Record Status']) for r in rows],
                         [(1000, 'VPN_example', 7, ''), (1010, 'WIFI_example_' + 'w' * 40, 4, 'Deleted')])
        self.assertNotIn('aabbcc', repr(rows))

    def test_wrapper_finds_the_entry_and_file(self):
        for key in ('androidKeystoreLegacyStore', 'androidKeystore2Keys'):
            func = getattr(ks, key).__wrapped__
            self.assertIn(key, func.__globals__['__artifacts_v2__'])
            self.assertEqual(inspect.getfile(func), ks.__file__)


if __name__ == '__main__':
    unittest.main()
