# LEXIS module (c) gk-forensics: free use as provided; its code may not be reused in other software - see LICENSE
"""LEXIS: Android system: the boot header BootReceiver keeps in /data/system/last-header.txt. Plain text; nothing is
written. The build fingerprint and kernel copies in /data/misc/recovery are read by the public bootBuildRecords
(Boot Build Records - Fingerprint and Kernel), which replaced LEXIS's own lexisBootBuildRecords."""
from scripts.ilapfuncs import artifact_processor

_FWB12 = ('https://android.googlesource.com/platform/frameworks/base/+/cebf5c06997b64f4e47a1611edb5f97044509d76/'
          'services/core/java/com/android/server/BootReceiver.java')

__artifacts_v2__ = {
    'lexisBootBuildHeader': {
        'name': 'Boot Build Records - Last Header',
        'description': 'The fields of /data/system/last-header.txt (build, hardware, revision, bootloader, radio, '
                       'kernel) under the names the file gives them, with the file time',
        'author': '@G33KF, Claude',
        'creation_date': '2026-11-15',
        'last_update_date': '2026-12-07',
        'requirements': 'none',
        'category': 'Device Information',
        'notes': 'Writer, tier 2: ' + _FWB12 + ' (android-12.0.0_r1; same constant and header lines at '
                 'android-14.0.0_r1): LAST_HEADER_FILE "last-header.txt" in the data system directory; '
                 'getBootHeadersToLogAndUpdate reads the previous header and writes the current one '
                 '(getCurrentBootHeaders: Build = Build.FINGERPRINT, Hardware = Build.BOARD, Revision = ro.revision, '
                 'Bootloader = Build.BOOTLOADER, Radio = the radio version, Kernel = /proc/version). It has two '
                 'callers: logBootEvents (from onReceive, on a background thread) and addTombstoneToDropBox for a '
                 'non-proto tombstone, so the file time is the last of those writes, not necessarily a boot. One row '
                 'per "Name: value" line, the field name as the file gives it; a line without ": " is kept whole in '
                 'Value with Field empty; empty lines are not rows. Public Android 12 image: 1 file, 6 fields '
                 '(tier 1, 1 image). Only this image was read; a vendor build may differ. The same header lines in the '
                 'boot entries of /data/system/dropbox are in Android Dropbox (dropbox_boot_records); the '
                 'fingerprint and kernel copies in /data/misc/recovery are in Boot Build Records - Fingerprint '
                 'and Kernel (public bootBuildRecords).',
        'paths': ('*/system/last-header.txt',),
        'output_types': 'standard',
        'artifact_icon': 'cpu',
        'sample_data': {'public_android_12': 'Android 12 | 6 rows'},
    },
}

import datetime  # pylint: disable=wrong-import-position
import pathlib  # pylint: disable=wrong-import-position

from scripts.ilapfuncs import logfunc  # pylint: disable=wrong-import-position


def file_time(context, path):
    """The modification time the extraction recorded for the file, as UTC; '' when none."""
    info = getattr(context.get_seeker(), 'file_infos', {}).get(path)
    stamp = getattr(info, 'modification_date', None)
    if not stamp:
        return ''
    try:
        return datetime.datetime.fromtimestamp(int(stamp), datetime.timezone.utc)
    except (ValueError, OverflowError, OSError, TypeError):
        return ''


def unique_files(context, label):
    """(path, bytes) of each file found, identical copies (same name, same bytes) under a second root once."""
    seen, out = set(), []
    for path in sorted(map(str, context.get_files_found())):
        if not pathlib.Path(path).is_file():
            continue
        try:
            raw = pathlib.Path(path).read_bytes()
        except OSError as ex:
            logfunc(f'{label}: skipping unreadable {path}: {ex}')
            continue
        key = (pathlib.PurePath(path).name, raw)
        if key not in seen:
            seen.add(key)
            out.append((path, raw))
    if out and all(file_time(context, p) == '' for p, _ in out):
        logfunc(f'{label}: the extraction recorded no file times; File Time stays empty')
    return out


@artifact_processor
def lexisBootBuildHeader(context):  # pylint: disable=invalid-name
    rows, sources = [], []
    for path, raw in unique_files(context, 'Boot Build Records - Last Header'):
        sources.append(path)
        stamp = file_time(context, path)
        for line in raw.decode('utf-8', 'backslashreplace').splitlines():
            if line.strip():
                field, sep, value = line.partition(': ')
                rows.append((stamp, field if sep else '', value if sep else line))
    return (('File Time (modified, UTC)', 'datetime'), 'Field', 'Value'), rows, '\n'.join(sources)
_REV = '085831a73904b703f937'
