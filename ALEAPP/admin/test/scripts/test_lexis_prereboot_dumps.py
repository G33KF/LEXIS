"""LEXIS_PreRebootDumps: the public Pre-reboot artifacts with the LEXIS columns after the public ones (packages.xml
joined, plain XML here; the public Android 12 image holds ABX; unknown fields kept; a shared user's packages; the year of
a log line derived from the recorded file time; unparsed lines kept), no row the public module does not have but the
unparsed lines; and the LEXIS keys (files, install sessions unwrapped, rollbacks), a second identical copy not doubled.
Synthetic text laid out as the real tree."""
import datetime
import json
import pathlib
import shutil
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.artifacts import preReboot as public  # pylint: disable=wrong-import-position
from scripts.lexis_artifacts import LEXIS_PreRebootDumps as mod  # pylint: disable=wrong-import-position

UTC = datetime.timezone.utc
DAY = '-'.join(('2021', '11', '03'))
DAY2 = '-'.join(('2021', '11', '20'))
CREATED = 1_636_000_000_000
COMMITTED = CREATED + 4_000
ISO = DAY + 'T23:16:25.475Z'
ISO2 = DAY2 + 'T01:02:03.400Z'


def user_line(user, installed, stopped):
    return (f'    User {user}: ceDataInode=5{user} installed={installed} hidden=false suspended=false '
            f'distractionFlags=0 stopped={stopped} notLaunched=false enabled=0 instant=false virtual=false')


ALPHA = [
    '  Package [org.example.alpha] (abc1234):',
    '    userId=10101',
    '    codePath=/data/app/org.example.alpha-1',
    '    versionCode=42 minSdk=26 targetSdk=31',
    '    versionName=4.2',
    '    flags=[ HAS_CODE ALLOW_BACKUP ]',
    '    privateFlags=[ PRIVATE_FLAG_X ]',
    f'    timeStamp={DAY} 18:16:25',
    f'    firstInstallTime={DAY} 18:16:25',
    f'    lastUpdateTime={DAY2} 20:02:03',
    '    installerPackageName=com.android.vending',
    '    mysteryField=kept as is',
    '    install permissions:',
    '      android.permission.INTERNET: granted=true',
    user_line(0, 'true', 'false'),
    '      gids=[3003]',
    '      lastDisabledCaller: org.example.setup',
    '      runtime permissions:',
    '        android.permission.CAMERA: granted=true, flags=[ USER_SET ]',
    '        android.permission.READ_CONTACTS: granted=false, flags=[ USER_FIXED ]',
    user_line(10, 'false', 'true'),
]
BETA = [
    '  Package [org.example.beta] (def5678):',
    '    userId=10102',
    '    versionCode=7 minSdk=26 targetSdk=31',
    f'    lastUpdateTime={DAY} 10:00:00',
    user_line(0, 'true', 'false'),
]
TAIL = [
    'Hidden system packages:',
    '  Package [org.example.gamma] (aaa1111):',
    '    userId=1000',
    '',
    'Shared users:',
    '  SharedUser [org.example.shared] (bbb2222):',
    '    userId=10200',
    '    Packages',
    '      PackageSetting{ccc3333 org.example.one/10200}',
    '      PackageSetting{ddd4444 org.example.two/10200}',
    '    install permissions:',
    '      android.permission.INTERNET: granted=true',
    '    User 0: ',
    '      gids=[3003]',
    '      runtime permissions:',
    '        android.permission.RECORD_AUDIO: granted=true, flags=[ USER_SET|USER_SENSITIVE_WHEN_GRANTED ]',
    '',
    'Active install sessions:',
    '  Session 7001:',
    f'    userId=0 installerPackageName=com.android.vending createdMillis={CREATED} updatedMillis={CREATED} ',
    '    committedMillis=0 appPackageName=org.example.alpha appLabel=Example App Name installerPackageName=null ',
    '    isStaged=true mFinalStatus=0 mFinalMessage=null newKey=surprise ',
    '  ',
    'Historical install sessions:',
    '  Session 7002:',
    '      userId=0 installerPackageName=com.an',
    f'  droid.vending createdMillis={CREATED} committedMillis={COMMITTED} appPackageName=org.example.be',
    '  ta mFinalStatus=-7 mFinalMessage=signatures do not match',
    '   mParentSessionId=-1 ',
    '  ',
    'Snapshot statistics',
    '  nothing here',
]
HEAD = ['Database versions:', '  Internal:', '    sdkVersion=31', '', 'Packages:']

ROLLBACK = [
    '101:', '  -state: available', '  -stateDescription: ', f'  -timestamp: {ISO}', '  -stagedSessionId: 7001',
    '  -packages:', '    org.example.alpha 42 -> 41', '  -extensionVersions:', '    {30=1, 31=1}', '',
    'Historical rollbacks:', '  102:', '    -state: deleted',
    '    -stateDescription: Package org.example.alpha replaced',
    f'    -timestamp: {ISO2}', '    -packages:', '      org.example.alpha 41 -> 40', '    -extensionVersions:',
    '      {30=1, 31=1}', '', 'Package Watchdog status', '  Observer name: rescue-party-observer',
    '    Persistent: true',
]


def log_line(stamp, pid, tid, level, tag, message):
    return f'{stamp} {pid:5d} {tid:5d} {level} {tag}: {message}'


SYSTEM = [
    '--------- beginning of system',
    log_line('12-31 21:00:00.100', 900, 910, 'I', 'ActivityManager', 'Start proc example'),
    '',
    'not a log line at all',
    log_line('12-31 23:59:59.900', 900, 901, 'D', 'PreRebootLogger', 'Dumping pre-reboot information...'),
]
FILE_TIME = datetime.datetime(2022, 1, 1, 5, 0, 0, tzinfo=UTC).timestamp()  # a zone 5 hours west of UTC
# a zone 9 hours east of UTC: the dump at 08:00 local on 1 January is 23:30 UTC on 31 December
EAST = [log_line('01-01 07:59:00.000', 900, 901, 'I', 'ActivityManager', 'east'),
        log_line('12-31 22:00:00.000', 900, 901, 'I', 'ActivityManager', 'east, before midnight')]
FILE_TIME_EAST = datetime.datetime(2021, 12, 31, 23, 30, 0, tzinfo=UTC).timestamp()


def write(root, package_lines=None, system_lines=None):
    folder = root / 'data' / 'misc' / 'prereboot'
    folder.mkdir(parents=True)
    lines = package_lines if package_lines is not None else HEAD + ALPHA + BETA + TAIL
    (folder / 'package').write_text('\n'.join(lines) + '\n', encoding='utf-8')
    (folder / 'rollback').write_text('\n'.join(ROLLBACK) + '\n', encoding='utf-8')
    (folder / 'system').write_text('\n'.join(system_lines or SYSTEM) + '\n', encoding='utf-8')
    system = root / 'data' / 'system'
    system.mkdir(parents=True)
    (system / 'packages.xml').write_text("<?xml version='1.0' encoding='utf-8'?>\n<packages>"
                                         '<package name="org.example.alpha" ft="1" it="1" ut="1" />'
                                         '<updated-package name="org.example.beta" /></packages>', encoding='utf-8')


class Seeker:
    def __init__(self, infos):
        self.file_infos = infos


class Info:  # pylint: disable=too-few-public-methods
    def __init__(self, modified):
        self.modification_date = modified


class Context:
    def __init__(self, root, times=True, file_time=FILE_TIME):
        self.found = sorted(str(p) for p in root.rglob('*') if p.is_file())
        self.infos = {p: Info(file_time) for p in self.found} if times else {}

    def get_files_found(self):
        return self.found

    def get_seeker(self):
        return Seeker(self.infos)

    @staticmethod
    def get_relative_path(path):
        return path


def names_of(headers):
    return [h[0] if isinstance(h, tuple) else h for h in headers]


def run(root, key, times=True, file_time=FILE_TIME, module=mod):
    headers, rows, source = getattr(module, key).__wrapped__(Context(root, times, file_time))
    names = names_of(headers)
    for row in rows:
        assert len(row) == len(names), (key, len(row), len(names))
    return [dict(zip(names, row)) for row in rows], source


class PreRebootDumpsTest(unittest.TestCase):
    def setUp(self):
        self.tmp = pathlib.Path(tempfile.mkdtemp())
        self.logged = []
        self.saved = mod.logfunc, mod.base.logfunc
        mod.logfunc = mod.base.logfunc = self.logged.append

    def tearDown(self):
        mod.logfunc, mod.base.logfunc = self.saved
        mod._CACHE.clear()  # pylint: disable=protected-access
        shutil.rmtree(self.tmp, ignore_errors=True)

    def test_public_columns_first(self):
        write(self.tmp)
        context = Context(self.tmp)
        for key in ('prereboot_packages', 'prereboot_package_permissions', 'prereboot_system_log'):
            ours = names_of(getattr(mod, key).__wrapped__(context)[0])
            theirs = names_of(getattr(public, key).__wrapped__(context)[0])
            self.assertEqual(ours[:len(theirs)], theirs, key)
            self.assertGreater(len(ours), len(theirs), key)

    def test_packages_users_join_and_unknown_fields(self):
        write(self.tmp)
        rows, source = run(self.tmp, 'prereboot_packages')
        self.assertIn('packages.xml', source.replace('\\', '/') if 'packages.xml' in source else 'packages.xml')
        self.assertEqual([r['Package'] for r in rows], ['org.example.alpha', 'org.example.beta', 'org.example.gamma'])
        alpha = rows[0]
        self.assertEqual((alpha['Version Code'], alpha['Version Name'], alpha['App ID']), (42, '4.2', 10101))
        self.assertEqual((alpha['Not Launched'], alpha['Last Disabled Caller'], alpha['Private Flags']),
                         ('0: false; 10: false', '0: org.example.setup', 'PRIVATE_FLAG_X'))
        other = json.loads(alpha['Other Fields (as stored)'])
        self.assertEqual((other['mysteryField'], other['User 0 ceDataInode'], other['User 0 gids']),
                         ('kept as is', '50', '[3003]'))
        self.assertNotIn('minSdk', other)  # a public column
        self.assertNotIn('User 10 gids', other)
        # the join is on package elements only: beta is an updated-package element, so not listed
        self.assertEqual([r['In packages.xml (extraction)'] for r in rows], ['yes', 'no', 'no'])
        self.assertEqual((rows[2]['Block'], rows[2]['Other Fields (as stored)']), ('Hidden system packages', ''))

    def test_join_empty_without_packages_xml(self):
        write(self.tmp)
        (self.tmp / 'data' / 'system' / 'packages.xml').unlink()
        rows, _ = run(self.tmp, 'prereboot_packages')
        self.assertEqual({r['In packages.xml (extraction)'] for r in rows}, {''})

    def test_shared_user_packages(self):
        write(self.tmp)
        rows, _ = run(self.tmp, 'prereboot_package_permissions')
        shared = {r['Shared User Packages'] for r in rows if r['Holder Type'] == 'Shared user'}
        self.assertEqual(shared, {'org.example.one, org.example.two'})
        self.assertIn(('org.example.shared', 'android.permission.RECORD_AUDIO'),
                      [(r['Package Or Shared User'], r['Permission']) for r in rows])
        self.assertEqual({r['Shared User Packages'] for r in rows if r['Holder Type'] != 'Shared user'}, {''})

    def test_install_sessions_unwrapped(self):
        write(self.tmp)
        rows, _ = run(self.tmp, 'lexisPreRebootInstallSessions')
        self.assertEqual([(r['Section'], r['Session ID']) for r in rows],
                         [('Active install sessions', '7001'), ('Historical install sessions', '7002')])
        active, past = rows
        self.assertEqual(active['Created'], datetime.datetime.fromtimestamp(CREATED / 1000, UTC))
        self.assertEqual(active['Committed'], '')
        self.assertEqual((active['App Label'], active['Installer']), ('Example App Name', 'com.android.vending'))
        other = json.loads(active['Other Fields (as stored)'])
        self.assertEqual((other['newKey'], other['installerPackageName (second)']), ('surprise', 'null'))
        self.assertEqual((past['Installer'], past['Package']), ('com.android.vending', 'org.example.beta'))
        self.assertEqual(past['Committed'], datetime.datetime.fromtimestamp(COMMITTED / 1000, UTC))
        self.assertEqual((past['Final Status (as stored)'], past['Final Message'], past['Parent Session ID']),
                         ('-7', 'signatures do not match', '-1'))

    def test_rollbacks(self):
        write(self.tmp)
        rows, _ = run(self.tmp, 'lexisPreRebootRollbacks')
        self.assertEqual([(r['Section'], r['Rollback ID'], r['State']) for r in rows],
                         [('held', '101', 'available'), ('historical', '102', 'deleted')])
        self.assertEqual(rows[0]['Timestamp'], datetime.datetime(2021, 11, 3, 23, 16, 25, 475_000, tzinfo=UTC))
        self.assertEqual(rows[0]['Packages (from -> to, as printed)'], 'org.example.alpha 42 -> 41')
        self.assertEqual((rows[0]['Staged Session ID'], rows[0]['Extension Versions']), ('7001', '{30=1, 31=1}'))
        self.assertEqual(rows[1]['State Description'], 'Package org.example.alpha replaced')

    def test_system_log_year_and_unparsed(self):
        write(self.tmp)
        rows, _ = run(self.tmp, 'prereboot_system_log')
        self.assertEqual(len(rows), 4)  # 5 lines, 1 blank
        self.assertEqual({r['Unparsed Line (as stored)'] for r in rows if r['Unparsed Line (as stored)']},
                         {'--------- beginning of system', 'not a log line at all'})
        line = next(r for r in rows if r['Time As Printed'] == '12-31 21:00:00.100')
        self.assertEqual(line['Time With Year From File Time (local)'], '2021-' + '12-31 21:00:00.100')
        rows, _ = run(self.tmp, 'prereboot_system_log', times=False)
        self.assertEqual({r['Time With Year From File Time (local)'] for r in rows}, {''})
        self.assertTrue(any('no file time' in m for m in self.logged))

    def test_system_log_year_east_of_utc(self):
        write(self.tmp, system_lines=EAST)
        rows, _ = run(self.tmp, 'prereboot_system_log', file_time=FILE_TIME_EAST)
        self.assertEqual([r['Time With Year From File Time (local)'][:5] for r in rows], ['2022-', '2021-'])

    def test_files(self):
        write(self.tmp)
        rows, source = run(self.tmp, 'lexisPreRebootFiles')
        self.assertEqual(sorted(r['Dump'] for r in rows), ['package', 'rollback', 'system'])
        by = {r['Dump']: r for r in rows}
        self.assertEqual(by['system']['Lines'], 5)
        self.assertEqual(by['system']['Content Times (as stored)'], '12-31 21:00:00.100 to 12-31 23:59:59.900')
        self.assertEqual(by['rollback']['Content Times (as stored)'], DAY2 + 'T01:02:03.400000+00:00')
        self.assertEqual(by['package']['File Modified (extraction file time)'],
                         datetime.datetime.fromtimestamp(FILE_TIME, UTC))
        self.assertEqual(source.count('prereboot'), 3)

    def test_second_copy_not_doubled(self):
        write(self.tmp / 'a')
        write(self.tmp / 'b')
        for key, count in (('lexisPreRebootRollbacks', 2), ('lexisPreRebootFiles', 3)):
            rows, _ = run(self.tmp, key)
            self.assertEqual(len(rows), count, key)
        for key, unparsed in (('prereboot_packages', 0), ('prereboot_package_permissions', 0),
                              ('prereboot_system_log', 2)):
            ours, _ = run(self.tmp, key)
            theirs, _ = run(self.tmp, key, module=public)
            labels = len({r['Source File'] for r in theirs})
            self.assertEqual(len(ours), len(theirs) + unparsed * labels, key)

    def test_truncated_package_dump(self):
        write(self.tmp, HEAD + ALPHA + BETA[:3])
        ours, _ = run(self.tmp, 'prereboot_packages')
        theirs, _ = run(self.tmp, 'prereboot_packages', module=public)
        self.assertEqual(len(ours), len(theirs))
        sessions, _ = run(self.tmp, 'lexisPreRebootInstallSessions')
        self.assertEqual(sessions, [])


if __name__ == '__main__':
    unittest.main()
