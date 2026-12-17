# LEXIS module (c) gk-forensics: free use as provided; its code may not be reused in other software - see LICENSE
"""LEXIS: Samsung Secure Wi-Fi (com.samsung.android.fast), the system events its eventlog keeps: boots, shutdowns,
clock changes, tethering and Wi-Fi state changes, each with its time. Nothing is written."""
import datetime
import sqlite3

from scripts.artifacts.storagePathViews import unique_files
from scripts.ilapfuncs import artifact_processor, logfunc, open_sqlite_db_readonly

__artifacts_v2__ = {
    'lexisSamsungSecureWifiEvents': {
        'name': 'Samsung Secure Wi-Fi - System Events',
        'description': 'System broadcasts Samsung Secure Wi-Fi recorded with their time: boot completed, shutdown, '
                       'clock set, tethering state changed, Wi-Fi state changed and the others it listens to',
        'author': '@G33KF, Claude', 'creation_date': '2026-12-09', 'last_update_date': '2026-12-09',
        'requirements': 'none', 'category': 'Device Activity',
        'notes': 'One row per eventlog row of databases/secure_wifi.db. Time is time_stamp (Unix ms); Event is extra, '
                 'the Android intent action as stored (android.intent.action.TIME_SET is sent when the clock is set, '
                 'by the user or by the network; LOCKED_BOOT_COMPLETED at each boot; TETHER_STATE_CHANGED when '
                 'tethering or the hotspot changes state, the new state not stored). Event ID as stored. Seen on a '
                 'private sample (a Samsung phone): 7 actions, years of events; the app keeps no SSID with them. '
                 'Its other tables (wifi_sessions, accesspoint, app_searches) were empty there and are not read.',
        'paths': ('*/com.samsung.android.fast/databases/secure_wifi.db*',),
        'output_types': 'standard', 'artifact_icon': 'activity',
    },
}


def _ms(value):
    try:
        return datetime.datetime.fromtimestamp(int(value) / 1000, datetime.timezone.utc) if value else ''
    except (OverflowError, ValueError, OSError, TypeError):
        return ''


@artifact_processor
def lexisSamsungSecureWifiEvents(context):  # pylint: disable=invalid-name
    rows, sources = [], []
    for path in sorted(str(p) for p in unique_files(context) if str(p).endswith('secure_wifi.db')):
        try:
            db = open_sqlite_db_readonly(path)
            try:
                found = db.execute('SELECT time_stamp, extra, event_id, _id FROM eventlog ORDER BY time_stamp').fetchall()
            finally:
                db.close()
        except sqlite3.Error as ex:
            logfunc(f'Samsung Secure Wi-Fi: {context.get_relative_path(path)}: {ex}')
            continue
        source = context.get_relative_path(path)
        rows += [(_ms(t), extra or '', event, rid, source) for t, extra, event, rid in found]
        sources.append(path)
    headers = (('Time', 'datetime'), 'Event (as stored)', 'Event ID (as stored)', 'Row ID', 'Source File')
    return headers, rows, '\n'.join(sources)
_REV = '9ffa16f5f800f79a9f3d'
