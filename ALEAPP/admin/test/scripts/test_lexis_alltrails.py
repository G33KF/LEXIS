"""LEXIS_AllTrails: polylines decoded to points, maps with their summary and zone-aware times, users with the account
marked, photos under both key spellings, reviews, lists, Lifeline, the log's location fixes, the analytics sessions,
the preferences, one store per Android user, deleted rows carved, an older schema still read. Synthetic values only."""
import fnmatch
import inspect
import json
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import unittest
from datetime import datetime, timedelta, timezone

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_AllTrails as at  # pylint: disable=wrong-import-position
from scripts.artifacts import allTrails as public_alltrails  # pylint: disable=wrong-import-position

PKG = 'com.alltrails.alltrails'

SCHEMA = (
    'CREATE TABLE users (_id INTEGER PRIMARY KEY, remote_id INTEGER, created_at TEXT, updated_at TEXT, private INTEGER, '
    'pro INTEGER, user_name STRING, first_name STRING, last_name STRING, reputation_score INTEGER, review_count INTEGER, '
    'completed_count INTEGER, follower_count INTEGER, following_count INTEGER, track_count INTEGER, map_count INTEGER, '
    'list_count INTEGER, photo_count INTEGER, location_id INTEGER, metric INTEGER, isMarkedForSync INTEGER DEFAULT(0), '
    'slug TEXT, garmin_connected INTEGER DEFAULT(0), facebook_connected INTEGER DEFAULT(0), calorie_info TEXT)',
    'CREATE TABLE maps (_id INTEGER PRIMARY KEY, remote_id INTEGER, created_at TEXT, updated_at TEXT, type STRING, '
    'slug STRING, name STRING, description STRING, user_id INTEGER, location_id INTEGER, bounds_id INTEGER, '
    'trail_id INTEGER, is_marked_for_deletion INTEGER DEFAULT 0, is_marked_for_modification INTEGER DEFAULT 0, '
    'original_map_remote_id INTEGER DEFAULT 0, is_private INTEGER DEFAULT 0, description_source STRING NULL, '
    'photo_count INTEGER NOT NULL DEFAULT 0, detail_level INTEGER DEFAULT 0, splits_json TEXT, rating INTEGER DEFAULT 0, '
    "activity_id INTEGER NULL, review_comment TEXT, data_uid TEXT NOT NULL DEFAULT('PLACEHOLDER'), "
    'summary_stats_json TEXT)',
    'CREATE TABLE lines (_id INTEGER PRIMARY KEY AUTOINCREMENT, remote_id INTEGER, created_at TEXT, updated_at TEXT, '
    'map_id INTEGER, type STRING, name STRING, description STRING, rating INTEGER, location_id INTEGER, '
    'bounds_id INTEGER, line_geo_stats_id INTEGER, activity_id INTEGER, trail_id INTEGER, sequenceNum INTEGER NULL, '
    'color STRING NULL)',
    'CREATE TABLE line_geo_stats (_id INTEGER PRIMARY KEY, remote_id INTEGER, created_at TEXT, updated_at TEXT, '
    'map_id INTEGER, distance_total DOUBLE, elevation_gain INTEGER, elevation_loss INTEGER, elevation_min INTEGER, '
    'elevation_max INTEGER, elevation_start INTEGER, elevation_end INTEGER, speed_max DOUBLE, speed_average DOUBLE, '
    'time_moving INTEGER, time_total INTEGER, time_start INTEGER, time_end INTEGER, calories DOUBLE NULL)',
    'CREATE TABLE line_segments (_id INTEGER PRIMARY KEY, remote_id INTEGER, created_at TEXT, updated_at TEXT, '
    'map_id INTEGER, line_id INTEGER, type STRING, location_id INTEGER, bounds_id INTEGER, line_geo_stats_id INTEGER, '
    'polyline_id INTEGER, cell_coverage TEXT, sequence_num INTEGER NULL)',
    'CREATE TABLE polylines (_id INTEGER PRIMARY KEY, remote_id INTEGER, created_at TEXT, updated_at TEXT, '
    'points_data STRING, elevation_data STRING, ndimensional_data STRING, map_id INTEGER)',
    'CREATE TABLE trail_photos (_id INTEGER PRIMARY KEY, remote_id INTEGER NOT NULL, created_at TEXT, updated_at TEXT, '
    'title STRING, description STRING, location_id INTEGER, user_id INTEGER,trail_id INTEGER,local_path TEXT,'
    'like_count INTEGER,upload_attempt_count INTEGER DEFAULT 0, isMarkedForDeletion INTEGER DEFAULT 0, '
    'isMarkedForSync INTEGER DEFAULT 0)',
    'CREATE TABLE map_photos (_id INTEGER PRIMARY KEY, remote_id INTEGER NOT NULL, created_at TEXT, updated_at TEXT, '
    'title STRING, description STRING, location_id INTEGER, user_id INTEGER,map_id INTEGER,remote_outer_id INTEGER,'
    'local_path TEXT,like_count INTEGER,upload_attempt_count INTEGER DEFAULT 0, isMarkedForDeletion INTEGER DEFAULT 0, '
    'isMarkedForSync INTEGER DEFAULT 0)',
    'CREATE TABLE `locations` (`_id` integer NOT NULL PRIMARY KEY AUTOINCREMENT, `lat` double precision, '
    '`lng` double precision, `coslatrad` double precision, `coslngrad` double precision, `sinlatrad` double precision, '
    '`sinlngrad` double precision, `city` text, `region` text, `region_name` text, `country_name` text, `country` text, '
    '`postal_code` text, `addr1` text, `addr2` text, map_id INTEGER, city_id NUMBER NULL)',
    'CREATE TABLE `trails` (`_id` integer NOT NULL PRIMARY KEY AUTOINCREMENT, `remote_id` integer NOT NULL, '
    '`slug` text, `created_at` text, `updated_at` text, `name` text NOT NULL)',
    'CREATE TABLE `trail_attributes` (`_id` integer NOT NULL PRIMARY KEY AUTOINCREMENT, `type` text NOT NULL, '
    '`uid` text NOT NULL, `name` text NOT NULL, `bitfield_position` text, active NUMBER DEFAULT(1), '
    'sort_order NUMBER DEFAULT(0))',
    'CREATE TABLE reviews (_id INTEGER PRIMARY KEY, remote_id INTEGER, created_at TEXT, updated_at TEXT, '
    'trail_id INTEGER, user_id INTEGER, comment TEXT, date TEXT, rating INTEGER, activity_id INTEGER, length STRING, '
    'duration STRING, conditions INTEGER, weather INTEGER, difficulty INTEGER, visitor_usage INTEGER, '
    'comment_source TEXT, is_first_review INTEGER NOT NULL DEFAULT 0, trail_name STRING, '
    'isMarkedForSync INTEGER NOT NULL DEFAULT 0, isMarkedForDeletion INTEGER NOT NULL DEFAULT 0, '
    'associated_recording_remote_id INTEGER NULL)',
    'CREATE TABLE userlists (_id INTEGER PRIMARY KEY, remote_id INTEGER NOT NULL, created_at TEXT, updated_at TEXT, '
    'user_id INTEGER NOT NULL, name STRING NOT NULL, description STRING, type STRING NOT NULL,privacy STRING, '
    'isMarkedForSync INTEGER NOT NULL DEFAULT 0, isMarkedForDeletion INTEGER NOT NULL DEFAULT 0, '
    'needs_reorder INTEGER NOT NULL DEFAULT 0, sort_order INTEGER NULL DEFAULT 0)',
    'CREATE TABLE `UserListItem2` (`id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, `remoteId` INTEGER, '
    '`listLocalId` INTEGER NOT NULL, `type` TEXT NOT NULL, `itemRemoteId` INTEGER, `itemLocalId` INTEGER, '
    '`sortOrder` INTEGER NOT NULL, `markedForSync` INTEGER NOT NULL, `markedForDeletion` INTEGER NOT NULL)',
    'CREATE TABLE userlistitems (_id INTEGER PRIMARY KEY, remote_id INTEGER NOT NULL, created_at TEXT, '
    'updated_at TEXT, list_id INTEGER NOT NULL, item_ref_id STRING NOT NULL, type STRING NOT NULL, '
    'trail_remote_id INTEGER NULL, isMarkedForSync INTEGER NOT NULL DEFAULT 0, '
    'isMarkedForDeletion INTEGER NOT NULL DEFAULT 0, sort_order INTEGER NOT NULL DEFAULT 0)',
    'CREATE TABLE sync_status_overall (_id INTEGER PRIMARY KEY, user_id INTEGER NOT NULL, type STRING NOT NULL, '
    'timestamp INTEGER NOT NULL)',
    'CREATE TABLE trackpoints (_id INTEGER PRIMARY KEY, map_id INTEGER NOT NULL, track_id INTEGER NOT NULL, '
    'segment_id INTEGER NOT NULL, lat INTEGER, lng INTEGER, time INTEGER, systemtime INTEGER, elevation FLOAT, '
    'accuracy FLOAT, speed FLOAT, bearing FLOAT , connectivity TEXT)',
)

LIFELINE = (
    'CREATE TABLE `contacts` (`id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, `dataUid` TEXT NOT NULL, '
    '`firstName` TEXT, `lastName` TEXT, `phoneNumber` TEXT, `emailAddress` TEXT, `description` TEXT, '
    '`displayName` TEXT, `contactErrorStatus` TEXT)',
    'CREATE TABLE `lifeline_contacts` (`lifelineLocalId` INTEGER NOT NULL, `contactLocalId` INTEGER NOT NULL, '
    '`remoteId` INTEGER, `isMarkedForSync` INTEGER NOT NULL, `isMarkedForDeletion` INTEGER NOT NULL, '
    'PRIMARY KEY(`lifelineLocalId`, `contactLocalId`))',
    'CREATE TABLE `lifeline_messages` (`id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, `lifelineLocalId` INTEGER '
    'NOT NULL, `text` TEXT NOT NULL, `level` INTEGER NOT NULL, `latitude` REAL NOT NULL, `longitude` REAL NOT NULL, '
    '`queuedAt` TEXT NOT NULL, `isMarkedForSync` INTEGER NOT NULL)',
    'CREATE TABLE `lifelines` (`id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, `dataUid` TEXT NOT NULL, '
    '`remoteId` INTEGER, `mapRemoteId` INTEGER NOT NULL, `startTime` TEXT NOT NULL, `endTime` TEXT NOT NULL, '
    '`timeMarkedSafe` TEXT, `activityUid` TEXT NOT NULL)',
)


def encode(values):
    """The encoded polyline text of a list of signed integers (deltas)."""
    out = []
    for value in values:
        value = ~(value << 1) if value < 0 else value << 1
        while value >= 0x20:
            out.append(chr((0x20 | (value & 0x1f)) + 63))
            value >>= 5
        out.append(chr(value + 63))
    return ''.join(out)


def line(points):
    deltas, last = [], (0, 0)
    for point in points:
        deltas += [point[0] - last[0], point[1] - last[1]]
        last = point
    return encode(deltas)


POINTS = [(1_250_000, -325_000), (1_275_000, -350_000), (1_300_000, -350_000)]
HEIGHTS = [(0, 10_050_000), (100, 10_100_000), (200, 9_900_000)]
CREATED = '2030-06-15T09:30:00+02:00[Europe/Berlin]'  # invented: 07:30 UTC
CREATED_UTC = datetime(2030, 6, 15, 7, 30, tzinfo=timezone.utc)
FIX_MS = 1_900_000_005_000  # invented epoch milliseconds
FIX = datetime(1970, 1, 1, tzinfo=timezone.utc) + timedelta(milliseconds=FIX_MS)


def store(folder, users=2, deleted=(), old=False, points=1, gone=()):
    folder.mkdir(parents=True)
    db = sqlite3.connect(folder / 'alltrails')
    db.execute('PRAGMA secure_delete = OFF')
    for create in SCHEMA:
        db.execute(create)
    if old:  # an older build: no summary json, trail_photos keyed id, no sync table, upstream's (pixel7a) columns
        db.execute('ALTER TABLE maps DROP COLUMN summary_stats_json')
        db.execute('ALTER TABLE maps ADD COLUMN privacy_level STRING')
        db.execute('ALTER TABLE users ADD COLUMN referral_link STRING')
        db.execute('DROP TABLE trail_photos')
        db.execute('CREATE TABLE trail_photos (id INTEGER PRIMARY KEY, remote_id INTEGER NOT NULL, created_at TEXT, '
                   'title STRING, description STRING, location_id INTEGER, user_id INTEGER, trail_id INTEGER, '
                   'local_path TEXT, like_count INTEGER)')
        db.execute('DROP TABLE sync_status_overall')
    for i in range(1, users + 1):
        db.execute('INSERT INTO users (_id, remote_id, user_name, first_name, last_name, review_count, location_id, '
                   'slug) VALUES (?, ?, ?, ?, ?, ?, ?, ?)',
                   (i, 1000 + i, f'walker-{i}-' + 'x' * 40, 'Pat', f'Walker{i}', i, 7, f'walker-{i}'))
    db.execute("INSERT INTO locations (_id, lat, lng, city, region_name, country_name) "
               "VALUES (7, 12.5, -3.25, 'Testville', 'Region', 'Country')")
    db.execute("INSERT INTO trails (_id, remote_id, name) VALUES (50, 900, 'Test Loop')")
    db.execute("INSERT INTO trail_attributes (_id, type, uid, name) VALUES (8, 'activity', 'hiking', 'Hiking')")
    summary = '' if old else (', \'{"distanceTotal":1500.5,"speedAverage":1.5,"timeMoving":1000,"timeTotal":1200,'
                              '"paceAverage":0.6667,"elevationGain":20.0,"elevationLoss":19.0,"calories":99.0}\'')
    db.execute(f"INSERT INTO maps (_id, remote_id, created_at, type, name, user_id, location_id, trail_id, rating, "
               f"activity_id, data_uid{'' if old else ', summary_stats_json'}) VALUES (340, 7701, "
               f"'{CREATED}', 'track', 'Morning walk', 1, 7, 900, 4, 8, 'uid-1'{summary})")
    # a planned route: line_geo_stats zeros only, no summary keys
    db.execute("INSERT INTO maps (_id, remote_id, created_at, type, name, user_id, data_uid) "
               "VALUES (341, 7702, '2030-06-01T10:00:00Z', 'map', 'Planned', 1, 'uid-2')")
    db.execute("INSERT INTO line_geo_stats (_id, map_id, elevation_min, elevation_max, time_start, time_end, "
               "time_moving, time_total) VALUES (47, 340, 99, 101, 0, 0, 0, 0), (48, 341, 0, 0, 0, 0, 0, 0)")
    db.execute("INSERT INTO lines (_id, map_id, type, line_geo_stats_id) VALUES (61, 340, 'track', 47), "
               "(62, 341, 'map', 48)")
    db.execute('INSERT INTO line_segments (_id, map_id, line_id, polyline_id) VALUES (73, 340, 61, 84)')
    db.execute('INSERT INTO polylines (_id, points_data, elevation_data, map_id) VALUES (84, ?, ?, 340)',
               (line(POINTS), line(HEIGHTS)))
    for i in range(points):
        db.execute('INSERT INTO trackpoints (map_id, track_id, segment_id, lat, lng, time, systemtime, elevation, '
                   "connectivity) VALUES (2, 5, 73, ?, ?, ?, ?, 100.5, '{}')",
                   (12_500_000 + i, -3_250_000, FIX_MS + i * 1000, FIX_MS + 1500 + i * 1000))
    db.execute("INSERT INTO trail_photos (remote_id, created_at, user_id, trail_id) "
               "VALUES (555, '2030-06-10T10:00:00Z', 2, 50)")
    if not old:
        db.execute("INSERT INTO sync_status_overall (user_id, type, timestamp) VALUES (1001, 'maps', ?)",
                   (1_905_000_000_000,))
    else:
        db.execute("UPDATE maps SET privacy_level = 'friends'")
        db.execute("UPDATE users SET referral_link = 'https://example.org/r/' || _id")
    db.execute("INSERT INTO reviews (remote_id, created_at, date, trail_id, user_id, comment, rating, activity_id, "
               "trail_name, associated_recording_remote_id) VALUES (321, '2030-06-15T12:00:00Z', "
               "'2030-06-15T12:00:00Z', 900, 1001, 'Nice creek', 4, 8, 'Test Loop', 7701)")
    db.execute("INSERT INTO userlists (_id, remote_id, user_id, name, type, privacy) "
               "VALUES (3, 4400, 1001, 'Done', 'user-built-in', 'public')")
    db.execute("INSERT INTO UserListItem2 (remoteId, listLocalId, type, itemRemoteId, sortOrder, markedForSync, "
               "markedForDeletion) VALUES (42, 3, 'trail', 900, 1, 0, 0)")
    if old:
        db.execute("INSERT INTO userlistitems (_id, remote_id, created_at, list_id, item_ref_id, type, "
                   "trail_remote_id, sort_order) VALUES (6, 51, '2030-06-01T10:00:00Z', 3, '900', 'trail', 900, 2)")
    db.commit()
    for i in deleted:
        db.execute('DELETE FROM trackpoints WHERE _id = ?', (i,))
    for i in gone:
        db.execute('DELETE FROM users WHERE _id = ?', (i,))
    db.commit()
    db.close()


def lifeline(folder, empty=False):
    db = sqlite3.connect(folder / 'lifeline.db')
    if not empty:
        for create in LIFELINE:
            db.execute(create)
        db.execute("INSERT INTO lifelines VALUES (1, 'lu', 31, 7701, '2030-06-15T08:00:00Z', '2030-06-15T10:00:00Z', "
                   "NULL, 'hiking')")
        db.execute("INSERT INTO contacts VALUES (1, 'cu', 'Sam', 'Friend', '+1555010', 'sam@example.org', NULL, NULL, "
                   "NULL)")
        db.execute("INSERT INTO contacts VALUES (2, 'cv', 'Lee', 'Other', '+1555011', NULL, NULL, 'Lee O', NULL)")
        db.execute('INSERT INTO lifeline_contacts VALUES (1, 1, NULL, 0, 0)')
        db.execute("INSERT INTO lifeline_messages VALUES (1, 1, 'On my way', 1, 12.5, -3.25, "
                   "'2030-06-15T08:05:00Z', 0)")
    else:
        db.execute('CREATE TABLE android_metadata (locale TEXT)')
    db.commit()
    db.close()


def fix_line(tag, offset_s, lat):
    fix = {'a': 101.5, 'b': 90, 'eRN': 5, 'eRUN': 0, 'hA': 4, 'la': lat, 'ln': -3.25, 'pvdr': 'fused', 's': 1,
           't': FIX_MS + offset_s * 1000, 'vA': 2}
    return f'2030-04-17 07:33:{25 + offset_s:02d},000 TRACE [loc] {tag}: {json.dumps(fix)}\n'


def app_files(pkg_dir):
    """The app log, the analytics store and the preferences file of one container."""
    (pkg_dir / 'files/logs').mkdir(parents=True)
    (pkg_dir / 'files/logs/AllTrails-latest.txt').write_text(
        '2030-04-17 07:33:20,000 INFO [main] AllTrails: Files in: /data/user/0\n'
        + fix_line('LocFix', 0, 12.5) + fix_line('LocFixRec', 1, 12.75)
        + '2030-04-17 07:33:30,000 TRACE [loc] LocFix: not json\nloose continuation line\n', encoding='utf-8')
    db = sqlite3.connect(pkg_dir / 'databases/com.amplitude.api')
    db.execute('CREATE TABLE events (id INTEGER PRIMARY KEY AUTOINCREMENT, event TEXT)')
    db.execute('CREATE TABLE identifys (id INTEGER PRIMARY KEY AUTOINCREMENT, event TEXT)')
    db.execute('CREATE TABLE long_store (key TEXT PRIMARY KEY NOT NULL, value INTEGER)')
    event = {'event_type': '$identify', 'timestamp': FIX_MS + 60_000, 'session_id': FIX_MS, 'user_id': '1001',
             'version_name': '1.0', 'device_model': 'Testphone', 'os_version': '12'}
    db.execute('INSERT INTO identifys VALUES (9, ?)', (json.dumps(event),))
    db.executemany('INSERT INTO long_store VALUES (?, ?)',
                   [('opt_out', 0), ('previous_session_id', FIX_MS), ('last_event_time', FIX_MS + 60_000)])
    db.commit()
    db.close()
    (pkg_dir / 'shared_prefs').mkdir()
    (pkg_dir / 'shared_prefs/com.alltrails.alltrails_preferences.xml').write_text(
        "<?xml version='1.0' encoding='utf-8' standalone='yes' ?>\n<map>\n"
        '    <float name="LAST_KNOWN_LOCATION_LAT" value="12.5" />\n'
        '    <float name="LAST_KNOWN_LOCATION_LNG" value="-3.25" />\n'
        f'    <long name="io.embrace.installtimestamp" value="{FIX_MS}" />\n'
        '    <int name="APP_LAUNCH_COUNT_KEY" value="7" />\n'
        '    <string name="LAST_ACTIVITY_UID">hiking</string>\n'
        '    <string name="PREF_SECRET_COOKIE">kept out</string>\n</map>\n', encoding='utf-8')


class Context:
    """The files the artifact's own paths select below root, as the seeker hands them over."""
    def __init__(self, root, key):
        globs = at.__artifacts_v2__[key]['paths']
        self.found = sorted(str(p) for p in root.rglob('*')
                            if p.is_file() and any(fnmatch.fnmatchcase(p.as_posix(), g) for g in globs))

    def get_files_found(self):
        return self.found

    @staticmethod
    def get_relative_path(path):
        return path


def run(root, key):
    headers, rows, _ = getattr(at, key).__wrapped__(Context(root, key))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    for row in rows:
        assert len(row) == len(names), (key, len(row), len(names))
    return [dict(zip(names, r)) for r in rows]


class TestDecode(unittest.TestCase):
    def test_polyline(self):
        self.assertEqual(at.pairs(line(POINTS)), POINTS)
        self.assertEqual(at.decode_polyline(encode([5, -7, 0])), [5, -7, 0])
        self.assertEqual(at.decode_polyline(encode([5])[:-1] + '~'), [])

    def test_times(self):
        self.assertEqual(at._when(CREATED), CREATED_UTC)  # pylint: disable=protected-access
        self.assertEqual(at._when('2030-01-02T03:04:05-05:00'),  # pylint: disable=protected-access
                         datetime(2030, 1, 2, 8, 4, 5, tzinfo=timezone.utc))
        self.assertEqual(at._when('2030-06-10T10:00:00.25Z'),  # pylint: disable=protected-access
                         datetime(2030, 6, 10, 10, 0, 0, 250000, tzinfo=timezone.utc))
        self.assertEqual(at._when('2030-06-10T10:00:00'), '')  # pylint: disable=protected-access

    def test_picture_rule(self):
        files = ['/x/data/media/0/Android/data/com.alltrails.alltrails/files/Pictures/a/p.jpg',
                 '/x/data/media/10/Android/data/com.alltrails.alltrails/files/Pictures/a/p.jpg']
        recorded = '/storage/emulated/10/Android/data/com.alltrails.alltrails/files/Pictures/a/p.jpg'
        # upstream allTrails.py's rule, which the patched module keeps
        self.assertEqual(at._resolve_picture(at._pictures(files), recorded), files[1])  # pylint: disable=protected-access
        self.assertIsNone(at._resolve_picture(at._pictures(files), '/sdcard/elsewhere/p.jpg'))  # pylint: disable=protected-access


class TestAllTrails(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)
        self.base = self.root / f'data/data/{PKG}/databases'

    def test_rows(self):
        store(self.base)
        lifeline(self.base)
        points = run(self.root, 'alltrails_route_points')
        self.assertEqual([(p['Point'], p['Latitude'], p['Longitude'], p['Elevation (as stored)']) for p in points],
                         [(1, 12.5, -3.25, 100.5), (2, 12.75, -3.5, 101.0), (3, 13.0, -3.5, 99.0)])
        first = points[0]
        self.assertEqual((first['Map Type'], first['Owner'][:9], first['Account'], first['Line Type'], first['Map ID'],
                          first['Map Created (UTC, not a point time)'], first['Map Created (as stored)']),
                         ('track', 'walker-1-', 'Yes', 'track', 340, CREATED_UTC.isoformat(), CREATED))
        maps = {m['Map ID']: m for m in run(self.root, 'alltrails_recorded_activities')}
        self.assertEqual(set(maps), {340, 341})
        row = maps[340]
        # the standard module's columns keep its values (created_at and line_geo_stats as stored); the summary and
        # the UTC time are added columns
        self.assertEqual((row['Created'], row['Created (UTC)'], row['Total Distance (derived metres)'],
                          row['Summary Total Distance (derived metres)'], row['Moving Time (derived seconds)'],
                          row['Summary Moving Time (derived seconds)'], row['Trail'], row['Activity'],
                          row['Elevation Min (as stored)'], row['Start Time'], row['Track ID'], row['Place Latitude'],
                          row['Place'], row['Privacy Level (as stored)']),
                         (CREATED, CREATED_UTC, '', 1500.5, 0, 1000, 'Test Loop', 'Hiking', 99, '', 61, 12.5,
                          'Testville, Region, Country', ''))
        planned = maps[341]  # a route: no summary and no line_geo_stats row
        self.assertEqual((planned['Type'], planned['Total Distance (derived metres)'],
                          planned['Summary Total Distance (derived metres)'],
                          planned['Summary Moving Time (derived seconds)'], planned['Trail'],
                          planned['Place Latitude']), ('map', '', '', '', '', ''))
        users = {u['Record ID']: u for u in run(self.root, 'alltrails_user')}
        self.assertEqual((users[1]['Account'], users[2]['Account'], users[1]['Recorded Place'],
                          users[1]['Referral Link'], users[1]['Garmin Connected'], users[1]['Display Name']),
                         ('Yes', '', 'Testville, Country', '', 'No', 'Pat Walker1'))
        photo = run(self.root, 'alltrails_photos')[0]
        self.assertEqual((photo['Created (UTC)'], photo['Record Source'], photo['Trail Name'], photo['User Name'][:9],
                          photo['Picture'], photo['Remote ID']),
                         (datetime(2030, 6, 10, 10, tzinfo=timezone.utc), 'trail_photos', 'Test Loop', 'walker-2-',
                          '', 555))
        review = run(self.root, 'alltrails_reviews')[0]
        self.assertEqual((review['Created'], review['Trail'], review['Rating'], review['Comment'], review['Account'],
                          review['Recording'], review['Activity']),
                         (datetime(2030, 6, 15, 12, tzinfo=timezone.utc), 'Test Loop', 4, 'Nice creek', 'Yes',
                          'Morning walk', 'Hiking'))
        item = run(self.root, 'alltrails_lists')[0]
        self.assertEqual((item['List'], item['Item Type'], item['Trail'], item['Record Source'], item['Created']),
                         ('Done', 'trail', 'Test Loop', 'UserListItem2', ''))
        life = sorted(run(self.root, 'alltrails_lifelines'), key=lambda r: r['Contact ID'])
        self.assertEqual([(r['Contact'], r['Start (as stored)'], r['Messages Queued']) for r in life],
                         [('Sam Friend', '2030-06-15T08:00:00Z', 1), ('Lee O', '', '')])
        message = run(self.root, 'alltrails_lifeline_messages')[0]
        self.assertEqual((message['Text'], message['Latitude'], message['Queued (as stored)']),
                         ('On my way', 12.5, '2030-06-15T08:05:00Z'))
        point = run(self.root, 'alltrails_trackpoints')[0]
        self.assertEqual((point['Latitude'], point['Longitude'], point['Map ID'], point['Segment Map ID'],
                          point['Segment Map Name'], point['Timestamp'], point['System Timestamp']),
                         (12.5, -3.25, 2, 340, 'Morning walk', FIX, FIX + timedelta(milliseconds=1500)))

    def test_log_sessions_and_preferences(self):
        store(self.base)
        app_files(self.base.parent)
        fixes = run(self.root, 'alltrails_log_location_fixes')
        self.assertEqual([(f['Log Tag'], f['Latitude'], f['Fix Time'], f['Log Line'], f['Provider']) for f in fixes],
                         [('LocFix', 12.5, FIX, 2, 'fused'),
                          ('LocFixRec', 12.75, FIX + timedelta(seconds=1), 3, 'fused')])
        self.assertEqual(fixes[0]['Log Time (as stored, local)'], '2030-04-17 07:33:25,000')
        last = FIX + timedelta(minutes=1)
        sessions = {s['Event Type']: (s['Event Time'], s['Session Start'], s['User ID'], s['Record Source'])
                    for s in run(self.root, 'alltrails_app_sessions')}
        self.assertEqual(sessions, {'$identify': (last, FIX, '1001', 'identifys'),
                                    'previous_session_id': ('', FIX, '', 'long_store'),
                                    'last_event_time': (last, '', '', 'long_store')})
        prefs = run(self.root, 'alltrails_preferences')
        self.assertEqual([(p['Setting'], p['Value (as stored)'], p['Time'], p['Latitude'], p['Longitude'])
                          for p in prefs],
                         [('Last known location (no time)', '', '', '12.5', '-3.25'),
                          ('Install time (Embrace SDK)', str(FIX_MS), FIX, '', ''),
                          ('App launch count', '7', '', '', ''), ('Last activity type', 'hiking', '', '', '')])

    def test_wrapper_finds_the_entry_and_file(self):
        self.assertTrue(at.base.lexis_applied)  # patches/allTrails.diff applies to the live public file
        self.assertEqual(len(at.__artifacts_v2__), 4 + 8)  # the 4 public keys and LEXIS's 8
        for key, entry in at.__artifacts_v2__.items():
            func = getattr(at, key).__wrapped__
            self.assertEqual(func.__globals__['__artifacts_v2__'][key]['name'], entry['name'])
            self.assertEqual(inspect.getfile(func), at.__file__)

    def test_standard_columns_come_first_in_their_order(self):
        # the live public allTrails.py columns, in its order, before the LEXIS ones
        store(self.base)
        for key in public_alltrails.__artifacts_v2__:
            first = getattr(public_alltrails, key).__wrapped__(Context(self.root, key))[0]
            headers = getattr(at, key).__wrapped__(Context(self.root, key))[0]
            self.assertEqual(tuple(headers[:len(first)]), tuple(first), key)
            run(self.root, key)  # every row as long as the headers

    def test_one_store_per_android_user(self):
        store(self.base, users=3)
        app_files(self.base.parent)
        shutil.copytree(self.root / f'data/data/{PKG}', self.root / f'data/user/0/{PKG}')  # the same store twice
        other = self.root / f'data/user/10/{PKG}'  # a second Android user
        store(other / 'databases', users=1)
        app_files(other)
        decoy = self.root / f'data/data/{PKG}.decoy'  # another package with the same layout: adds nothing
        store(decoy / 'databases', users=5)
        app_files(decoy)
        for key, count in (('alltrails_user', 3 + 1), ('alltrails_route_points', 3 + 3),
                           ('alltrails_log_location_fixes', 2 + 2), ('alltrails_app_sessions', 3 + 3),
                           ('alltrails_preferences', 4 + 4)):
            self.assertEqual(len(run(self.root, key)), count, key)
        users = run(self.root, 'alltrails_user')
        self.assertEqual(sum('/user/10/' in pathlib.Path(u['Source File']).as_posix() for u in users), 1)
        self.assertEqual(sorted(u['Android User'] for u in users), ['0', '0', '0', '10'])  # the public column

    def test_deleted_trackpoints_carved(self):
        store(self.base, points=40, deleted=[10, 20, 30])
        rows = run(self.root, 'alltrails_trackpoints')
        self.assertEqual(len([r for r in rows if r['Record Status'] != 'Deleted']), 37)
        carved = {round(r['Latitude'] * 1e6) - 12_500_000 for r in rows if r['Record Status'] == 'Deleted'}
        self.assertEqual(carved, {9, 19, 29})  # the points of _id 10, 20, 30
        self.assertTrue(all(r['Segment Map ID'] == 340 for r in rows))
        self.assertEqual({r['Android User'] for r in rows}, {'0'})  # carved rows too

    def test_deleted_users_carved(self):
        # a STRING column takes NUMERIC affinity and keeps text: the carver admits it where a live row holds some
        store(self.base, users=40, gone=[10, 20, 30])
        rows = run(self.root, 'alltrails_user')
        self.assertEqual(len([r for r in rows if r['Record Status'] != 'Deleted']), 37)
        self.assertEqual({r['Slug'] for r in rows if r['Record Status'] == 'Deleted'},
                         {'walker-10', 'walker-20', 'walker-30'})

    def test_trail_photos_of_the_android_13_build(self):
        # public Android 13 image: trail_photos keys the user as user_local_id and has no trail_id
        store(self.base)
        db = sqlite3.connect(self.base / 'alltrails')
        db.execute('ALTER TABLE trail_photos RENAME COLUMN user_id TO user_local_id')
        db.execute('ALTER TABLE trail_photos DROP COLUMN trail_id')
        db.commit()
        db.close()
        photo = run(self.root, 'alltrails_photos')[0]
        self.assertEqual((photo['Remote ID'], photo['Trail Name'], photo['User Name'][:9]), (555, '', 'walker-2-'))

    def test_older_schema(self):
        store(self.base, old=True)
        lifeline(self.base, empty=True)
        # the UPDATEs of this fixture leave the earlier copy of a row in free space: the carver may return it as Deleted
        maps = {m['Map ID']: m for m in run(self.root, 'alltrails_recorded_activities')
                if m['Record Status'] != 'Deleted'}
        self.assertEqual((len(maps), maps[340]['Total Distance (derived metres)'], maps[340]['Name'],
                          maps[340]['Privacy Level (as stored)']), (2, '', 'Morning walk', 'friends'))
        photo = run(self.root, 'alltrails_photos')[0]
        self.assertEqual((photo['Record ID'], photo['Trail Name']), (1, 'Test Loop'))
        users = {u['Record ID']: u for u in run(self.root, 'alltrails_user') if u['Record Status'] != 'Deleted'}
        self.assertEqual((users[1]['Account'], users[2]['Account'], users[1]['Referral Link']),
                         ('Yes', '', 'https://example.org/r/1'))  # the account from userlists alone
        items = {(i['Record Source'], i['Sort Order'], i['Trail'], i['Created'])
                 for i in run(self.root, 'alltrails_lists')}
        self.assertEqual(items, {('UserListItem2', 1, 'Test Loop', ''),
                                 ('userlistitems', 2, 'Test Loop', datetime(2030, 6, 1, 10, tzinfo=timezone.utc))})
        self.assertEqual(run(self.root, 'alltrails_lifelines'), [])


if __name__ == '__main__':
    unittest.main()
