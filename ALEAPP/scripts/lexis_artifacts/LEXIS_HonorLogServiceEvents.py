# LEXIS module (c) gk-forensics: free use as provided; its code may not be reused in other software - see LICENSE
__artifacts_v2__ = {
    "honorHiViewEvents": {
        "name": "HONOR - HiView Events (LogService)",
        "description": "Events of the HONOR (and Huawei) HiView event log (eventinfo files under log/LogService and "
                       "data/log/UserViewer, inside the zip files kept there too): event id, the time recorded "
                       "with each event, the package fields and every other field as recorded",
        "author": "@G33KF, Claude",
        "creation_date": "2026-11-03",
        "last_update_date": "2026-11-03",
        "requirements": "none",
        "category": "HONOR",
        "notes": "Each line of an eventinfo file is one JSON object; a line with Eventid, HappenTime and Ms is one "
                 "row. The other lines (one header object per file with Base, C1-C3, Cust, LogVersion, M1-M3, "
                 "ModuleVersion, OSVersion) are not rows. Files are read where they lie and inside the zip files "
                 "under the same folders, to three zip levels, without writing anything. The same line kept in "
                 "more than one file (a log and the zip it was later packed into) is one row; Copies counts the "
                 "files holding it and Source File names the first. HappenTime is printed as yyyyMMddHHmmss "
                 "without a zone and Ms as a number from 0 to 999, read here as its milliseconds. Happen Time "
                 "(UTC) is that local time converted with persist.sys.timezone from "
                 "data/property/persistent_properties, and is empty when that property is not in the extraction. "
                 "On a real extraction this was checked against the events that also carry SEND_TIME in Unix "
                 "milliseconds: Happen Time (UTC) was never earlier than SEND_TIME, most were within a minute of "
                 "it, some within the hour and some later; what the later ones record is not "
                 "established. The meaning "
                 "of an Eventid is not published by the vendor, so no event is named: Event ID is as recorded, "
                 "and the summary artifact lists for each id the fields its events carry. Package (as recorded) "
                 "is the first of PKG, PACKAGENAME, PACKAGE, PN, APP and APPNAME present on the line, and "
                 "Package Field says which; PNAMEID and PVERSIONID are as recorded. Every other field is in "
                 "Other Fields as KEY=value, objects and lists as JSON. The log is written by the system, so a "
                 "row is not evidence that a person used the device or the app, and the files hold only what "
                 "the system kept: an absent event is not evidence that it did not happen. Not read: "
                 "vibration_info, wifi_flow_record, bt_flow_record, chr_flow_record and power_flow_record "
                 "(comma or semicolon lists with no published layout), the tombstone and watchdog texts (read "
                 "by the crash artifacts where they are), enginelog and the hiview_*.db quota databases "
                 "(HiView's own upload bookkeeping). Tested on one real HONOR extraction, including lines "
                 "found again in a second file and header lines "
                 "(tier 1 for the file layout and the time conversion; event meanings not established).",
        "paths": ('*/log/LogService/*', '*/log/UserViewer/*', '*/property/persistent_properties'),
        "output_types": "standard",
        "artifact_icon": "activity",
    },
    "honorHiViewEventSummary": {
        "name": "HONOR - HiView Event Summary",
        "description": "One row per HiView event id: how many events, the first and last time recorded, the "
                       "fields the events carry and the packages they name",
        "author": "@G33KF, Claude",
        "creation_date": "2026-11-03",
        "last_update_date": "2026-11-03",
        "requirements": "none",
        "category": "HONOR",
        "notes": "Built from the rows of HONOR - HiView Events (LogService), with the same reading and the same "
                 "limits. Events counts distinct lines. Fields Recorded is the union of the keys of the id's "
                 "events, which is what an examiner can use to tell what an id records, since the vendor does "
                 "not publish the ids. Packages lists the distinct Package (as recorded) values, at most "
                 "20, with how many more there are.",
        "paths": ('*/log/LogService/*', '*/log/UserViewer/*', '*/property/persistent_properties'),
        "output_types": "standard",
        "artifact_icon": "list",
    },
}

import io
import json
import os
import zipfile

from scripts.dumpstate_reader import ZoneClock
from scripts.ilapfuncs import artifact_processor, logfunc
from scripts.lexis_artifacts.lexis_common import ZONE_PROPERTY, persist_timezones

PACKAGE_FIELDS = ('PKG', 'PACKAGENAME', 'PACKAGE', 'PN', 'APP', 'APPNAME')
OWN_FIELDS = ('Eventid', 'HappenTime', 'Ms', 'PNAMEID', 'PVERSIONID')
MAX_ZIP_DEPTH = 3
MAX_MEMBER_BYTES = 256 << 20
MAX_PACKAGES_LISTED = 20
_CACHE = {}


def _zone(files):
    """persist.sys.timezone from the persistent_properties files, '' when absent or when two files disagree."""
    zones = persist_timezones(files, 'HONOR HiView')
    if len(zones) > 1:
        logfunc(f'HONOR HiView: {len(zones)} different {ZONE_PROPERTY} values, no UTC time given')
        return ''
    return next(iter(zones), '')


def _is_eventinfo(name):
    return 'eventinfo' in os.path.basename(name).lower()


def _texts(path, data, depth=1):
    """(source label, bytes) of every eventinfo member of a zip, following zip members to MAX_ZIP_DEPTH levels."""
    try:
        archive = zipfile.ZipFile(io.BytesIO(data))
    except (zipfile.BadZipFile, ValueError) as ex:
        logfunc(f'HONOR HiView: {path} is not a readable zip ({ex})')
        return
    with archive:
        for info in archive.infolist():
            if info.is_dir() or info.file_size > MAX_MEMBER_BYTES:
                continue
            label = f'{path}!/{info.filename}'
            try:
                member = archive.read(info)
            except (zipfile.BadZipFile, RuntimeError, OSError, ValueError, NotImplementedError) as ex:
                logfunc(f'HONOR HiView: {label} not read ({ex})')
                continue
            if member[:4] == b'PK\x03\x04':
                if depth < MAX_ZIP_DEPTH:
                    yield from _texts(label, member, depth + 1)
            elif _is_eventinfo(info.filename):
                yield label, member


def _sources(context, files):
    """(source label, outer file, bytes) of every eventinfo text, loose or inside a zip."""
    for path in files:
        if os.path.basename(path) == 'persistent_properties' or not os.path.isfile(path):
            continue
        try:
            with open(path, 'rb') as f:
                head = f.read(4)
                if head != b'PK\x03\x04' and not _is_eventinfo(path):
                    continue
                data = head + f.read()
        except OSError as ex:
            logfunc(f'HONOR HiView: {os.path.basename(path)} not read ({ex})')
            continue
        label = context.get_relative_path(path)
        if data[:4] == b'PK\x03\x04':
            for inner, text in _texts(label, data):
                yield inner, path, text
        else:
            yield label, path, data


def _wall(happen, ms):
    """'YYYY-MM-DD HH:MM:SS.mmm' from HappenTime yyyyMMddHHmmss and Ms, '' when HappenTime is not that shape."""
    h = str(happen or '')
    if len(h) != 14 or not h.isdigit():
        return ''
    ms = str(ms if ms is not None else '')
    fraction = f'.{int(ms):03d}' if ms.isdigit() and int(ms) < 1000 else ''
    return f'{h[0:4]}-{h[4:6]}-{h[6:8]} {h[8:10]}:{h[10:12]}:{h[12:14]}{fraction}'


def _text(value):
    return value if isinstance(value, str) else json.dumps(value, ensure_ascii=False)


def _events(context):
    """Rows sorted by local time, the field names of each row's event, and the outer files that gave rows.

    Both artifacts read the same files, so the result is kept for the run."""
    files = sorted({str(f) for f in context.get_files_found()})
    key = tuple(files)
    if key in _CACHE:
        return _CACHE[key]
    zone = _zone(files)
    clock = ZoneClock(zone)
    if not clock.known:
        logfunc(f'HONOR HiView: no {ZONE_PROPERTY} in the extraction, Happen Time (UTC) left empty')
    seen = {}
    used = []
    headers = unreadable = 0
    for label, outer, data in _sources(context, files):
        for line in data.decode('utf-8', 'replace').splitlines():
            line = line.strip()
            if not line:
                continue
            if line in seen:
                seen[line][1] += 1
                continue
            try:
                event = json.loads(line)
            except ValueError:
                unreadable += 1
                continue
            if not isinstance(event, dict) or 'Eventid' not in event or 'HappenTime' not in event:
                headers += 1
                continue
            seen[line] = [(label, event), 1]
            if outer not in used:
                used.append(outer)
    if headers:
        logfunc(f'HONOR HiView: {headers} lines without Eventid and HappenTime (file headers) not reported')
    if unreadable:
        logfunc(f'HONOR HiView: {unreadable} lines that are not JSON (truncated or split) not reported')
    rows = []
    for (label, event), copies in seen.values():
        keys = tuple(event)
        wall = _wall(event.get('HappenTime'), event.get('Ms'))
        field = next((k for k in PACKAGE_FIELDS if k in event), '')
        other = '; '.join(f'{k}={_text(v)}' for k, v in event.items() if k not in OWN_FIELDS and k != field)
        rows.append((clock.to_utc(wall) if wall and clock.known else '', wall or _text(event.get('HappenTime')),
                     zone if wall and clock.known else '', _text(event.get('Eventid')),
                     _text(event[field]) if field else '', field, _text(event.get('PNAMEID', '')),
                     _text(event.get('PVERSIONID', '')), other, copies, label, keys))
    rows.sort(key=lambda r: (r[1], r[3], r[10]))
    _CACHE[key] = ([r[:-1] for r in rows], [r[-1] for r in rows], used)
    return _CACHE[key]


@artifact_processor
def honorHiViewEvents(context):
    data_headers = (('Happen Time (UTC)', 'datetime'), 'Happen Time (local, as recorded)', 'Time Zone Used',
                    'Event ID', 'Package (as recorded)', 'Package Field', 'PNAMEID', 'PVERSIONID', 'Other Fields',
                    'Copies', 'Source File')
    rows, _keys, used = _events(context)
    return data_headers, rows, '\n'.join(used)


@artifact_processor
def honorHiViewEventSummary(context):
    data_headers = ('Event ID', 'Events', ('First (UTC)', 'datetime'), ('Last (UTC)', 'datetime'),
                    'First (local, as recorded)', 'Last (local, as recorded)', 'Fields Recorded', 'Packages')
    rows, keys, used = _events(context)
    by_id = {}
    for row, fields in zip(rows, keys):
        entry = by_id.setdefault(row[3], {'n': 0, 'utc': [], 'local': [], 'fields': set(), 'packages': []})
        entry['n'] += 1
        if row[0]:
            entry['utc'].append(row[0])
        entry['local'].append(row[1])
        entry['fields'].update(fields)
        if row[4] and row[4] not in entry['packages']:
            entry['packages'].append(row[4])
    summary = []
    for event_id, e in sorted(by_id.items(), key=lambda x: -x[1]['n']):
        packages = e['packages'][:MAX_PACKAGES_LISTED]
        listed = ', '.join(packages) + (f' (and {len(e["packages"]) - len(packages)} more)'
                                        if len(e['packages']) > len(packages) else '')
        summary.append((event_id, e['n'], min(e['utc']) if e['utc'] else '', max(e['utc']) if e['utc'] else '',
                        min(e['local']), max(e['local']), ', '.join(sorted(e['fields'])), listed))
    return data_headers, summary, '\n'.join(used)
_REV = 'f7ce9a4a953e3b4a6cb4'
