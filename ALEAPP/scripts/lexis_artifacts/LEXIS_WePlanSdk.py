# LEXIS module (c) gk-forensics: free use as provided; its code may not be reused in other software - see LICENSE
"""LEXIS: the WePlan SDK, a network-measurement library apps embed (databases/weplan_sdk_data.db of the host app; seen
in Radarbot on a private sample). Every record it keeps (a location update, a call, a throughput sample, a ping, a
speed test...) carries the device position, the serving cell and the network state of that moment: a location history
with cells that no other module reads. Nothing is written."""
import datetime
import json
import re
import sqlite3

from scripts.artifacts.storagePathViews import unique_files
from scripts.ilapfuncs import artifact_processor, logfunc, open_sqlite_db_readonly

_PATHS = ('*/databases/weplan_sdk_data.db*',)
_PKG = re.compile(r'/(?:data|user(?:_de)?/\d+)/([^/]+)/databases/weplan_sdk_data\.db$')
_SEEN = ('Seen on a private sample (the SDK 4.13.5 inside com.vialsoft.radarbot_free); the record tables '
         'share one set of columns there, and a table without location and timestamp columns is skipped. ')


def _entry(name, description, notes, icon):
    return {'name': name, 'description': description, 'author': '@G33KF, Claude', 'creation_date': '2026-12-09',
            'last_update_date': '2026-12-09', 'requirements': 'none', 'category': 'Locations & Maps',
            'notes': _SEEN + notes, 'paths': _PATHS, 'output_types': 'standard', 'artifact_icon': icon}


__artifacts_v2__ = {
    'lexisWePlanRecords': _entry(
        'WePlan SDK - Locations and Cells',
        'Every record of the WePlan SDK with the device position, the serving cell and the network of that moment: '
        'location updates, calls, throughput samples, pings and the other tests',
        'One row per row of each record table (location_cell, pos, phone_call, global_throughput, ping, speedtest, '
        'web, video, youtube, traceroute, scan_wifi, wifi_group, as the database has them). Time is the record\'s '
        'timestamp (Unix ms) and Time Zone its timezone; Fix Time and the position are its location JSON '
        '(latitude, longitude, accuracy, altitude, speed, bearing, provider, isMock), so a position can be older '
        'than the record. The cell is the cell JSON (cell_fallback when it is empty): Radio Type as stored (2, 4 and 5 '
        'were seen, with GSM, LTE and NR identity fields), Cell ID is ci, cid or nci, Area is tac or lac, Signal is '
        'signalStrength.dbm, Timing Advance as stored. Wi-Fi is the connected network of the wifi JSON: the SDK keeps '
        'the BSSID with its last digit replaced by x and the SSID only as a hash, so Wi-Fi shows the BSSID as stored '
        'and the provider. SIM and network operators come from sim_connection_status. Details holds what the record '
        'table adds: the call type and durations of phone_call (as stored), the bytes and the app in the foreground '
        'of global_throughput, the destination of ping.',
        'map-pin'),
    'lexisWePlanWifiScans': _entry(
        'WePlan SDK - Wi-Fi Networks Scanned',
        'The Wi-Fi access points the WePlan SDK saw in its scans, with the time, BSSID, signal, frequency, security '
        'and the device position of the scan',
        'One row per access point of the scan_wifi JSON of pos, and of scan_wifi_data or wifi_data of the scan_wifi '
        'and wifi_group tables. BSSID as stored: the SDK replaces its last digit with x, so a BSSID names a device '
        'within 16 addresses. No SSID is stored. Time and position as in WePlan SDK - Locations and Cells.',
        'wifi'),
}

_RECORDS = ('location_cell', 'pos', 'phone_call', 'global_throughput', 'ping', 'speedtest', 'web', 'video', 'youtube',
            'traceroute', 'scan_wifi', 'wifi_group')


def _ms(value):
    try:
        return datetime.datetime.fromtimestamp(int(value) / 1000, datetime.timezone.utc) if value else ''
    except (OverflowError, ValueError, OSError, TypeError):
        return ''


def _json(text):
    try:
        value = json.loads(text) if text else None
    except (TypeError, ValueError):
        return {}
    return value if isinstance(value, (dict, list)) else {}


def _blank(value):
    return '' if value is None else value


def _app(path):
    match = _PKG.search(path.replace('\\', '/'))
    return match.group(1) if match else ''


def _stores(context):
    return sorted(p for p in unique_files(context) if p.endswith('weplan_sdk_data.db'))


def _tables(db):
    found = {}
    for (name,) in db.execute("SELECT name FROM sqlite_master WHERE type = 'table'"):
        if name in _RECORDS:
            columns = {r[1] for r in db.execute(f'PRAGMA table_info("{name}")')}
            if {'location', 'timestamp'} <= columns:
                found[name] = columns
    return found


def _cell(row):
    cell = _json(row.get('cell')) or _json(row.get('cell_fallback'))
    ident, signal = cell.get('identity') or {}, cell.get('signalStrength') or {}
    cid = next((ident.get(k) for k in ('ci', 'cid', 'nci') if ident.get(k) is not None), '')
    area = next((ident.get(k) for k in ('tac', 'lac') if ident.get(k) is not None), '')
    advance = signal.get('timingAdvance', signal.get('timingAdvanceMicros'))
    return (_blank(cell.get('type')), _blank(ident.get('operatorNameShort')), _blank(ident.get('mcc')),
            _blank(ident.get('mnc')), _blank(area), _blank(cid), _blank(signal.get('dbm')), _blank(advance))


def _position(row):
    loc = _json(row.get('location'))
    return (_ms(loc.get('timestamp')), _blank(loc.get('latitude')), _blank(loc.get('longitude')),
            _blank(loc.get('accuracy')), _blank(loc.get('altitude')), _blank(loc.get('speed')),
            _blank(loc.get('bearing')), _blank(loc.get('provider')),
            '' if loc.get('isMock') is None else str(loc.get('isMock')).lower())


def _details(table, row):
    if table == 'phone_call':
        rats = ('2g', '3g', '4g', '5g', 'wifi', 'unknown')
        spent = ', '.join(f'{r} {row.get("duration_" + r)} ms' for r in rats if row.get('duration_' + r))
        return (f'call type {_blank(row.get("phone_call_type"))} (as stored), call start '
                f'{_ms(row.get("timestamp_call_start"))}' + (f', {spent}' if spent else '')
                + f', VoLTE {_blank(row.get("volte"))}, VoWiFi {_blank(row.get("voWifi"))}')
    if table == 'global_throughput':
        return f'{_blank(row.get("bytes"))} bytes in {_blank(row.get("duration"))} ms'
    if table == 'ping':
        return f'ping {_blank(row.get("destination"))}'
    return ''


def _records(path):
    rows = []
    db = open_sqlite_db_readonly(path)
    db.row_factory = sqlite3.Row
    try:
        for table in _tables(db):
            for found in db.execute(f'SELECT * FROM "{table}"'):
                row = dict(found)  # a column this build lacks reads as None
                wifi, sim = _json(row.get('wifi')), _json(row.get('sim_connection_status'))
                rows.append((_ms(row['timestamp']), _blank(row.get('timezone')), table, _blank(row.get('trigger')),
                             *_position(row), *_cell(row), _blank(wifi.get('bssid')), _blank(wifi.get('wifiProvider')),
                             _blank(sim.get('simOperatorName')), _blank(sim.get('networkOperatorName')),
                             _blank(row.get('foreground_package_name')), _details(table, row)))
    finally:
        db.close()
    return rows


def _scans(path):
    rows = []
    db = open_sqlite_db_readonly(path)
    db.row_factory = sqlite3.Row
    try:
        for table, columns in _tables(db).items():
            lists = [c for c in ('scan_wifi', 'scan_wifi_data', 'wifi_data') if c in columns]
            for found in db.execute(f'SELECT * FROM "{table}"') if lists else ():
                row = dict(found)
                position = _position(row)
                for column in lists:
                    seen = _json(row[column])
                    for ap in seen if isinstance(seen, list) else []:
                        if isinstance(ap, dict):
                            rows.append((_ms(row['timestamp']), _blank(ap.get('bssid')), _blank(ap.get('rssi')),
                                         _blank(ap.get('frequency')), _blank(ap.get('channelWidth')),
                                         _blank(ap.get('security')), position[1], position[2], position[3],
                                         position[0], table))
    finally:
        db.close()
    return rows


def _run(context, read):
    rows, sources = [], []
    for path in _stores(context):
        try:
            found = read(path)
        except sqlite3.Error as ex:
            logfunc(f'WePlan SDK: {context.get_relative_path(path)}: {ex}')
            continue
        app, source = _app(str(path)), context.get_relative_path(path)
        rows += [(*r, app, source) for r in found]
        sources.append(str(path))
    return rows, '\n'.join(sources)


@artifact_processor
def lexisWePlanRecords(context):  # pylint: disable=invalid-name
    rows, source = _run(context, _records)
    headers = (('Time', 'datetime'), 'Time Zone', 'Record', 'Trigger', ('Fix Time', 'datetime'), 'Latitude',
               'Longitude', 'Accuracy (m)', 'Altitude (m)', 'Speed (as stored)', 'Bearing', 'Provider', 'Mock Location',
               'Radio Type (as stored)', 'Network Operator', 'MCC', 'MNC', 'Area (TAC/LAC)', 'Cell ID', 'Signal (dBm)',
               'Timing Advance (as stored)', 'Wi-Fi BSSID (as stored)', 'Wi-Fi Provider', 'SIM Operator',
               'Network Operator Name', 'Foreground App', 'Details', 'App', 'Source File')
    return headers, rows, source


@artifact_processor
def lexisWePlanWifiScans(context):  # pylint: disable=invalid-name
    rows, source = _run(context, _scans)
    headers = (('Time', 'datetime'), 'BSSID (as stored)', 'Signal (dBm)', 'Frequency (MHz)', 'Channel Width',
               'Security', 'Latitude', 'Longitude', 'Accuracy (m)', ('Fix Time', 'datetime'), 'Record', 'App',
               'Source File')
    return headers, rows, source
_REV = '8ade602e27d57ef6460b'
