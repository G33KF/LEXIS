"""The LEXIS iOS system-store modules read made-up stores of the shapes measured on real extractions."""
import json
import pathlib
import plistlib
import sqlite3
import sys
import tempfile
import unittest
from datetime import datetime

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[2]))
# pylint: disable=wrong-import-position
from scripts.lexis_artifacts import (LEXIS_DeviceLifecycle, LEXIS_DeviceName, LEXIS_IdentityServices,
                                     LEXIS_KeyTransparency, LEXIS_NsurlsessiondTasks, LEXIS_StatusKit)
from scripts.lexis_artifacts.lexis_common import HERE, load
# pylint: enable=wrong-import-position

# LEXIS_WeatherLocations retired: the public appleWeather.py now has weatherDataLocations; this guards it
weather = load(HERE.parent / 'artifacts' / 'appleWeather.py', 'weather_public_guard')

MAC_2024 = 725760000.0         # 2024-01-01 00:00:00 UTC as Mac absolute seconds
UNIX_2024 = int(MAC_2024) + 978307200   # the same instant as Unix seconds
BINARY = plistlib.FMT_BINARY    # pylint: disable=no-member


class Context:
    def __init__(self, files):
        self.files = [str(f) for f in files]

    def get_files_found(self):
        return self.files

    @staticmethod
    def get_relative_path(path):
        return pathlib.Path(path).name


def nska(*objects):
    return plistlib.dumps({'$archiver': 'NSKeyedArchiver', '$version': 100000, '$top': {'root': plistlib.UID(1)},
                           '$objects': ['$null', *objects]}, fmt=BINARY)


def db(directory, name, script, rows=()):
    path = pathlib.Path(directory) / name
    con = sqlite3.connect(path)
    con.executescript(script)
    for sql, values in rows:
        con.execute(sql, values)
    con.commit()
    con.close()
    return path


def run(module, func, files):
    headers, rows, _ = getattr(module, func).__wrapped__(Context(files))
    names = [h if isinstance(h, str) else h[0] for h in headers]
    return [dict(zip(names, r)) for r in rows]


class TestIosSystemStores(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.mkdtemp()

    def test_statuskit_names_the_status_type_from_the_other_file(self):
        cloud = db(self.dir, 'statuskit-cloud.db', '''
            CREATE TABLE ZCHANNEL (Z_PK INTEGER PRIMARY KEY, ZIDENTIFIER TEXT, ZSTATUSTYPE TEXT);
            CREATE TABLE ZRECEIVEDINVITATION (ZCHANNEL INTEGER, ZDATEINVITATIONCREATED REAL, ZINVITATIONIDENTIFIER TEXT,
              ZINVITEDHANDLE TEXT, ZSENDERHANDLE TEXT, ZSTATUSTYPEIDENTIFIER TEXT, ZINVITATIONPAYLOAD BLOB);
            CREATE TABLE ZINVITEDUSER (ZCHANNEL INTEGER, ZDATEINVITATIONPAYLOADCREATED REAL, ZINVITEDHANDLE TEXT,
              ZSENDERHANDLE TEXT, ZINVITATIONPAYLOAD BLOB);''', [
            ("INSERT INTO ZCHANNEL VALUES (1, 'chanA', 'com.apple.focus.status')", ()),
            ('INSERT INTO ZRECEIVEDINVITATION VALUES (1, ?, ?, ?, ?, NULL, ?)',
             (MAC_2024, 'inv-1', '+100', '+200', plistlib.dumps({'a': ['x']}, fmt=BINARY))),
            ('INSERT INTO ZINVITEDUSER VALUES (1, NULL, ?, ?, NULL)', ('a@example.com', '+100'))])
        local = db(self.dir, 'statuskit-local-v1.db', '''
            CREATE TABLE ZSTATUS (ZDATECREATED REAL, ZDATEEXPIRED INTEGER, ZDATEPUBLISHED REAL, ZDATERECEIVED REAL,
              ZCHANNELIDENTIFIER TEXT, ZUNIQUEIDENTIFIER TEXT, ZRAWDATA BLOB);''', [
            ('INSERT INTO ZSTATUS VALUES (?, ?, ?, ?, ?, ?, ?)',
             (MAC_2024, MAC_2024 + 3600, MAC_2024, MAC_2024 + 5, 'chanA', 'u-1',
              plistlib.dumps({'r': 1}, fmt=BINARY)))])
        rows = run(LEXIS_StatusKit, 'statusKitSharing', [cloud, str(cloud) + '-wal', local])
        self.assertEqual([r['Event'] for r in rows], ['Invitation received', 'Invited user', 'Status'])
        self.assertTrue(all(r['Status Type'] == 'com.apple.focus.status' for r in rows))
        self.assertEqual(str(rows[0]['Time']), '2024-01-01 00:00:00+00:00')
        self.assertEqual((rows[0]['Sender Handle'], rows[0]['Invited Handle']), ('+200', '+100'))
        self.assertEqual(json.loads(rows[0]['Raw Payload']), {'a': ['x']})
        self.assertEqual(rows[1]['Time'], '')
        self.assertEqual(str(rows[2]['Expired']), '2024-01-01 01:00:00+00:00')
        self.assertEqual([r['Source File'] for r in rows],
                         ['statuskit-cloud.db', 'statuskit-cloud.db', 'statuskit-local-v1.db'])

    def test_ids_reads_unix_firewall_times_and_survives_an_absent_table(self):
        firewall = db(self.dir, 'ids-firewall-identityservicesd.db', '''
            CREATE TABLE firewall_record (handle TEXT, merge_id TEXT, service TEXT, category INTEGER, is_donated INTEGER,
              last_seen_date INTEGER, last_modified_date INTEGER);''', [
            ("INSERT INTO firewall_record VALUES ('tel:+1', 'm', 'com.apple.ess', 3, 0, ?, ?)", (UNIX_2024, UNIX_2024)),
            ("INSERT INTO firewall_record VALUES ('tel:+2', 'n', 'com.apple.ess', 3, 0, 0, 0)", ())])
        rows = run(LEXIS_IdentityServices, 'idsFirewallHandles', [firewall])
        self.assertEqual(str(rows[0]['Last Seen']), '2024-01-01 00:00:00+00:00')
        self.assertEqual((rows[1]['Last Seen'], rows[1]['Last Modified']), ('', ''))   # 0: no date, not 1970
        self.assertEqual(rows[0]['Source File'], 'ids-firewall-identityservicesd.db')
        empty = db(pathlib.Path(tempfile.mkdtemp()), 'ids-firewall-identityservicesd.db', 'CREATE TABLE other (x);')
        self.assertEqual(run(LEXIS_IdentityServices, 'idsFirewallHandles', [empty]), [])

    def test_ids_query_lists_identities_short_handles_and_off_grid_pairs(self):
        path = db(self.dir, 'ids-query.db', '''
            CREATE TABLE ZIDSQUERYSDPUBLICIDENTITY (ZPERSISTEDDATE REAL, ZSERVICE TEXT, ZURI TEXT);
            CREATE TABLE ZIDSQUERYSDSHORTHANDLE (ZPERSISTEDDATE REAL, ZSHORTHANDLE TEXT, ZURI TEXT);
            CREATE TABLE ZIDSOFFGRIDDELIVERYDONATEDHANDLE (ZPRIORITY INTEGER, ZFROMURI TEXT, ZTOURI TEXT);''', [
            ("INSERT INTO ZIDSQUERYSDPUBLICIDENTITY VALUES (?, 'com.apple.madrid', 'mailto:a@example.com')", (MAC_2024,)),
            ("INSERT INTO ZIDSQUERYSDSHORTHANDLE VALUES (?, 'AbC=', 'tel:+1')", (MAC_2024,)),
            ("INSERT INTO ZIDSQUERYSDSHORTHANDLE VALUES (0, 'DeF=', 'tel:+2')", ()),
            ("INSERT INTO ZIDSOFFGRIDDELIVERYDONATEDHANDLE VALUES (1, 'tel:+1', 'tel:+2')", ())])
        rows = run(LEXIS_IdentityServices, 'idsQueryHandles', [path])
        self.assertEqual([r['Record'] for r in rows],
                         ['Public identity', 'Short handle', 'Short handle', 'Off-grid donated handle'])
        self.assertEqual(str(rows[0]['Persisted']), '2024-01-01 00:00:00+00:00')
        self.assertEqual(rows[2]['Persisted'], '')   # 0: no date, not 2001
        self.assertEqual(rows[3]['Source File'], 'ids-query.db')
        self.assertEqual((rows[3]['Handle'], rows[3]['To Handle']), ('tel:+1', 'tel:+2'))

    def test_key_transparency_reads_requests_verifications_and_the_archived_error(self):
        path = db(self.dir, 'TransparencyModel.sqlite', '''
            CREATE TABLE ZKTREQUEST (ZREQUESTTIME REAL, ZRESPONSETIME REAL, ZIDSRESPONSETIME REAL, ZAPPLICATION TEXT,
              ZURI TEXT, ZVERIFICATIONRESULT INTEGER, ZTYPE INTEGER, ZRESPONSEERRORCODE INTEGER);
            CREATE TABLE ZIDSKTVERIFICATION (ZCREATIONTIME REAL, ZIDSRESPONSETIME REAL, ZAPPLICATION TEXT, ZURI TEXT,
              ZVERIFICATIONRESULT INTEGER, ZTYPE INTEGER, ZFAILURE BLOB);
            CREATE TABLE ZPEERSTATE (ZURI TEXT, ZAPPLICATION TEXT, ZOPTEDIN INTEGER, ZEVEROPTEDIN INTEGER,
              ZEVERCOMPLETEDVERIFICATION INTEGER);''', [
            ("INSERT INTO ZKTREQUEST VALUES (?, ?, NULL, 'IDS', 'ids://tel:+1', 1, 0, 0)", (MAC_2024, MAC_2024 + 1)),
            ("INSERT INTO ZIDSKTVERIFICATION VALUES (?, NULL, 'FT', 'ids://mailto:a@example.com', 2, 1, ?)",
             (MAC_2024, nska({'NSCode': -7, 'NSDomain': plistlib.UID(2), '$class': plistlib.UID(3)},
                             'TransparencyErrorVerify', {'$classname': 'NSError', '$classes': ['NSError', 'NSObject']}))),
            ("INSERT INTO ZPEERSTATE VALUES ('ids://tel:+1', 'IDS', 0, 1, 1)", ())])
        rows = run(LEXIS_KeyTransparency, 'keyTransparencyVerifications', [path])
        self.assertEqual([r['Record'] for r in rows], ['Key lookup', 'IDS verification'])
        self.assertEqual(str(rows[0]['Response']), '2024-01-01 00:00:01+00:00')
        self.assertEqual((rows[1]['Failure'], rows[1]['Source File']),
                         ('TransparencyErrorVerify -7', 'TransparencyModel.sqlite'))
        peers = run(LEXIS_KeyTransparency, 'keyTransparencyPeers', [path])
        self.assertEqual((peers[0]['Ever Opted In (as stored)'], peers[0]['Source File']), (1, 'TransparencyModel.sqlite'))

    def test_weather_takes_coordinates_from_the_cached_row_ids(self):
        data = db(self.dir, 'weather-data.db', '''
            CREATE TABLE locationInfo (id TEXT, modified REAL, expires REAL, model BLOB);
            CREATE TABLE currentWeather (id TEXT, modified REAL, expires REAL, model BLOB);
            CREATE TABLE lastFetch (id TEXT, timestamp REAL, products TEXT);''', [
            ("INSERT INTO locationInfo VALUES ('43.123,-11.654,it-IT', ?, ?, NULL)", (UNIX_2024, UNIX_2024 + 60)),
            ("INSERT INTO currentWeather VALUES ('garbage', ?, NULL, NULL)", (UNIX_2024,)),
            ("INSERT INTO lastFetch VALUES ('43.1,11.6', ?, 'currentWeather')", (UNIX_2024,))])
        rows = run(weather, 'weatherDataLocations', [data])
        self.assertEqual([r['Table'] for r in rows], ['locationInfo', 'currentWeather'])  # lastFetch: appleWeather.py
        self.assertEqual((rows[0]['Latitude'], rows[0]['Longitude']), (43.123, -11.654))
        self.assertEqual(str(rows[0]['Expires']), '2024-01-01 00:01:00+00:00')
        self.assertEqual((rows[1]['Latitude'], rows[1]['Longitude'], rows[1]['ID (as stored)']), ('', '', 'garbage'))

    def test_background_tasks_add_the_current_request_url(self):
        request = nska({'NS.base': plistlib.UID(0), 'NS.relative': plistlib.UID(2)}, 'https://example.com/upload')
        error = nska({'NSCode': -1001, 'NSDomain': plistlib.UID(2)}, 'NSURLErrorDomain')
        path = db(self.dir, 'tasks.sqlite', '''
            CREATE TABLE session_tasks (creation_time REAL, bundle_id TEXT, current_request BLOB,
              original_request BLOB, task_description TEXT, task_kind INTEGER, state INTEGER,
              count_of_bytes_sent INTEGER, count_of_bytes_received INTEGER, error BLOB, file_url, download_file_url,
              identifier INTEGER);''',
                  [('INSERT INTO session_tasks VALUES (?, ?, ?, NULL, ?, 1, 3, 10, 20, ?, NULL, NULL, 7)',
                    (MAC_2024, 'com.example.app', request, 'upload', error))])
        row = run(LEXIS_NsurlsessiondTasks, 'nsurlsessiondTasks', [path])[0]
        self.assertEqual(row['Current Request URL'], 'https://example.com/upload')
        self.assertEqual((row['Error Domain'], row['Error Code']), ('NSURLErrorDomain', -1001))  # public since #3119
        self.assertEqual((row['Bytes Sent'], row['Identifier'], row['Session ID']), (10, 7, ''))  # upstream's columns
        self.assertEqual(str(row['Creation Time']), '2024-01-01 00:00:00+00:00')

    def test_software_update_dates(self):
        update = pathlib.Path(self.dir) / 'last_update_result.plist'
        update.write_bytes(plistlib.dumps({'BootUUID': 'B', 'PreviousRestoreDate': datetime(2024, 1, 1),
                                           'PreviousUpdateState': 2}))
        rows = run(LEXIS_DeviceLifecycle, 'softwareUpdateResult', [update])
        self.assertEqual([(str(r['Time']), r['Event']) for r in rows],
                         [('2024-01-01 00:00:00+00:00', 'Previous restore')])
        self.assertEqual(rows[0]['Source File'], 'last_update_result.plist')

    def test_device_name_extension_lists_every_data_ark_key(self):
        ark = pathlib.Path(self.dir) / 'data_ark.plist'
        ark.write_bytes(plistlib.dumps({'-DeviceName': 'Phone', '-TimeIntervalSince1970': UNIX_2024,
                                        '-BootSessionID': 'B',
                                        'com.apple.mobile.data_sync-Notes': {'AccountNames': []}}))
        self.assertEqual(set(LEXIS_DeviceName.__artifacts_v2__), {'deviceName'})
        headers, _, _ = LEXIS_DeviceName.deviceName.__wrapped__(Context([ark]))
        self.assertEqual(list(headers[:2]), ['Plist Key', 'Recorded Value'])  # upstream's columns first
        rows = run(LEXIS_DeviceName, 'deviceName', [ark])
        self.assertEqual([r['Plist Key'] for r in rows],
                         ['-BootSessionID', '-DeviceName', '-TimeIntervalSince1970',
                          'com.apple.mobile.data_sync-Notes'])
        self.assertEqual(str(rows[2]['Time']), '2024-01-01 00:00:00+00:00')
        self.assertEqual(rows[2]['Recorded Value'], str(UNIX_2024))
        self.assertEqual(rows[3]['Recorded Value'], '{"AccountNames": []}')
        self.assertEqual(rows[1]['Source File'], 'data_ark.plist')

if __name__ == '__main__':
    unittest.main()
