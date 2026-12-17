"""The second group of LEXIS iOS system-store modules reads made-up stores of the shapes measured on real
extractions: Shared Albums, FaceTime links, text replacements, follow-ups, Apple Push and the IDS outgoing queue."""
import json
import pathlib
import plistlib
import sys
import tempfile
import unittest
from plistlib import UID

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[2]))
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
# pylint: disable=wrong-import-position
from scripts.artifacts import faceTimeLinks as public_face_time_links  # LEXIS extension retired: guard on upstream
from scripts.lexis_artifacts import (LEXIS_ApplePush, LEXIS_ApplePushChannels, LEXIS_CoreFollowUp,
                                     LEXIS_IdentityServices, LEXIS_SharedAlbums)
from test_lexis_ios_system_stores import BINARY, MAC_2024, UNIX_2024, db, nska, run

DATE = {'NS.time': MAC_2024, '$class': UID(5)}   # an archived NSDate, its class object next (index 5)
NSDATE = {'$classname': 'NSDate', '$classes': ['NSDate', 'NSObject']}


def cls(name):
    """The class object an archived object's $class points to."""
    return {'$classname': name, '$classes': [name, 'NSObject']}


STAMP = '2024-01-01 00:00:00+00:00'
ALBUMS_SQL = '''
    CREATE TABLE Albums (GUID text unique primary key, name text, ctag text, foreignCtag text, url text, obj blob,
      userInfo blob);
    CREATE TABLE AccessControls (GUID text unique primary key, email text, albumGUID text, obj blob, userInfo blob);
    CREATE TABLE Invitations (GUID text unique primary key, albumGUID text, email text, obj blob, userInfo blob);
    CREATE TABLE AssetCollections (GUID text unique primary key, ctag text, albumGUID text, batchDate real,
      photoDate real, photoNumber int, obj blob, userInfo blob);
    CREATE TABLE Comments (GUID text unique primary key, id int, timestamp real, assetCollectionGUID text,
      isCaption int, isMine int, obj blob, userInfo blob);'''


class TestIosSystemStores2(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.mkdtemp()

    def albums(self):
        album = nska({'ownerFullName': UID(2), 'ownerEmail': UID(3), 'subscriptionDate': UID(4),
                      'relationshipState': 1, 'familySharedAlbum': False}, 'Owner A', 'a@example.com', DATE, NSDATE)
        member = nska({'fullName': UID(2), 'isMine': False, 'state': 2, 'personID': UID(3),
                       'subscriptionDate': UID(4)}, 'Member B', 'p-1', DATE, NSDATE)
        invite = nska({'fullName': UID(0), 'isMine': True, 'state': 0})   # UID(0) is $null, as archived
        post = nska({'fullName': UID(2), 'email': UID(3), 'isMine': True, 'assets': UID(4), 'fileName': UID(7)},
                    'Poster C', 'c@example.com', {'NS.objects': [UID(5), UID(6)], '$class': UID(8)},
                    {'mediaAssetType': 1, '$class': UID(10)}, {'mediaAssetType': 2, '$class': UID(10)},
                    {'NS.string': 'IMG_0001.JPG', '$class': UID(9)}, cls('NSArray'), cls('NSMutableString'),
                    cls('MSASAsset'))
        comment = nska({'content': UID(2), 'fullName': UID(3), 'email': UID(4), 'isLike': False},
                       {'NS.string': 'nice', '$class': UID(5)}, 'Member B', 'b@example.com', cls('NSMutableString'))
        return db(self.dir, 'Model.sqlite', ALBUMS_SQL, [
            ("INSERT INTO Albums VALUES ('al-1', 'Trip', NULL, NULL, 'https://example.com/x', ?, NULL)", (album,)),
            ("INSERT INTO AccessControls VALUES ('m-1', 'b@example.com', 'al-1', ?, NULL)", (member,)),
            ("INSERT INTO Invitations VALUES ('i-1', 'al-1', 'd@example.com', ?, NULL)", (invite,)),
            ("INSERT INTO AssetCollections VALUES ('p-1', NULL, 'al-1', ?, ?, 1, ?, NULL)",
             (MAC_2024, MAC_2024 - 60, post)),
            ("INSERT INTO Comments VALUES ('c-1', 1, ?, 'p-1', 0, 0, ?, NULL)", (MAC_2024, comment))])

    def test_shared_albums_decode_the_archived_objects(self):
        store = self.albums()
        files = [store, str(store) + '-wal', pathlib.Path(self.dir) / 'Daemon.sqlite']
        album = run(LEXIS_SharedAlbums, 'sharedAlbums', files)
        self.assertEqual(len(album), 1)
        self.assertEqual(str(album[0]['Subscribed']), STAMP)
        self.assertEqual((album[0]['Album'], album[0]['Owner'], album[0]['Owner Email']),
                         ('Trip', 'Owner A', 'a@example.com'))
        self.assertEqual(album[0]['Source File'], 'Model.sqlite')
        members = run(LEXIS_SharedAlbums, 'sharedAlbumMembers', files)
        self.assertEqual([m['Record'] for m in members], ['Member', 'Invitation'])
        self.assertEqual((members[0]['Album'], members[0]['Name'], members[0]['Person ID']), ('Trip', 'Member B', 'p-1'))
        self.assertEqual(str(members[0]['Subscribed']), STAMP)
        self.assertEqual((members[1]['Subscribed'], members[1]['Name']), ('', ''))   # nothing stored: blank
        self.assertEqual(members[1]['Source File'], 'Model.sqlite')
        posts = run(LEXIS_SharedAlbums, 'sharedAlbumPosts', files)
        self.assertEqual(str(posts[0]['Batch Date']), STAMP)
        self.assertEqual(str(posts[0]['Photo Date (as stored)']), '2023-12-31 23:59:00+00:00')
        self.assertEqual((posts[0]['Name'], posts[0]['File Name'], posts[0]['Media Types (as stored)'],
                          posts[0]['Source File']), ('Poster C', 'IMG_0001.JPG', '1, 2', 'Model.sqlite'))
        comments = run(LEXIS_SharedAlbums, 'sharedAlbumComments', files)
        self.assertEqual((comments[0]['Album'], comments[0]['Comment'], comments[0]['Name'], comments[0]['Post GUID'],
                          comments[0]['Source File']), ('Trip', 'nice', 'Member B', 'p-1', 'Model.sqlite'))

    def test_facetime_links_add_pseudonym_and_originator_identifier_to_the_public_columns(self):
        store = db(self.dir, 'FaceTime.sqlite3', '''
            CREATE TABLE ZCONVERSATIONLINK (Z_PK INTEGER PRIMARY KEY, ZACTIVATED INTEGER, ZLIFETIMETYPE INTEGER,
              ZCREATIONDATE TIMESTAMP, ZEXPIRATIONDATE TIMESTAMP, ZNAME VARCHAR, ZORIGINATORIDENTIFIER VARCHAR,
              ZPSEUDONYM VARCHAR, ZDELETIONDATE TIMESTAMP, ZORIGINATORHANDLE INTEGER);
            CREATE TABLE ZHANDLE (Z_PK INTEGER PRIMARY KEY, ZINVITEDCONVERSATIONLINK INTEGER,
              ZORIGINATORCONVERSATIONLINK INTEGER, ZVALUE VARCHAR);''', [
            ('INSERT INTO ZCONVERSATIONLINK VALUES (1, 1, 0, ?, ?, NULL, ?, ?, NULL, 1)',
             (MAC_2024, int(MAC_2024) + 3600, 'o-1', 'token:abc')),
            ("INSERT INTO ZHANDLE VALUES (1, NULL, 1, '+100')", ()),
            ("INSERT INTO ZHANDLE VALUES (2, 1, NULL, 'x@example.com')", ()),
            ("INSERT INTO ZHANDLE VALUES (3, 2, 2, '+999')", ())])
        rows = run(public_face_time_links, 'faceTimeLinks', [store])
        self.assertEqual(len(rows), 1)
        self.assertEqual(str(rows[0]['Creation Date']), STAMP)
        self.assertEqual(str(rows[0]['Expiration Date']), '2024-01-01 01:00:00+00:00')
        self.assertEqual(rows[0]['Deletion Date'], '')
        self.assertEqual((rows[0]['Originator Handle'], rows[0]['Invited Handles']), ('+100', 'x@example.com'))
        self.assertEqual((rows[0]['Link URL'], rows[0]['Pseudonym'], rows[0]['Originator Identifier']),
                         ('', 'token:abc', 'o-1'))  # no public key: no URL, the pseudonym still shown

    def test_follow_ups(self):
        items = db(self.dir, 'items.db', '''
            CREATE TABLE items (id INTEGER PRIMARY KEY, uuid TEXT, client_identifier TEXT, title TEXT, body TEXT,
              group_identifier TEXT, target_bundle_identifier TEXT, category_identifier TEXT);
            CREATE TABLE notifications (id INTEGER PRIMARY KEY, item_id INTEGER, title TEXT, body TEXT,
              relevance_date INTEGER, creationDate INTEGER);''', [
            ("INSERT INTO items VALUES (1, 'u-1', 'com.apple.authkit', 'Item', 'item body', 'g', 'app', 'c')", ()),
            ("INSERT INTO items VALUES (2, 'u-2', 'com.apple.sus', 'Update', NULL, 'g', 'app', 'c')", ()),
            ("INSERT INTO notifications VALUES (1, 1, 'Note', 'note body', ?, ?)", (UNIX_2024 + 0.5, UNIX_2024))])
        rows = run(LEXIS_CoreFollowUp, 'coreFollowUps', [items])
        self.assertEqual(len(rows), 2)
        self.assertEqual((str(rows[0]['Notification Created']), rows[0]['Item Title'], rows[0]['Notification Title'],
                          rows[0]['Notification Body']), (STAMP, 'Item', 'Note', 'note body'))
        self.assertEqual((rows[1]['Notification Created'], rows[1]['Item Title'], rows[1]['Notification Body']),
                         ('', 'Update', None))
        self.assertEqual(rows[1]['Source File'], 'items.db')

    def test_apple_push_reads_ns_checkpoints_and_payloads(self):
        aps = db(self.dir, 'aps.db', '''
            CREATE TABLE channel (ROWID INTEGER PRIMARY KEY, channel_id TEXT, channel_topic TEXT, environment TEXT,
              token_name TEXT, checkpoint INTEGER);
            CREATE TABLE incoming_message (ROWID INTEGER PRIMARY KEY, guid TEXT, topic TEXT, environment TEXT,
              payload BLOB, from_storage INTEGER, message_id INTEGER, priority INTEGER, date INTEGER,
              push_type INTEGER);''', [
            ("INSERT INTO channel VALUES (1, 'ch', 'com.example.app', 'production', 'Token', ?)",
             (UNIX_2024 * 10 ** 9,)),
            ("INSERT INTO incoming_message VALUES (1, 'g-1', 'com.example.app', 'production', ?, 0, 7, 10, ?, 1)",
             (plistlib.dumps({'aps': {'content-available': 1}}, fmt=BINARY), int(MAC_2024)))])
        channels = run(LEXIS_ApplePushChannels, 'apsPushChannels', [aps])
        self.assertEqual((str(channels[0]['Checkpoint']), channels[0]['Topic']), (STAMP, 'com.example.app'))
        pushes = run(LEXIS_ApplePush, 'apsIncomingPushes', [aps])
        self.assertEqual(str(pushes[0]['Received']), STAMP)
        self.assertEqual(json.loads(pushes[0]['Payload']), {'aps': {'content-available': 1}})
        self.assertEqual(pushes[0]['Source File'], 'aps.db')
        self.assertEqual(set(LEXIS_ApplePush.__artifacts_v2__), {'apsIncomingPushes'})   # the public key only

    def test_ids_outgoing_queue_lists_destinations(self):
        destinations = nska({'NS.objects': [UID(2), UID(4)]}, {'prefixedURI': UID(3)}, 'tel:+100',
                            {'prefixedURI': UID(5)}, 'mailto:x@example.com')
        ids = db(self.dir, 'ids.db', '''
            CREATE TABLE outgoing_message (ROWID INTEGER PRIMARY KEY, guid TEXT, account_guid TEXT,
              destinations BLOB, expiration_date INTEGER, command INTEGER, date INTEGER, is_sent INTEGER,
              queue_one_identifier TEXT, local_destination_device_uuid TEXT, enqueued_date INTEGER);''', [
            ("INSERT INTO outgoing_message VALUES (1, 'g-1', 'acc', ?, 0, 100, ?, 1, 'q', 'dev', ?)",
             (destinations, int(MAC_2024), int(MAC_2024)))])
        rows = run(LEXIS_IdentityServices, 'idsOutgoingQueue', [ids, pathlib.Path(self.dir) / 'ids-query.db'])
        self.assertEqual(len(rows), 1)
        self.assertEqual((str(rows[0]['Created']), rows[0]['Expires'], rows[0]['Source File']), (STAMP, '', 'ids.db'))
        self.assertEqual(rows[0]['Destinations'], 'tel:+100, mailto:x@example.com')


if __name__ == '__main__':
    unittest.main()
