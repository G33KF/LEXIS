"""LEXIS: syncAccounts, and the per-day sync statistics.

Account Sync Authorities, Sync Status - Authorities and Sync Status - Events are the public
scripts/artifacts/syncAccounts.py with lexis_artifacts/patches/syncAccounts.diff applied at run time
(lexis_common.extend): upstream merged the LEXIS reading of /data/system/sync/status, and LEXIS adds to Sync Status -
Authorities, after the public columns, the StatusInfo fields the public rows do not show (counters, today and yesterday,
per-source times, unknown fields), and reads a byte-identical status file once. When the patch no longer applies, the
public module runs under its own name. Sync Statistics - Days (/data/system/sync/stats), which the public module does
not read, is LEXIS's own key."""
import datetime
import os
import pathlib

from scripts.ilapfuncs import artifact_processor, logfunc
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'syncAccounts')

__artifacts_v2__['lexisSyncStatistics'] = {
    'name': 'Sync Statistics - Days',
    'description': 'Per-day counts of successful and failed syncs, all accounts together, from /data/system/sync/stats',
    'author': '@G33KF, Claude', 'creation_date': '2026-11-15', 'last_update_date': '2026-12-14',
    'requirements': 'none', 'category': 'Accounts & Credentials',
    'notes': 'One row per DayStats of /data/system/sync/stats (SyncStatisticsProto, AOSP frameworks/base '
             'android-12.0.0_r1, core/proto/android/server/syncstorageengine.proto, and SyncStorageEngine.java '
             'STATISTICS_FILE_NAME "stats", getCurrentDayLocked). Day (as stored) is the day of the year (1 for 1 '
             'January) plus the days from 1970 to 1 January of that year, both on a GMT+0 calendar, so the day is a '
             'UTC day whatever the device time zone; Date (derived, UTC) is 1970-01-01 plus Day - 1 days. Success and '
             'failure times are sums of elapsed time as stored (milliseconds consistent, not proven). A missing count '
             'is 0 (protobuf default). No account or authority is recorded per day. Only the public Android 12 image '
             '(Pixel 3) was read, 28 days; a vendor build may differ. The older stats.bin (before Android 12) is not '
             'read. A copy under data_mirror, or a second copy with identical bytes, is read once. The per-authority '
             'records of the same folder are in Sync Status - Authorities and Sync Status - Events.',
    'paths': ('*/system/sync/stats',),
    'output_types': 'standard', 'artifact_icon': 'bar-chart-2',
    'sample_data': {'public_android_12': 'Android 12 | 28 rows'},
}


def day_records(data):
    """(day, success count, success time, failure count, failure time) per DayStats of a stats file."""
    out = []
    for number, value in base._fields(data):  # pylint: disable=protected-access
        if number != 1:
            continue
        day = {n: v for n, v in base._fields(value) if isinstance(v, int)}  # pylint: disable=protected-access
        out.append((day.get(1, 0), day.get(2, 0), day.get(3, 0), day.get(4, 0), day.get(5, 0)))
    return out


def _stats_files(context):
    """(path, bytes) of the stats files found, a data_mirror copy skipped and byte-identical copies read once."""
    seen, out = set(), []
    for path in sorted(map(str, context.get_files_found())):
        parts = pathlib.PurePath(path.replace('\\', '/')).parts
        if parts[-1] != 'stats' or 'data_mirror' in parts or not os.path.isfile(path):
            continue
        try:
            with open(path, 'rb') as handle:
                data = handle.read()
        except OSError as ex:
            logfunc(f'Sync Statistics: cannot read {path}: {type(ex).__name__}')
            continue
        if data not in seen:
            seen.add(data)
            out.append((path, data))
    return out


@artifact_processor
def lexisSyncStatistics(context):  # pylint: disable=invalid-name
    data_list, sources = [], []
    for path, data in _stats_files(context):
        try:
            days = day_records(data)
        except ValueError as ex:
            logfunc(f'Sync Statistics: {path} does not parse: {ex}')
            continue
        sources.append(path)
        for day, ok_count, ok_time, fail_count, fail_time in days:
            try:
                date = (datetime.date(1970, 1, 1) + datetime.timedelta(days=day - 1)).isoformat()
            except OverflowError:
                date = ''
            data_list.append((date, day, ok_count, ok_time, fail_count, fail_time))
    headers = ('Date (derived, UTC)', 'Day (as stored)', 'Successful Syncs', 'Success Time (as stored)',
               'Failed Syncs', 'Failure Time (as stored)')
    return headers, data_list, '\n'.join(sources)
