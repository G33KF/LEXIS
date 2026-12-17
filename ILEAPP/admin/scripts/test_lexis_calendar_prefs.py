"""calendarAll and preferencesPlist: a calendar store or a preferences.plist of an older iOS, lacking columns or keys
the modules name, gives its rows instead of failing; on a current layout the rows are upstream's. Upstream merged the
main-query and preferences.plist handling (the LEXIS preferencesPlist extension was retired, its tests now guard the
public module); LEXIS_CalendarAll keeps the same handling on the invitee and sharing participant queries."""
import os
import pathlib
import plistlib
import sqlite3
import sys
import tempfile
import unittest
from datetime import datetime, timedelta, timezone
from unittest import mock

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[2]))
from scripts.artifacts import calendarAll as upstream_calendar  # pylint: disable=wrong-import-position
from scripts.artifacts import preferencesPlist as upstream_prefs  # pylint: disable=wrong-import-position
from scripts.lexis_artifacts.LEXIS_CalendarAll import base as calendar  # pylint: disable=wrong-import-position

# The columns the queries read. The three placeholders take the columns an iOS 6.0 store was seen to lack.
SCHEMA = '''
CREATE TABLE CalendarItem (ROWID INTEGER PRIMARY KEY, summary TEXT, location_id INTEGER, description TEXT,
    start_date REAL, start_tz TEXT, end_date REAL, calendar_id INTEGER, organizer_id INTEGER, has_attendees INTEGER,
    creation_date REAL, last_modified REAL, conference TEXT{item});
CREATE TABLE Calendar (ROWID INTEGER PRIMARY KEY, store_id INTEGER, title TEXT, color TEXT, sharing_status INTEGER,
    self_identity_email TEXT, owner_identity_email TEXT, owner_identity_id INTEGER{calendar});
CREATE TABLE Store (ROWID INTEGER PRIMARY KEY, name TEXT);
CREATE TABLE Location (ROWID INTEGER PRIMARY KEY, title TEXT, latitude REAL, longitude REAL{location});
CREATE TABLE Participant (ROWID INTEGER PRIMARY KEY, entity_type INTEGER, status INTEGER, identity_id INTEGER,
    owner_id INTEGER, email TEXT);
CREATE TABLE Identity (display_name TEXT, address TEXT, first_name TEXT, last_name TEXT);
CREATE TABLE Attachment (ROWID INTEGER PRIMARY KEY, owner_id INTEGER, filename TEXT, file_size INTEGER);
CREATE TABLE Sharee (ROWID INTEGER PRIMARY KEY, owner_id INTEGER, identity_id INTEGER, access_level INTEGER);
INSERT INTO Store VALUES (1, 'Account A');
INSERT INTO Calendar (ROWID, store_id, title, color, sharing_status, self_identity_email, owner_identity_id)
    VALUES (1, 1, 'Work', '#FF0000', 1, 'me@example.com', 1);
INSERT INTO Identity (display_name, address) VALUES ('Owner', 'mailto:owner@example.com'),
    ('Guest', 'mailto:guest@example.com');
INSERT INTO Location (ROWID, title, latitude, longitude) VALUES (1, 'Office', 45.0, 9.0);
INSERT INTO Participant VALUES (1, 8, 1, 1, 1, 'owner@example.com'), (2, 7, 2, 2, 1, 'guest@example.com');
INSERT INTO CalendarItem (ROWID, summary, location_id, description, start_date, start_tz, end_date, calendar_id,
    organizer_id, has_attendees, creation_date, last_modified)
    VALUES (1, 'Meeting', 1, 'agenda', 700000000, 'Europe/Rome', 700003600, 1, 1, 1, 699000000, 699000100),
           (2, 'Yearly', NULL, NULL, 0, '_float', 86400, 1, NULL, 0, NULL, NULL);
INSERT INTO Attachment VALUES (1, 1, 'a.pdf', 10);
INSERT INTO Sharee VALUES (1, 1, 2, 2);
'''
CURRENT = {'item': ', calendar_scale TEXT, conference_url TEXT, conference_url_detected TEXT',
           'calendar': ', notes TEXT', 'location': ', address TEXT'}
CURRENT_VALUES = '''
UPDATE CalendarItem SET calendar_scale = 'gregorian' WHERE ROWID = 2;
UPDATE CalendarItem SET conference_url_detected = 'https://example.com/c' WHERE ROWID = 1;
UPDATE Location SET address = 'Via Roma 1';
UPDATE Calendar SET notes = 'shared calendar';
'''


class Context:
    def __init__(self, files):
        self.files = files

    def get_files_found(self):
        return self.files

    @staticmethod
    def get_relative_path(path):
        return path


def _store(folder, columns=None):
    path = os.path.join(folder, 'Calendar.sqlitedb')
    con = sqlite3.connect(path)
    con.executescript(SCHEMA.format(**(columns or dict.fromkeys(CURRENT, ''))) + (CURRENT_VALUES if columns else ''))
    con.close()
    return Context([path])


def _rows(result):
    """The header names and the plain rows (not the HTML ones) of an artifact's result, as dictionaries."""
    names = [h[0] if isinstance(h, tuple) else h for h in result[0]]
    return [dict(zip(names, row, strict=True)) for row in result[1][0]]


class TestOlderCalendarStore(unittest.TestCase):
    def test_store_lacking_columns_gives_its_rows(self):
        log = []
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp, \
                mock.patch('scripts.ilapfuncs.logfunc', log.append):
            ctx = _store(tmp)
            for name in ('calendarEvents', 'calendarBirthdays', 'calendarList'):   # upstream now reads it too
                self.assertEqual(getattr(upstream_calendar, name).__wrapped__(ctx),
                                 getattr(calendar, name).__wrapped__(ctx), name)
            events = _rows(calendar.calendarEvents.__wrapped__(ctx))
            birthdays = _rows(calendar.calendarBirthdays.__wrapped__(ctx))
            calendars = _rows(calendar.calendarList.__wrapped__(ctx))

        self.assertEqual([e['Event Title'] for e in events], ['Meeting', 'Yearly'])   # no calendar_scale: none left out
        meeting = events[0]
        self.assertEqual(meeting['Start Time'], datetime(2001, 1, 1, tzinfo=timezone.utc) + timedelta(seconds=700000000))
        self.assertEqual((meeting['Location Name'], meeting['Location Address'], meeting['Location Coordinates']),
                         ('Office', None, '45.0, 9.0'))
        self.assertIsNone(meeting['Conference URL'])
        self.assertEqual((meeting['Invitation From'], meeting['Invitees'], meeting['Attachments']),
                         ('Owner - owner@example.com', 'Guest - guest@example.com', 'a.pdf (10 bytes)'))
        self.assertEqual(birthdays, [])
        self.assertEqual(len(calendars), 1)
        self.assertEqual((calendars[0]['Calendar Name'], calendars[0]['Owner Email'], calendars[0]['Sharing Status'],
                          calendars[0]['Sharing Participants'], calendars[0]['Notes']),
                         ('Work', 'owner@example.com', 'Shared by me', 'guest@example.com (Guest) -> View & Edit', None))
        named = ' '.join(log)
        for column in ('CalendarItem.calendar_scale', 'CalendarItem.conference_url', 'Location.address', 'Calendar.notes'):
            self.assertIn(column, named)

    def test_store_lacking_participant_columns_gives_its_rows(self):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp, \
                mock.patch('scripts.ilapfuncs.logfunc'):
            ctx = _store(tmp, CURRENT)
            con = sqlite3.connect(ctx.files[0])
            con.executescript('ALTER TABLE Participant DROP COLUMN status; ALTER TABLE Sharee DROP COLUMN access_level;')
            con.close()
            for name in ('calendarEvents', 'calendarList'):   # the premise: upstream fails here
                with self.assertRaises(sqlite3.OperationalError):
                    getattr(upstream_calendar, name).__wrapped__(ctx)
            events = _rows(calendar.calendarEvents.__wrapped__(ctx))
            calendars = _rows(calendar.calendarList.__wrapped__(ctx))
        self.assertEqual([(e['Event Title'], e['Invitees']) for e in events], [('Meeting', 'Guest - guest@example.com')])
        self.assertEqual(calendars[0]['Sharing Participants'], 'guest@example.com (Guest) -> None')

    def test_current_store_rows_are_upstreams(self):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp:
            ctx = _store(tmp, CURRENT)
            results = {name: getattr(calendar, name).__wrapped__(ctx)
                       for name in ('calendarEvents', 'calendarBirthdays', 'calendarList')}
            for name, result in results.items():
                self.assertEqual(result, getattr(upstream_calendar, name).__wrapped__(ctx), name)
        events, birthdays = _rows(results['calendarEvents']), _rows(results['calendarBirthdays'])
        self.assertEqual([(e['Event Title'], e['Location Address'], e['Conference URL']) for e in events],
                         [('Meeting', 'Via Roma 1', 'https://example.com/c')])
        self.assertEqual([b['Event Title'] for b in birthdays], ['Yearly'])
        self.assertEqual(_rows(results['calendarList'])[0]['Notes'], 'shared calendar')


class TestPreferencesPlist(unittest.TestCase):
    def rows(self, content, module=upstream_prefs):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp:
            path = os.path.join(tmp, 'preferences.plist')
            with open(path, 'wb') as fp:
                plistlib.dump(content, fp)
            return module.preferencesPlist.__wrapped__(Context([path]))[1]

    def test_plist_lacking_keys_gives_the_rows_it_holds(self):
        older = {'CurrentSet': '/Sets/0', 'System': {'System': {'ComputerName': 'Phone', 'HostName': 'Phone-2'}}}
        log = []
        with mock.patch.object(upstream_prefs, 'logfunc', log.append):
            self.assertEqual(self.rows(older), [('Device/Computer Name', 'Phone'), ('Host Name', 'Phone-2')])
            self.assertEqual(self.rows({'System': 'not a dictionary', 'Sets': {}}), [])
        self.assertIn('System/Network/HostNames/LocalHostName', ' '.join(log))

    def test_current_plist_rows_are_upstreams(self):
        current = {'Model': 'N88AP', 'System': {'Network': {'HostNames': {'LocalHostName': 'Phone'}},
                                                'System': {'ComputerName': 'Phone', 'HostName': 'Phone-2'}}}
        self.assertEqual(len(self.rows(current)), 4)


if __name__ == '__main__':
    unittest.main()
