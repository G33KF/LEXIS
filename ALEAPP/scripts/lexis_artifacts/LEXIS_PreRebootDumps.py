"""LEXIS: preReboot, and the pre-reboot dumps no public module reads.

Pre-reboot - Packages, Package Times, Package Permissions, Permission Definitions and System Log are the public
scripts/artifacts/preReboot.py with lexis_artifacts/patches/preReboot.diff applied at run time (lexis_common.extend):
after the public columns, the packages get whether packages.xml of the extraction still lists them, notLaunched,
lastDisabledCaller, privateFlags and the other fields of the block; a shared user's permission rows get its packages;
the system log gets the year from the file time and keeps the lines that are not log rows. When the patch no longer
applies, the public module runs under its own name. LEXIS's own keys, from data/misc/prereboot (text files, read as
stored; nothing is written): the files themselves, the install sessions of the package dump and the rollback dump."""
import datetime
import hashlib
import json
import os
import re

from scripts.ilapfuncs import artifact_processor, logfunc
from scripts.dumpstate_logscrash import parse_logcat_line
from scripts.lexis_artifacts.lexis_common import extend

_SRC = 'https://android.googlesource.com/platform/frameworks/base/+/cebf5c06997b64f4e47a1611edb5f97044509d76/'
_LOGGER = _SRC + 'services/core/java/com/android/server/power/PreRebootLogger.java'
_WHO = ('Written by PreRebootLogger (AOSP frameworks/base at android-12.0.0_r1, commit '
        'cebf5c06997b64f4e47a1611edb5f97044509d76, ' + _LOGGER + ': PREREBOOT_DIR, the folder prereboot of '
        'data/misc; SERVICES_TO_DUMP, rollback and package; BUFFERS_TO_DUMP, system, written by dumpLogsLocked '
        'with logcat -d into a file named after the buffer), called by ShutdownThread.run before every shutdown '
        'and reboot (' + _SRC + 'services/core/java/com/android/server/power/ShutdownThread.java, '
        'PreRebootLogger.log). It dumps only when the ADB_ENABLED global setting is 1 and the package installer '
        'has at least one active staged session (needDump); otherwise it deletes every file of the folder (wipe). '
        'The same code was read at android-14.0.0_r1 '
        '(commit 299fe6f5d6fc6f1af7c3411dcf4e5efdf7217368) and is unchanged there (tier 2). So the presence of the '
        'files shows that at the last shutdown or reboot that ran this code, ADB was enabled and a staged install '
        'session (a system or APEX update) was active; their absence proves nothing, because the next shutdown '
        'wipes them when the conditions no longer hold. A dump is a snapshot of that moment, not of the extraction. '
        'This image is a Pixel (AOSP build); a vendor build may differ and only this image was read. ')
_PATHS = ('*/misc/prereboot/*',)

__artifacts_v2__ = {}
base = extend(globals(), 'preReboot')
__artifacts_v2__.update({
    'lexisPreRebootFiles': {
        'name': 'Pre-Reboot Dump - Files',
        'description': 'The files of data/misc/prereboot, the dumps the system wrote before a shutdown or reboot: '
                       'which dump, its size, line count, file time and the times its content states',
        'author': '@G33KF, Claude',
        'creation_date': '2026-11-15',
        'last_update_date': '2026-12-14',
        'requirements': 'none',
        'category': 'Android System Logs',
        'notes': _WHO + 'One row per file. File Modified is the modification time the extraction records for the '
                 'file (the seeker\'s file time, UTC), not a time the file states; it is empty when the seeker '
                 'records none. Content Times (as stored) is, for system, the time of the first and last log line '
                 '(month-day, no year, device local time) and, for rollback, the newest record timestamp (UTC, '
                 'as printed); the package dump states no time of its own. Public Android 12 image (Pixel 3), '
                 'tier 1: 3 files (package 62,258 lines, rollback 215, system 6,902); the file times of the three '
                 'fall within 8 seconds of each other, and the last system log line, written by PreRebootLogger '
                 'itself, prints a local time 5 hours (to the second) before the UTC file time of the system file: '
                 'the device offset: the times the package dump prints (Pre-reboot - Package Times) minus the UTC '
                 'times of packages.xml differ by -300 or -240 minutes on the packages both hold (a zone with '
                 'daylight saving time). Two copies of the same file with identical bytes are read once.',
        'paths': _PATHS,
        'output_types': 'standard',
        'artifact_icon': 'file-text',
        'sample_data': {'public_android_12': 'Android 12 | 3 rows'},
    },
    'lexisPreRebootInstallSessions': {
        'name': 'Pre-Reboot Dump - Install Sessions',
        'description': 'Package install sessions of the pre-reboot package service dump (active, finalized and '
                       'historical): times, package, installer, outcome',
        'author': '@G33KF, Claude',
        'creation_date': '2026-11-15',
        'last_update_date': '2026-12-14',
        'requirements': 'none',
        'category': 'Installed Apps',
        'notes': _WHO + 'One row per "Session N:" block of the sections Active, Finalized and Historical install '
                 'sessions. The dump wraps a session over several lines (historical sessions are cut in the middle '
                 'of a word); the lines are joined back before the key=value pairs are read. Created, Updated and '
                 'Committed are createdMillis, updatedMillis and committedMillis, Unix milliseconds (UTC); 0 is '
                 'left empty. Install Reason and Final Status are as stored. When a key is printed twice (the '
                 'installerPackageName of the session and of its parameters) the first is the Installer column '
                 'and the second is in Other Fields (as stored). Historical sessions are kept only in memory by the '
                 'package installer, so this dump can hold sessions that install_sessions.xml (read by '
                 'artifacts/installSessions) no longer has. mStagedSessionErrorMessage, empty on every session here, '
                 'is in Other Fields (as stored). Public Android 12 image, tier 1: 184 Session blocks, 184 rows '
                 '(Active 50, Historical 134, Finalized none); 2 session ids are in both Active and Historical. '
                 'Against install_sessions.xml of the extraction (26 sessions, all in the dump): 24 active and 132 '
                 'historical sessions of the dump are not in it. Final Status held 1 on 132 rows, 0 on 48, -115 on '
                 '3 and -7 on 1; Committed is empty on the 27 sessions with committedMillis 0. Staged Applied and '
                 'Staged Failed held false on all 184 rows; User held 0 on all.',
        'paths': _PATHS,
        'output_types': 'standard',
        'artifact_icon': 'download',
        'sample_data': {'public_android_12': 'Android 12 | 184 rows'},
    },
    'lexisPreRebootRollbacks': {
        'name': 'Pre-Reboot Dump - Rollbacks',
        'description': 'One row per rollback record of the pre-reboot rollback service dump: id, state, time, '
                       'staged session and the packages with their two version codes',
        'author': '@G33KF, Claude',
        'creation_date': '2026-11-15',
        'last_update_date': '2026-12-14',
        'requirements': 'none',
        'category': 'Installed Apps',
        'notes': _WHO + 'Read from the file rollback: the records listed first (those the service held) and those '
                 'under "Historical rollbacks:". Timestamp is the -timestamp line, an ISO time ending in Z (UTC). '
                 'Packages lists each "package from -> to" line as printed; their meaning is the one '
                 'artifacts/rollbackStore gives for versionRolledBackFrom and versionRolledBackTo. A record does '
                 'not mean that a package was rolled back. The Package Watchdog status section (health check '
                 'counters, 115 lines here) is left out. Public Android 12 image, tier 1: 8 rows (3 held: 2 '
                 'enabling, 1 available; 5 historical: deleted). artifacts/rollbackStore reads the rollback.json '
                 'records of data/rollback and data/rollback-history; the extraction holds 3 and 6 of them '
                 '(counted on the image listing, by the rollback id of the folder name; rollbackStore itself needs '
                 'the folder tree, which the flat probe copies lack). 2 held records of the dump are in '
                 'data/rollback (state enabling in the dump); the third held record (available in the dump) and '
                 'the 5 historical records are in data/rollback-history: a record held at dump time and found in '
                 'rollback-history was deleted after the dump, a change the extraction alone does not date. 1 '
                 'data/rollback record is in neither list of the dump (made after it); every rollback-history '
                 'record is in the dump. Extension Versions held one value on all 8 rows; Staged Session ID is '
                 'printed on 2.',
        'paths': _PATHS,
        'output_types': 'standard',
        'artifact_icon': 'rotate-ccw',
        'sample_data': {'public_android_12': 'Android 12 | 8 rows'},
    },
})

_WHAT = {'package': 'package service dump (dumpsys package)', 'rollback': 'rollback service dump (dumpsys rollback)',
         'system': 'system log buffer (logcat -d -b system)'}
_SESSION = re.compile(r'^  Session (\d+):$')
_SESSION_KEY = re.compile(r'(?:^| )([A-Za-z][\w.]*)=')
_SESSION_SECTIONS = ('Active install sessions:', 'Finalized install sessions:', 'Historical install sessions:')
_ROLLBACK_ID = re.compile(r'^( *)(\d+):$')
_ROLLBACK_PKG = re.compile(r'^\s+(\S+) (-?\d+) -> (-?\d+)$')
_ISO = re.compile(r'^(\d{4})-(\d\d)-(\d\d)T(\d\d):(\d\d):(\d\d)(?:\.(\d{1,9}))?Z$')
_CACHE = {}


def _dumps(context):
    """``[(path, name, lines, size)]`` of the prereboot files; a file with the same name and bytes is read once."""
    files = sorted({str(f) for f in context.get_files_found()})
    key = tuple(files)
    if key not in _CACHE:
        seen, out = set(), []
        for path in files:
            name = os.path.basename(path)
            if name.endswith('.xml') or not os.path.isfile(path):
                continue  # packages.xml, matched for the join; the dumps have no extension
            try:
                with open(path, 'rb') as f:
                    raw = f.read()
            except OSError as ex:
                logfunc(f'Pre-Reboot Dump: {path} not read ({ex})')
                continue
            ident = (name, hashlib.sha1(raw).hexdigest())
            if ident in seen:
                continue
            seen.add(ident)
            out.append((path, name, raw.decode('utf-8', 'replace').splitlines(), len(raw)))
        _CACHE[key] = out
    return _CACHE[key]


def _sources(dumps, name=None):
    return '\n'.join(path for path, base, _lines, _size in dumps if name in (None, base))


def _sections(lines):
    """``{header: (body lines, cut)}`` of the top-level sections (a line at column 0); cut when the file ends in it."""
    heads = [i for i, line in enumerate(lines) if line and not line[0].isspace()]
    out = {}
    for n, start in enumerate(heads):
        end = heads[n + 1] if n + 1 < len(heads) else len(lines)
        out.setdefault(lines[start].strip(), (lines[start + 1:end], n + 1 == len(heads)))
    return out


def _file_time(context, path):
    info = getattr(context.get_seeker(), 'file_infos', {}).get(path)
    value = getattr(info, 'modification_date', None)
    if isinstance(value, (int, float)) and value > 0:
        return datetime.datetime.fromtimestamp(value, datetime.timezone.utc)
    if isinstance(value, datetime.datetime):
        return value if value.tzinfo else value.replace(tzinfo=datetime.timezone.utc)
    return None


def _iso(text):
    found = _ISO.match(text.strip())
    if not found:
        return ''
    parts = [int(p) for p in found.groups()[:6]]
    micro = int((found.group(7) or '0').ljust(6, '0')[:6])
    return datetime.datetime(*parts, micro, tzinfo=datetime.timezone.utc)


def _ms(text):
    try:
        value = int(text)
    except (TypeError, ValueError):
        return ''
    return datetime.datetime.fromtimestamp(value / 1000, datetime.timezone.utc) if value > 0 else ''


@artifact_processor
def lexisPreRebootFiles(context):  # pylint: disable=invalid-name
    rows = []
    dumps = _dumps(context)
    for path, name, lines, size in dumps:
        stated = ''
        if name == 'system':
            stamps = [p[0] for p in map(parse_logcat_line, lines) if p]
            stated = f'{stamps[0]} to {stamps[-1]}' if stamps else ''
        elif name == 'rollback':
            times = [t for t in (_iso(l.split(':', 1)[1]) for l in lines if l.strip().startswith('-timestamp:')) if t]
            stated = max(times).isoformat() if times else ''
        rows.append((_file_time(context, path) or '', name, _WHAT.get(name, ''), size, len(lines), stated,
                     context.get_relative_path(path)))
    headers = (('File Modified (extraction file time)', 'datetime'), 'Dump', 'What the Source Says It Is',
               'Size (bytes)', 'Lines', 'Content Times (as stored)', 'Source File')
    return headers, rows, _sources(dumps)


def _sessions(lines):
    """``[(section, session id, {key: value}, {key: second value})]`` of the install session sections."""
    sections = _sections(lines)
    out = []
    for section in _SESSION_SECTIONS:
        body, _cut = sections.get(section, ([], False))
        found, text = None, ''
        for line in body + ['  Session 0:']:
            head = _SESSION.match(line)
            if head:
                if found:
                    out.append((section[:-1], found, *_session_pairs(text)))
                found, text = head.group(1), ''
            elif found and line.strip():
                # a line indented 4 or more starts a new part; a line indented 2 continues a cut word
                text += (' ' + line.strip()) if line.startswith('    ') else line[2:]
    return out


def _session_pairs(text):
    marks = list(_SESSION_KEY.finditer(text))
    first, again = {}, {}
    for n, mark in enumerate(marks):
        end = marks[n + 1].start() if n + 1 < len(marks) else len(text)
        value = text[mark.end():end].strip()
        (first if mark.group(1) not in first else again).setdefault(mark.group(1), value)
    return first, again


_SESSION_COLUMNS = ('userId', 'appPackageName', 'appLabel', 'installerPackageName', 'installInitiatingPackageName',
                    'installOriginatingPackageName', 'installReason', 'isStaged', 'mCommitted', 'mFinalStatus',
                    'mFinalMessage', 'mParentSessionId', 'mStagedSessionApplied', 'mStagedSessionFailed')
_SESSION_TIMES = ('createdMillis', 'updatedMillis', 'committedMillis')


@artifact_processor
def lexisPreRebootInstallSessions(context):  # pylint: disable=invalid-name
    dumps = _dumps(context)
    rows = []
    for path, name, lines, _size in dumps:
        if name != 'package':
            continue
        for section, session, pairs, again in _sessions(lines):
            other = {k: v for k, v in pairs.items() if k not in _SESSION_COLUMNS + _SESSION_TIMES}
            other.update({f'{k} (second)': v for k, v in again.items()})
            rows.append((*(_ms(pairs.get(k)) for k in _SESSION_TIMES), section, session,
                         *(pairs.get(k, '') for k in _SESSION_COLUMNS),
                         json.dumps(other, ensure_ascii=False) if other else '', context.get_relative_path(path)))
    headers = (('Created', 'datetime'), ('Updated', 'datetime'), ('Committed', 'datetime'), 'Section', 'Session ID',
               'User', 'Package', 'App Label', 'Installer', 'Initiating Package', 'Originating Package',
               'Install Reason (as stored)', 'Staged', 'Committed (flag)', 'Final Status (as stored)', 'Final Message',
               'Parent Session ID', 'Staged Applied', 'Staged Failed', 'Other Fields (as stored)', 'Source File')
    return headers, rows, _sources(dumps, 'package')


def _rollbacks(lines):
    """``[(section, id, {key: value}, [packages])]`` of the rollback dump."""
    out, section, current, key = [], 'held', None, None
    for line in lines:
        if line.startswith('Historical rollbacks:'):
            section, current = 'historical', None
            continue
        if line and not line[0].isspace() and not _ROLLBACK_ID.match(line):
            current = None  # another section (Package Watchdog status)
            continue
        found = _ROLLBACK_ID.match(line)
        if found:
            current = (section, found.group(2), {}, [])
            out.append(current)
            continue
        if current is None or not line.strip():
            continue
        text = line.strip()
        if text.startswith('-'):
            key, _, value = text[1:].partition(':')
            current[2][key] = value.strip()
        elif key == 'packages':
            pkg = _ROLLBACK_PKG.match(line)
            current[3].append(f'{pkg.group(1)} {pkg.group(2)} -> {pkg.group(3)}' if pkg else text)
        else:
            current[2][key] = (current[2].get(key, '') + ' ' + text).strip()
    return out


@artifact_processor
def lexisPreRebootRollbacks(context):  # pylint: disable=invalid-name
    dumps = _dumps(context)
    rows = []
    for path, name, lines, _size in dumps:
        if name != 'rollback':
            continue
        for section, ident, fields, packages in _rollbacks(lines):
            rows.append((_iso(fields.get('timestamp', '')), section, ident, fields.get('state', ''),
                         fields.get('stateDescription', ''), fields.get('stagedSessionId', ''), '; '.join(packages),
                         len(packages), fields.get('extensionVersions', ''), context.get_relative_path(path)))
    headers = (('Timestamp', 'datetime'), 'Section', 'Rollback ID', 'State', 'State Description',
               'Staged Session ID', 'Packages (from -> to, as printed)', 'Package Count', 'Extension Versions',
               'Source File')
    return headers, rows, _sources(dumps, 'rollback')
