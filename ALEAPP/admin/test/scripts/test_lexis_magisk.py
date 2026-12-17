"""LEXIS_Magisk (public magiskDaemon + patch): magisk.db policies, settings + strings, hidelist / denylist; older and later schemas; deleted
policies carved. The daemon log (lines, malformed lines kept, copies) and the installation folder (path, size,
SHA-256, file time, version from util_functions.sh)."""
import datetime
import hashlib
import inspect
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_Magisk as magisk  # pylint: disable=wrong-import-position

OLD = ('CREATE TABLE policies (uid INT, package_name TEXT, policy INT, until INT, logging INT, notification INT, '
       'PRIMARY KEY(uid))',
       'CREATE TABLE settings (key TEXT, value INT, PRIMARY KEY(key))',
       'CREATE TABLE strings (key TEXT, value TEXT, PRIMARY KEY(key))',
       'CREATE TABLE hidelist (package_name TEXT, process TEXT, PRIMARY KEY(package_name, process))')
LATER = ('CREATE TABLE policies (uid INT, policy INT, until INT, logging INT, notification INT, PRIMARY KEY(uid))',
         'CREATE TABLE settings (key TEXT, value INT, PRIMARY KEY(key))',
         'CREATE TABLE denylist (package_name TEXT, process TEXT, PRIMARY KEY(package_name, process))')


def store(folder, schema, statements):
    folder.mkdir(parents=True)
    db = sqlite3.connect(folder / 'magisk.db')
    db.execute('PRAGMA secure_delete = OFF')
    for sql in schema + tuple(statements):
        db.execute(sql)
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
        self.found = sorted(str(p) for p in root.rglob('*') if p.is_file())

    def get_files_found(self):
        return self.found

    def get_seeker(self):
        return Seeker(self.root)

    @staticmethod
    def get_relative_path(path):
        return path


def run(root, key):
    headers, rows, _ = getattr(magisk, key).__wrapped__(Context(root))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    return [dict(zip(names, r)) for r in rows]


class TestMagisk(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)

    def test_old_schema(self):
        store(self.root / 'data/adb', OLD, (
            "INSERT INTO policies VALUES (2000, 'com.example.shell', 2, 0, 1, 1)",
            "INSERT INTO policies VALUES (10_123, 'com.example.app', 1, 1_700_000_000, 0, 1)",
            "INSERT INTO settings VALUES ('magiskhide', 1)",
            "INSERT INTO strings VALUES ('requester', 'com.example.manager')",
            "INSERT INTO hidelist VALUES ('com.example.bank', 'com.example.bank:remote')"))
        rows = {r['UID (as stored)']: r for r in run(self.root, 'magisk_policies')}
        self.assertEqual((rows[2000]['Package'], rows[2000]['Policy'], rows[2000]['Policy (as stored)']),
                         ('com.example.shell', 'allow', 2))
        self.assertEqual((rows[10_123]['Policy'], rows[10_123]['Until (as stored)']), ('deny', 1_700_000_000))
        settings = [(r['Table'], r['Key'], r['Value (as stored)']) for r in run(self.root, 'magisk_settings')]
        self.assertEqual(settings, [('settings', 'magiskhide', 1), ('strings', 'requester', 'com.example.manager')])
        self.assertEqual([(r['Table'], r['Package']) for r in run(self.root, 'magisk_lists')],
                         [('hidelist', 'com.example.bank')])

    def test_later_schema(self):
        store(self.root / 'data/adb', LATER, ("INSERT INTO policies VALUES (10_200, 7, 0, 1, 1)",
                                             "INSERT INTO denylist VALUES ('com.example.game', 'com.example.game')"))
        row = run(self.root, 'magisk_policies')[0]
        self.assertEqual((row['Package'], row['Policy'], row['Policy (as stored)']), ('', '', 7))
        self.assertEqual(run(self.root, 'magisk_settings'), [])
        self.assertEqual([r['Table'] for r in run(self.root, 'magisk_lists')], ['denylist'])

    def test_no_tables_gives_none(self):
        store(self.root / 'data/adb', ('CREATE TABLE other (a INT)',), ())
        for key in ('magisk_settings', 'magisk_lists'):
            self.assertEqual(run(self.root, key), [])

    def test_public_columns_first(self):
        # the extension keeps the public module's columns, in its order and with its values, then Source File
        from scripts.artifacts import magiskDaemon  # pylint: disable=import-outside-toplevel
        store(self.root / 'data/adb', OLD, ("INSERT INTO policies VALUES (2000, 'com.example.shell', 2, 0, 1, 1)",
                                            "INSERT INTO settings VALUES ('magiskhide', 1)",
                                            "INSERT INTO hidelist VALUES ('com.example.bank', 'com.example.bank')"))
        write(self.root / 'data/cache/magisk.log', LOG)
        write(self.root / 'data/adb/magisk/util_functions.sh', UTIL)
        for key in magiskDaemon.__artifacts_v2__:
            pub_headers, pub_rows, _ = getattr(magiskDaemon, key).__wrapped__(Context(self.root))
            headers, rows, _ = getattr(magisk, key).__wrapped__(Context(self.root))
            pub_headers = tuple(h for h in pub_headers if h != 'Source File')  # upstream's only with two databases
            width = len(pub_headers)
            self.assertTrue(pub_rows, key)
            self.assertEqual(tuple(headers[:width]), pub_headers, key)
            self.assertEqual([tuple(r[:width]) for r in rows], [tuple(r[:width]) for r in pub_rows], key)
            self.assertEqual(headers[width], 'Source File', key)

    def test_wrapper_finds_the_entry_and_file(self):
        func = getattr(magisk, 'magisk_policies').__wrapped__
        self.assertEqual(func.__globals__['__artifacts_v2__']['magisk_policies']['name'],
                         'Magisk - Superuser Policies')
        self.assertEqual(inspect.getfile(func), magisk.__file__)

    def test_deleted_policy_carved(self):
        inserts = [f"INSERT INTO policies VALUES ({10_100 + i}, 'com.example.carved{'x' * 40}{i}', 2, 0, 1, 1)"
                   for i in range(3)]
        store(self.root / 'data/adb', OLD, inserts + ['DELETE FROM policies WHERE uid = 10101'])
        carved = [r for r in run(self.root, 'magisk_policies') if r['Record Status'] == 'Deleted']
        self.assertEqual([r['Package'] for r in carved], ['com.example.carved' + 'x' * 40 + '1'])


# Magisk 23.0 writes "MM-DD HH:MM:SS.mmm %5d %5d %c : message", each entry ended by "\n" and a NUL byte.
def entry(when, pid, tid, level, message):
    """One entry as the daemon writes it, built at run time (no padded id run in the source text)."""
    return f'01-02 {when} %5d %5d {level} : {message}\n\0' % (pid, tid)


LOG = (entry('03:04:05.006', 321, 321, 'I', 'Magisk 9.9(9900) daemon started')
       + entry('03:04:05.010', 321, 322, 'I', '** post-fs-data mode running')
       + entry('03:04:06.500', 321, 4321, 'E', 'proc_monitor: [com.example.app] PID=[77] UID=[10_001]')
       + 'a continuation line without the shape\n\0'
       + '01-02 03:0')
UTIL = "#!/system/bin/sh\nMAGISK_VER='9.9'\nMAGISK_VER_CODE=9900\nresolve_vars() {\n  MAGISK_VER='other'\n}\n"


def write(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(data.encode('utf-8') if isinstance(data, str) else data)
    return path


class TimedSeeker(Seeker):
    def __init__(self, root, infos):
        super().__init__(root)
        self.file_infos = infos


class TimedContext(Context):
    def __init__(self, root, infos):
        super().__init__(root)
        self.infos = infos

    def get_seeker(self):
        return TimedSeeker(self.root, self.infos)


class Info:
    def __init__(self, modification_date):
        self.modification_date = modification_date


class TestMagiskLogAndFiles(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)

    def test_log_lines(self):
        write(self.root / 'data/cache/magisk.log', LOG)
        write(self.root / 'data/cache/magisk.log.bak', LOG.split('\n')[0] + '\n\0')
        rows = run(self.root, 'magisk_log')
        current = [r for r in rows if r['Log File'] == 'magisk.log']
        self.assertEqual(len(current), 5)  # 5 input lines, none dropped
        first = current[0]
        self.assertEqual((first['Time (as stored, no year or zone)'], first['Level'], first['PID'], first['TID'],
                          first['Message'], first['Line']),
                         ('01-02 03:04:05.006', 'I', 321, 321, 'Magisk 9.9(9900) daemon started', 1))
        self.assertTrue(first['Source File'].replace('\\', '/').endswith('data/cache/magisk.log'))
        self.assertEqual(current[1]['TID'], 322)  # the NUL after the previous newline is not part of the line
        self.assertEqual((current[2]['Level'], current[2]['TID']), ('E', 4321))
        for row, text in ((current[3], 'a continuation line without the shape'), (current[4], '01-02 03:0')):
            self.assertEqual((row['Time (as stored, no year or zone)'], row['PID'], row['Message']), ('', '', text))
        self.assertEqual([r['Line'] for r in rows if r['Log File'] == 'magisk.log.bak'], [1])

    def test_log_second_copy_not_doubled(self):
        write(self.root / 'data/cache/magisk.log', LOG)
        write(self.root / 'mirror/data/cache/magisk.log', LOG)
        self.assertEqual(len(run(self.root, 'magisk_log')), 5)

    def test_log_binary_garbage_does_not_raise(self):
        write(self.root / 'data/cache/magisk.log', b'\xff\xfe\0\0\x80')
        rows = run(self.root, 'magisk_log')
        self.assertEqual(len(rows), 1)
        self.assertEqual(rows[0]['PID'], '')

    def test_files(self):
        util = write(self.root / 'data/adb/magisk/util_functions.sh', UTIL)
        write(self.root / 'data/adb/magisk/chromeos/key.bin', b'\0' * 3)
        write(self.root / 'data/adb/magisk.db', b'not in the folder')
        when = datetime.datetime(2020, 5, 6, 7, 8, 9, tzinfo=datetime.timezone.utc)
        context = TimedContext(self.root, {str(util): Info(when.timestamp())})
        headers, data, _ = getattr(magisk, 'magisk_files').__wrapped__(context)
        names = [h[0] if isinstance(h, tuple) else h for h in headers]
        rows = {r['Path']: r for r in (dict(zip(names, d)) for d in data)}
        self.assertEqual(sorted(rows), ['chromeos/key.bin', 'util_functions.sh'])
        sh = rows['util_functions.sh']
        self.assertEqual((sh['Magisk Version'], sh['Magisk Version Code'], sh['Size']), ('9.9', 9900, len(UTIL)))
        self.assertEqual(sh['SHA-256'], hashlib.sha256(UTIL.encode('utf-8')).hexdigest())
        self.assertEqual(sh['Modified (file time, UTC)'], when)
        self.assertTrue(sh['Source File'].replace('\\', '/').endswith('data/adb/magisk/util_functions.sh'))
        key = rows['chromeos/key.bin']
        self.assertEqual((key['Modified (file time, UTC)'], key['Magisk Version'], key['Size']), ('', '', 3))

    def test_file_time_seconds_and_none(self):
        # the zip, directory and tar seekers store Unix seconds (int or float) or None
        seconds = write(self.root / 'data/adb/magisk/magisk64', b'\x7fELF')
        floats = write(self.root / 'data/adb/magisk/magisk32', b'\x7fELF\x01')
        missing = write(self.root / 'data/adb/magisk/busybox', b'\x7fELF\x02')
        infos = {str(seconds): Info(1_600_000_000), str(floats): Info(1_600_000_000.5), str(missing): Info(None)}
        headers, data, _ = getattr(magisk, 'magisk_files').__wrapped__(TimedContext(self.root, infos))
        names = [h[0] if isinstance(h, tuple) else h for h in headers]
        times = {r['Path']: r['Modified (file time, UTC)'] for r in (dict(zip(names, d)) for d in data)}
        utc = datetime.timezone.utc
        self.assertEqual(times['magisk64'], datetime.datetime(2020, 9, 13, 12, 26, 40, tzinfo=utc))
        self.assertEqual(times['magisk32'], datetime.datetime(2020, 9, 13, 12, 26, 40, tzinfo=utc))  # whole seconds, as upstream
        self.assertEqual(times['busybox'], '')

    def test_files_second_copy_not_doubled_and_no_file_infos(self):
        write(self.root / 'data/adb/magisk/busybox', b'\x7fELF')
        write(self.root / 'mirror/data/adb/magisk/busybox', b'\x7fELF')
        rows = run(self.root, 'magisk_files')
        self.assertEqual([(r['Path'], r['Modified (file time, UTC)']) for r in rows], [('busybox', '')])


if __name__ == '__main__':
    unittest.main()
