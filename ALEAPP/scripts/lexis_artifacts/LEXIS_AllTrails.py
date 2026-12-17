"""LEXIS: allTrails, and the AllTrails stores no public module reads.

Trackpoints, Recorded Activities, Photos and User are the public scripts/artifacts/allTrails.py with
lexis_artifacts/patches/allTrails.diff applied at run time (lexis_common.extend): every column read through the
spelling the table has, NULL for one it lacks (the public module does so for the three columns the older schema lacks),
one read per Android user, the LEXIS columns after the upstream ones. Here each also gets the deleted records of databases/alltrails carved
(lexis_carving.with_carving): the 210 trackpoints of that image are all carved. When the patch no longer applies, the
public module runs under its own name. LEXIS's own keys: the route and track geometry of polylines, the reviews and
saved lists of the same database, the Lifeline safety store (lifeline.db), the location fixes of the app log, the
analytics sessions (com.amplitude.api) and the preferences."""
# Imports the patch adds, named here so the PyInstaller build bundles them (packaging/build.py).
# pylint: disable=unused-import
import json
import math
# pylint: enable=unused-import
import re
import sqlite3
from datetime import datetime, timedelta, timezone
from xml.etree import ElementTree

from scripts.ilapfuncs import artifact_processor, logfunc, open_sqlite_db_readonly
from scripts.lexis_artifacts.lexis_common import HERE, extend, load

__artifacts_v2__ = {}
base = extend(globals(), 'allTrails')
tables = load(HERE / 'lexis_tables.py', 'lexis_tables_helper_alltrails')


def _carved(key):
    """The patched artifact key with the deleted records of each databases/alltrails carved."""
    run = getattr(base, key).__wrapped__

    def artifact(context):
        return tables.carving.with_carving(run, context, key, tables.stores(context, 'alltrails'))
    artifact.__name__ = artifact.__qualname__ = key
    return artifact_processor(artifact)


for _key in list(__artifacts_v2__):  # empty when the patch no longer applies
    __artifacts_v2__[_key]['notes'] += ' Deleted records are carved and marked in Record Status (lexis_carving).'
    globals()[_key] = _carved(_key)

_DB = ('*/com.alltrails.alltrails/databases/alltrails*',)
_LIFELINE = ('*/com.alltrails.alltrails/databases/lifeline.db*',)
_STORE = ('Read from databases/alltrails (its -wal and -shm sidecars travel with it). ')
_TESTED = (' Tested (tier 1) on the public Android 12 image (Pixel 3), databases/alltrails: users 79 rows, maps 29, '
           'polylines 6, trail_photos 47, reviews 65, trackpoints 0 live (210 carved).')


def _entry(name, description, notes, icon, rows, paths=_DB, output='standard', alltrails_db=True):
    notes = _STORE + notes + _TESTED if alltrails_db else notes
    return {'name': name, 'description': description, 'author': '@G33KF, Claude', 'creation_date': '2026-11-14',
            'last_update_date': '2026-11-14', 'requirements': 'none', 'category': 'Health & Fitness',
            'notes': notes, 'paths': paths, 'output_types': output, 'artifact_icon': icon,
            'sample_data': {'public_android_12': f'Android 12 | {rows}'}}


__artifacts_v2__.update({
    'alltrails_route_points': _entry(
        'AllTrails - Map and Track Points',
        'Every point of the route and track geometry AllTrails keeps for each saved or recorded map, with the map, '
        'its owner, the point number, the coordinates and the elevation',
        'One row per point of polylines.points_data, decoded with the encoded polyline algorithm (signed deltas, '
        '5-bit groups; Google Maps Platform, Encoded Polyline Algorithm Format, tier 2) at 1e5 degrees per unit. '
        'Tier 1: on the public Android 12 image the 6 polylines decode to 2,865 points, all in one region, and the '
        'length of each decoded line is within 0.2 % of the distanceTotal stored for its map on 6 of 6. Elevation is '
        'the second value of each pair of elevation_data (the same encoding, 1e5 per unit, the first value advancing '
        'by 100 per point), present when the pair count equals the point count (6 of 6); its range agrees with '
        'elevation_min and elevation_max of line_geo_stats on the 2 lines that carry them; unit as stored. No time is '
        'stored per point, so no point is timed and the artifact writes no KML and no timeline: Map Created (UTC, '
        'not a point time) is the map\'s created_at as text (its zone offset applied; UTC when it ends in Z). Map '
        'Type is maps.type: track (a recording) or map (a route). On the image 2 of 6 polylines (1,218 points) are '
        'recordings of the account; 3 (1,263 points) are trail maps with no owner that the app downloaded and 1 '
        '(384 points) a map of the account whose original_map_remote_id names one of them, with identical '
        'geometry: those are routes, not places the device went. Account is Yes when the owner\'s remote_id is the '
        'user_id of sync_status_overall or userlists. A carved polyline can be cut; its points are reported as far '
        'as they decode.',
        'map', '2865 rows'),
    'alltrails_reviews': _entry(
        'AllTrails - Reviews',
        'Trail reviews held by AllTrails, with the time, trail, rating, comment, author, the account\'s own marked, '
        'and the recording a review is attached to',
        'One row per reviews row. Created is created_at (Z, UTC; equal to date on 65 of 65, date used when created_at '
        'is empty). Author joins user_id to users.remote_id (65 of 65); Account as in AllTrails - User (1 of 65). '
        'Recording joins associated_recording_remote_id to maps.remote_id (12 of the 44 that carry one resolve). '
        'Activity is the trail_attributes name of activity_id. Reviews of other users are the trail\'s public '
        'reviews the app downloaded.',
        'star', '65 rows'),
    'alltrails_lists': _entry(
        'AllTrails - Saved Lists',
        'Items of the account\'s AllTrails lists (Favorite, Completed and the others), with the list, the item type '
        'and the trail it names',
        'Read from UserListItem2 (current builds) and userlistitems (older builds, 0 rows here; tier 3), joined to '
        'userlists through the local list id and to trails through the item remote id (2 of 2 resolve). All 3 '
        'userlists rows carry the account\'s user id. Created is the old table\'s created_at (UserListItem2 has no '
        'time): empty here. Membership of a Completed list is what the app recorded, not proof of a visit.',
        'list', '2 rows'),
    'alltrails_lifelines': _entry(
        'AllTrails - Lifeline Safety Sharing',
        'AllTrails Lifeline sessions (a recording shared with safety contacts) and the contacts saved for them',
        'Read from lifeline.db: one row per lifeline and contact (lifelines joined to contacts through '
        'lifeline_contacts), and one per contact linked to no lifeline. Times are the stored texts (format not '
        'observed). Messages Queued counts lifeline_messages of the lifeline. Tier 3: all tables are empty on the '
        'public Android 12 image (0 rows, checked, write-ahead log applied); the columns are the build\'s own CREATE '
        'statements. The app log of the image holds 611 LifelineUpdater and 147 LifelineMessageService lines '
        '(21 report an upload call that returned true, 21 others nothing to send): whether a Lifeline was shared is not '
        'established, and the database keeps none of it.',
        'shield', '0 rows (tables empty, checked)', paths=_LIFELINE, alltrails_db=False),
    'alltrails_lifeline_messages': _entry(
        'AllTrails - Lifeline Messages',
        'Messages AllTrails queued for the safety contacts of a Lifeline, with the queued time, text, level and the '
        'position stored with each',
        'Read from lifeline_messages of lifeline.db. Queued is the stored text, Level is as stored. Tier 3: the table '
        'is empty on the public Android 12 image (0 rows, checked).',
        'message-circle', '0 rows (table empty, checked)', paths=_LIFELINE, alltrails_db=False),
    'alltrails_log_location_fixes': _entry(
        'AllTrails - Log Location Fixes',
        'Device position fixes AllTrails wrote to its own log, the fixes of a recording marked, with the fix time, '
        'coordinates, accuracy, altitude, speed and bearing',
        'Read from files/logs/AllTrails*.txt (the current log and the dated rotated logs): one row per line tagged '
        'LocFix or LocFixRec whose message is a JSON fix. Fix Time is t, Unix epoch milliseconds: the log\'s own '
        'line time, a zoneless local time kept as text, is t minus 5 hours on 3,612 of 3,612 lines, the offset the '
        'account\'s recordings store with their created_at. la and ln are degrees; hA, a, vA, s and b (accuracy, '
        'altitude, vertical accuracy, speed, bearing by their names), pvdr and eRN (elapsed realtime, nanoseconds by '
        'its name) are as stored. Tier 1 on the public Android 12 image: 3,612 fixes, all in 1 of the 13 log files, '
        '565 tagged LocFixRec and 3,047 LocFix. The 565 LocFixRec fixes are one recording of the account: they '
        'span its stored total time within 1 s, the first falls 1 s after its created_at, the TrackRecorder logs '
        '565 saved track points, and the 210 carved trackpoints all carry a LocFixRec time. LocFix lines are fixes '
        'the app took outside that recording; the log does not say which screen asked. Provider and Vertical '
        'Accuracy are empty or 0 on 565 of 3,612, Speed 0 on 690, Bearing 0 on 569. A line repeated in the log is '
        'reported each time (2 here). Lines of other tags are not reported.',
        'navigation', '3612 rows', paths=('*/com.alltrails.alltrails/files/logs/AllTrails*',), output='all',
        alltrails_db=False),
    'alltrails_app_sessions': _entry(
        'AllTrails - App Sessions',
        'Times the AllTrails app was in use as its analytics library recorded them: event time, session start, '
        'event type and the account id',
        'Read from databases/com.amplitude.api: one row per identifys and events row (event JSON) and one per '
        'long_store previous_session_id and last_event_time. Event Time is timestamp and Session Start is '
        'session_id, Unix epoch milliseconds (an Amplitude session id is the start time of the session in '
        'milliseconds: Amplitude Android SDK documentation, tier 2; on the image each session id equals the timestamp '
        'of the first event of its session on 3 of 3 sessions and no timestamp precedes its session id on 4 of 4 '
        'events). User ID is the remote id of the account the users table marks on 4 of 4. last_event_time is not '
        'earlier than any event. Tier 1 on the public Android 12 image: 6 rows (identifys 4, events 0, long_store '
        '2). The SDK sends and deletes its events, so these are the last ones only, not a usage history.',
        'clock', '6 rows', paths=('*/com.alltrails.alltrails/databases/com.amplitude.api*',),
        alltrails_db=False),
    'alltrails_preferences': _entry(
        'AllTrails - Preferences',
        'The AllTrails settings that tell something about the device\'s use: the last known location, the launch '
        'count, the last activity type, the recorder state and the install time',
        'Read from shared_prefs/com.alltrails.alltrails_preferences.xml: one row per kept key. Last known location '
        'is LAST_KNOWN_LOCATION_LAT and _LNG, floats with no time: on the image it lies within 1 m of a fix of the '
        'app log (321 fixes within 50 m) but not at the last one, so when it was stored is unknown. '
        'io.embrace.installtimestamp is Unix epoch milliseconds by its magnitude, set by the Embrace SDK: on the '
        'image it precedes every log fix and analytics event but not the earliest map created_at (maps come from '
        'the account and can be older), so it is not the account\'s start. The other values are as stored; their '
        'meaning is the key name only. Keys not kept: price lists, cookies, an encrypted thumbnail, migration flags '
        'and SDK state. Tier 1 on the public Android 12 image: 11 rows (the location and 10 keys).',
        'settings', '11 rows', paths=('*/com.alltrails.alltrails/shared_prefs/'
                                              'com.alltrails.alltrails_preferences.xml*',),
        alltrails_db=False),
})

_blank = tables.blank
_WHEN = re.compile(r'(\d{4})-(\d\d)-(\d\d)T(\d\d):(\d\d):(\d\d)(?:\.(\d+))?(Z|[+-]\d\d:?\d\d)?')


def _when(text):
    """An ISO time with a Z or an offset as UTC; '' for a zoneless or unreadable text (a local time is not UTC)."""
    match = _WHEN.match(str(text or ''))
    if not match or not match.group(8):
        return ''
    parts = match.groups()
    try:
        value = datetime(*map(int, parts[:6]), int((parts[6] or '0')[:6].ljust(6, '0')), timezone.utc)
    except ValueError:
        return ''
    zone = parts[7].replace(':', '')
    if zone != 'Z':
        value -= (1 if zone[0] == '+' else -1) * timedelta(hours=int(zone[1:3]), minutes=int(zone[3:5]))
    return value


_ms = tables.exact  # Unix milliseconds as UTC with the fraction kept


def _have(db, table):
    return {row[1] for row in db.execute(f'PRAGMA table_info("{table}")')}


def _cols(db, table, alias, wanted):
    """alias.column for each wanted spelling the table has (a tuple: the first it has), NULL for one it lacks."""
    have, out = _have(db, table), []
    for want in wanted:
        names = (want,) if isinstance(want, str) else want
        found = next((n for n in names if n in have), None)
        out.append(f'{alias}.{found}' if found else 'NULL')
    return ', '.join(out)


def _need(db, table):
    if not _have(db, table):
        raise sqlite3.OperationalError(f'no {table} table')


def _account(db, remote_id):
    """SQL: 'Yes' when remote_id is the account's (the user_id of sync_status_overall or userlists)."""
    found = [f'SELECT user_id FROM {t}' for t in ('sync_status_overall', 'userlists') if 'user_id' in _have(db, t)]
    return f"CASE WHEN {remote_id} IN ({' UNION '.join(found)}) THEN 'Yes' ELSE '' END" if found else "''"


def _place(*parts):
    return ', '.join(str(p) for p in parts if p not in (None, ''))


# --- polylines: the points of each map ---------------------------------------------------------------------------

def decode_polyline(text):
    """The signed integers of an encoded polyline text; a value cut at the end is dropped."""
    values, value, shift = [], 0, 0
    for char in str(text or ''):
        chunk = ord(char) - 63
        if chunk < 0 or chunk > 63:
            break
        value |= (chunk & 0x1f) << shift
        shift += 5
        if chunk < 0x20:
            values.append(~(value >> 1) if value & 1 else value >> 1)
            value, shift = 0, 0
    return values


def pairs(text):
    """The running sums of the (first, second) values of an encoded polyline: one pair per point."""
    values, out, first, second = decode_polyline(text), [], 0, 0
    for i in range(0, len(values) - 1, 2):
        first, second = first + values[i], second + values[i + 1]
        out.append((first, second))
    return out


def _points_sql(db):
    _need(db, 'polylines')
    joins, line_type = '', 'NULL'
    if _have(db, 'line_segments') and _have(db, 'lines'):
        joins = ' LEFT JOIN line_segments s ON s.polyline_id = p._id LEFT JOIN lines l ON l._id = s.line_id'
        line_type = 'l.type'
    return (f"SELECT m.created_at, p.map_id, {_cols(db, 'maps', 'm', ('type', 'name'))}, u.user_name, "
            f"{_account(db, 'u.remote_id')}, {line_type}, p._id, p.points_data, p.elevation_data "
            f"FROM polylines p LEFT JOIN maps m ON m._id = p.map_id LEFT JOIN users u ON u._id = m.user_id{joins} "
            f"ORDER BY p._id")


def _route_rows(record, source):
    points = pairs(record[8])
    heights = pairs(record[9])
    heights = [h[1] / 1e5 for h in heights] if len(heights) == len(points) else [''] * len(points)
    created = _when(record[0])
    head = (created.isoformat() if created else '', _blank(record[0]), _blank(record[1]), _blank(record[2]),
            _blank(record[3]),
            _blank(record[4]), record[5], _blank(record[6]), record[7])
    return [head + (n, round(lat / 1e5, 5), round(lon / 1e5, 5), height, source)
            for n, ((lat, lon), height) in enumerate(zip(points, heights), 1)]


_POINT_HEADERS = ('Map Created (UTC, not a point time)', 'Map Created (as stored)', 'Map ID', 'Map Type', 'Map Name',
                  'Owner', 'Account', 'Line Type', 'Polyline ID', 'Point', 'Latitude', 'Longitude',
                  'Elevation (as stored)', 'Source File')


def _route_run(context):
    rows, sources = [], []
    for path in tables.stores(context, 'alltrails'):
        db = open_sqlite_db_readonly(path)
        if db is None:
            continue
        try:
            found = db.execute(_points_sql(db)).fetchall()
        except sqlite3.Error as ex:
            logfunc(f'AllTrails polylines: {context.get_relative_path(path)}: {ex}')
            continue
        finally:
            db.close()
        sources.append(path)
        for record in found:
            rows += _route_rows(record, context.get_relative_path(path))
    return _POINT_HEADERS, rows, '\n'.join(sources)


@artifact_processor
def alltrails_route_points(context):
    return tables.carving.with_carving(_route_run, context, 'alltrails_route_points',
                                       tables.stores(context, 'alltrails'))


# --- reviews -------------------------------------------------------------------------------------------------------

_REVIEW_IDS = ('associated_recording_remote_id', 'activity_id', 'user_id', 'trail_id', 'remote_id', '_id')


def _reviews_sql(db):
    _need(db, 'reviews')
    trail = ('t.name', ' LEFT JOIN trails t ON t.remote_id = r.trail_id') if _have(db, 'trails') else ('NULL', '')
    activity = (('a.name', " LEFT JOIN trail_attributes a ON a._id = r.activity_id AND a.type = 'activity'")
                if _have(db, 'trail_attributes') else ('NULL', ''))
    recording = (('m.name', ' LEFT JOIN maps m ON m.remote_id = r.associated_recording_remote_id')
                 if 'associated_recording_remote_id' in _have(db, 'reviews') and _have(db, 'maps') else ('NULL', ''))
    return (f"SELECT {_cols(db, 'reviews', 'r', ('created_at', 'date', 'trail_name', 'rating', 'comment'))}, "
            f"{trail[0]}, u.user_name, {_account(db, 'r.user_id')}, {activity[0]}, {recording[0]}, "
            f"{_cols(db, 'reviews', 'r', _REVIEW_IDS)} FROM reviews r LEFT JOIN users u ON u.remote_id = r.user_id"
            f"{trail[1]}{activity[1]}{recording[1]}")


def _review(_context, r):
    return (_when(r[0]) or _when(r[1]), _blank(r[0] or r[1]), _blank(r[5] or r[2]), _blank(r[3]), _blank(r[4]),
            _blank(r[6]), r[7], _blank(r[8]), _blank(r[9]), *(_blank(v) for v in r[10:16]))


tables.table_artifact(globals(), 'alltrails_reviews', 'alltrails',
                      (('Created', 'datetime'), 'Created (as stored)', 'Trail', 'Rating', 'Comment', 'Author',
                       'Account', 'Activity', 'Recording', 'Recording Remote ID', 'Activity ID (as stored)',
                       'Author Remote ID', 'Trail Remote ID', 'Review Remote ID', 'Record ID'),
                      _reviews_sql, _review, 'AllTrails reviews')


# --- saved lists ---------------------------------------------------------------------------------------------------

def _lists_sql(db):
    lists, trails, parts = _have(db, 'userlists'), _have(db, 'trails'), []
    names = 'l.name, l.type, l.privacy' if lists else 'NULL, NULL, NULL'

    def join(column):
        return f' LEFT JOIN userlists l ON l._id = i.{column}' if lists else ''

    def trail(column):
        return f'(SELECT name FROM trails WHERE remote_id = i.{column})' if trails else 'NULL'
    if _have(db, 'UserListItem2'):
        parts.append(f"SELECT NULL, {names}, i.type, i.itemRemoteId, {trail('itemRemoteId')}, i.sortOrder, "
                     f"i.remoteId, 'UserListItem2', i.id FROM UserListItem2 i{join('listLocalId')}")
    if _have(db, 'userlistitems'):
        parts.append(f"SELECT i.created_at, {names}, i.type, COALESCE(i.trail_remote_id, i.item_ref_id), "
                     f"{trail('trail_remote_id')}, i.sort_order, i.remote_id, 'userlistitems', i._id "
                     f"FROM userlistitems i{join('list_id')}")
    if not parts:
        raise sqlite3.OperationalError('no UserListItem2 or userlistitems table')
    return ' UNION ALL '.join(parts)


def _list_item(_context, r):
    return (_when(r[0]), *(_blank(v) for v in r[1:11]))


tables.table_artifact(globals(), 'alltrails_lists', 'alltrails',
                      (('Created', 'datetime'), 'List', 'List Type', 'List Privacy', 'Item Type', 'Item Remote ID',
                       'Trail', 'Sort Order', 'Item Remote Record ID', 'Record Source', 'Record ID'),
                      _lists_sql, _list_item, 'AllTrails lists')


# --- lifeline.db ---------------------------------------------------------------------------------------------------

_CONTACT = ('c.displayName, c.firstName, c.lastName, c.phoneNumber, c.emailAddress, c.description, '
            'c.contactErrorStatus')


def _lifelines_sql(db):
    for table in ('lifelines', 'contacts', 'lifeline_contacts'):
        _need(db, table)
    messages = ('(SELECT count(*) FROM lifeline_messages g WHERE g.lifelineLocalId = f.id)'
                if _have(db, 'lifeline_messages') else 'NULL')
    life = 'f.startTime, f.endTime, f.timeMarkedSafe, f.activityUid, f.mapRemoteId'
    return (f"SELECT {life}, {_CONTACT}, {messages}, f.remoteId, f.dataUid, f.id, c.id FROM lifelines f "
            f"LEFT JOIN lifeline_contacts k ON k.lifelineLocalId = f.id "
            f"LEFT JOIN contacts c ON c.id = k.contactLocalId "
            f"UNION ALL SELECT NULL, NULL, NULL, NULL, NULL, {_CONTACT}, NULL, NULL, NULL, NULL, c.id FROM contacts c "
            f"WHERE c.id NOT IN (SELECT contactLocalId FROM lifeline_contacts)")


def _lifeline(_context, r):
    return (*(_blank(v) for v in r[:5]), _blank(r[5]) or ' '.join(str(p) for p in r[6:8] if p),
            *(_blank(v) for v in r[8:17]))


tables.table_artifact(globals(), 'alltrails_lifelines', 'lifeline.db',
                      ('Start (as stored)', 'End (as stored)', 'Marked Safe (as stored)', 'Activity (as stored)',
                       'Map Remote ID', 'Contact', 'Contact Phone', 'Contact E-mail', 'Contact Description',
                       'Contact Error Status (as stored)', 'Messages Queued', 'Lifeline Remote ID', 'Lifeline Data UID',
                       'Lifeline ID', 'Contact ID'),
                      _lifelines_sql, _lifeline, 'AllTrails lifelines')


_MESSAGE = ('queuedAt', 'text', 'latitude', 'longitude', 'level', 'lifelineLocalId', 'isMarkedForSync', 'id')


def _messages_sql(db):
    _need(db, 'lifeline_messages')
    return f"SELECT {_cols(db, 'lifeline_messages', 'g', _MESSAGE)} FROM lifeline_messages g"


def _message(_context, r):
    lat, lon = tables.place(r[2], r[3])
    return (_blank(r[0]), _blank(r[1]), lat, lon, *(_blank(v) for v in r[4:8]))


tables.table_artifact(globals(), 'alltrails_lifeline_messages', 'lifeline.db',
                      ('Queued (as stored)', 'Text', 'Latitude', 'Longitude', 'Level (as stored)', 'Lifeline ID',
                       'Marked For Sync (as stored)', 'Message ID'),
                      _messages_sql, _message, 'AllTrails lifeline messages')


# --- app log: location fixes ---------------------------------------------------------------------------------------

_LOG_FIX = re.compile(r'^(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d,\d{3}) \w+ \[[^\]]*\] (LocFixRec|LocFix): (\{.*\})\s*$')
_FIX = ('hA', 'a', 'vA', 's', 'b', 'pvdr', 'eRN')


def log_fixes(path, source):
    """One row per LocFix / LocFixRec line of an AllTrails log whose message is a JSON fix."""
    rows = []
    with open(path, encoding='utf-8', errors='replace') as log:
        for number, line in enumerate(log, 1):
            match = _LOG_FIX.match(line)
            fix = tables.json_of(match.group(3)) if match else None
            if not fix:
                continue
            lat, lon = tables.place(fix.get('la'), fix.get('ln'))
            rows.append((_ms(fix.get('t')), match.group(1), match.group(2), lat, lon,
                         *(_blank(fix.get(k)) for k in _FIX), number, source))
    return rows


@artifact_processor
def alltrails_log_location_fixes(context):
    rows, paths = [], tables.stores(context, 'AllTrails*.txt')
    for path in paths:
        try:
            rows += log_fixes(path, context.get_relative_path(path))
        except OSError as ex:
            logfunc(f'AllTrails log: {context.get_relative_path(path)}: {ex}')
    headers = (('Fix Time', 'datetime'), 'Log Time (as stored, local)', 'Log Tag', 'Latitude', 'Longitude',
               'Accuracy (as stored)', 'Altitude (as stored)', 'Vertical Accuracy (as stored)', 'Speed (as stored)',
               'Bearing (as stored)', 'Provider', 'Elapsed Realtime (as stored, ns)', 'Log Line', 'Source File')
    return headers, rows, '\n'.join(paths)


# --- com.amplitude.api: app sessions -------------------------------------------------------------------------------

def _sessions_sql(db):
    parts = [f"SELECT '{t}', id, event, NULL FROM {t}" for t in ('identifys', 'events') if _have(db, t)]
    if 'key' in _have(db, 'long_store'):
        parts.append("SELECT 'long_store', NULL, key, value FROM long_store "
                     "WHERE key IN ('previous_session_id', 'last_event_time')")
    if not parts:
        raise sqlite3.OperationalError('no identifys, events or long_store table')
    return ' UNION ALL '.join(parts)


def _session(_context, r):
    if r[0] == 'long_store':
        last = r[2] == 'last_event_time'
        return (_ms(r[3]) if last else '', '' if last else _ms(r[3]), _blank(r[2]), '', '', '', '', r[0], '')
    event = tables.json_of(r[2])
    return (_ms(event.get('timestamp')), _ms(event.get('session_id')),
            *(_blank(event.get(k)) for k in ('event_type', 'user_id', 'version_name', 'device_model', 'os_version')),
            _blank(r[0]), _blank(r[1]))


tables.table_artifact(globals(), 'alltrails_app_sessions', 'com.amplitude.api',
                      (('Event Time', 'datetime'), ('Session Start', 'datetime'), 'Event Type', 'User ID',
                       'App Version', 'Device Model', 'OS Version', 'Record Source', 'Record ID'),
                      _sessions_sql, _session, 'AllTrails app sessions')


# --- shared_prefs: the settings worth a row ------------------------------------------------------------------------

_PREFS = (('io.embrace.installtimestamp', 'Install time (Embrace SDK)'), ('APP_LAUNCH_COUNT_KEY', 'App launch count'),
          ('io.embrace.sessionnumber', 'Session number (Embrace SDK)'), ('LAST_ACTIVITY_UID', 'Last activity type'),
          ('RECORDER_STATUS', 'Recorder status'), ('TRACKER_MAP_LOCAL_ID', 'Recorder map local id'),
          ('TRACKER_TRACK_ID', 'Recorder track id'), ('io.embrace.userid', 'User ID (Embrace SDK)'),
          ('LAST_IP_COUNTRY_CODE', 'Last IP country code'), ('io.embrace.lastappversion', 'App version'))


def preference_rows(path, source):
    """The kept keys of the app's preferences file, the last known location as one row."""
    found = {node.get('name'): node.get('value', node.text) for node in ElementTree.parse(path).getroot()}
    rows = []
    lat, lon = tables.place(found.get('LAST_KNOWN_LOCATION_LAT'), found.get('LAST_KNOWN_LOCATION_LNG'))
    if lat != '' or lon != '':
        rows.append(('', 'Last known location (no time)', '', lat, lon, 'LAST_KNOWN_LOCATION_LAT, _LNG', source))
    for key, label in _PREFS:
        if key in found:
            when = _ms(found[key]) if key == 'io.embrace.installtimestamp' else ''
            rows.append((when, label, _blank(found[key]), '', '', key, source))
    return rows


@artifact_processor
def alltrails_preferences(context):
    rows, paths = [], tables.stores(context, 'com.alltrails.alltrails_preferences.xml')
    for path in paths:
        try:
            rows += preference_rows(path, context.get_relative_path(path))
        except (OSError, ElementTree.ParseError) as ex:
            logfunc(f'AllTrails preferences: {context.get_relative_path(path)}: {ex}')
    return ((('Time', 'datetime'), 'Setting', 'Value (as stored)', 'Latitude', 'Longitude', 'Key', 'Source File'),
            rows, '\n'.join(paths))
