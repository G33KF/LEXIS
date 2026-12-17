# LEXIS module (c) gk-forensics: free use as provided; its code may not be reused in other software - see LICENSE
"""LEXIS: Samsung Find My Mobile (com.samsung.android.fmm) keeps in databases/fmevalue.db a table, fmescandvcinfo,
whose name and columns (scantime, privid, rssi) suggest scanned devices; what a row records beyond that is not
established. No upstream module reads this database (checked 2026-12-09). Nothing is written."""
import re
import sqlite3

from scripts.artifacts.storagePathViews import unique_files
from scripts.ilapfuncs import artifact_processor, convert_unix_ts_to_utc, logfunc, open_sqlite_db_readonly
from scripts.lexis_artifacts.LEXIS_BluetoothStores import _file_time

_USER = re.compile(r'/user(?:_de)?/(\d+)/')
_COLUMNS = ('privid', 'type', 'venderid', 'rssi', 'maxRssi', 'hopCnt', 'scanCnt', 'ver', 'paired', 'uwb',
            'onlinemode', 'e2ee', 'servicedata', 'battery')

__artifacts_v2__ = {
    'lexisSamsungFmmScans': {
        'name': 'Samsung Find My Mobile - Scanned devices',
        'description': "The rows of table fmescandvcinfo of Samsung Find My Mobile's fmevalue.db, read by the table "
                       'and column names as scanned devices: scantime, the stored id (privid) and rssi',
        'author': '@G33KF, Claude', 'creation_date': '2026-12-09', 'last_update_date': '2026-12-09',
        'requirements': 'none', 'category': 'Bluetooth Connections',
        'notes': 'Seen on a private sample. One row per row of fmescandvcinfo. Scan Time and savetime are scantime '
                 'and savetime read as Unix time (the values seen are milliseconds and fall in a plausible span); what savetime '
                 'marks beyond its name is not established. Every other column is shown as stored under its own '
                 'name: what privid, type, venderid, hopCnt, scanCnt, ver, paired, uwb, onlinemode, e2ee, maxRssi and battery mean is '
                 'not established beyond the column names, rssi is a signal by its name only, and servicedata is '
                 'not decoded. The table has no location column. '
                 'No upstream module reads fmevalue.db.',
        'paths': ('*/com.samsung.android.fmm/databases/fmevalue.db*',),
        'output_types': 'standard',
        'artifact_icon': 'radar',
    },
}


def _read(path):
    db = open_sqlite_db_readonly(path)
    try:
        if not db.execute("SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'fmescandvcinfo'").fetchone():
            return []
        return db.execute(f'SELECT scantime, savetime, {", ".join(_COLUMNS)} FROM fmescandvcinfo').fetchall()
    finally:
        db.close()


@artifact_processor
def lexisSamsungFmmScans(context):  # pylint: disable=invalid-name
    rows, sources = [], []
    for path in sorted(str(p) for p in unique_files(context) if str(p).endswith('fmevalue.db')):
        try:
            found = _read(path)
        except sqlite3.Error as error:
            logfunc(f'Samsung Find My Mobile: {context.get_relative_path(path)} ({type(error).__name__}: {error})')
            continue
        user = _USER.search(path.replace('\\', '/'))
        file_time, source = _file_time(context, path), context.get_relative_path(path)
        rows += [(convert_unix_ts_to_utc(r[0]), convert_unix_ts_to_utc(r[1]), user.group(1) if user else '',
                  *('' if v is None else v for v in r[2:]), source, file_time) for r in found]
        sources.append(path)
    headers = (('Scan Time', 'datetime'), ('savetime', 'datetime'), 'Android User', *_COLUMNS, 'Source File',
               ('fmevalue.db File Time (seeker)', 'datetime'))
    return headers, rows, '\n'.join(sources)
_REV = 'fdaf6c7ff1f1e6031589'
