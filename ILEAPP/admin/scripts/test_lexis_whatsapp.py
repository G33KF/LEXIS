"""LEXIS_WhatsApp (iLEAPP) runs every WhatsApp artifact once per app group container, so WhatsApp
Business is read beside WhatsApp, and leaves out a container of another app."""
import pathlib
import plistlib
import sqlite3
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[2]))
from scripts.lexis_artifacts import LEXIS_WhatsApp as lexis  # pylint: disable=wrong-import-position


def container(root, uuid, identifier, name, own=None):
    folder = root / 'private/var/mobile/Containers/Shared/AppGroup' / uuid
    folder.mkdir(parents=True)
    files = [folder / 'ContactsV2.sqlite', folder / lexis._METADATA]  # pylint: disable=protected-access
    connection = sqlite3.connect(files[0])
    connection.execute('''CREATE TABLE ZWAADDRESSBOOKCONTACT (ZFULLNAME TEXT, ZABOUTTEXT TEXT,
        ZABOUTTIMESTAMP REAL, ZPHONENUMBER TEXT, ZPHONENUMBERLABEL TEXT, ZWHATSAPPID TEXT, ZIDENTIFIER TEXT)''')
    connection.execute('INSERT INTO ZWAADDRESSBOOKCONTACT VALUES (?, NULL, NULL, NULL, NULL, NULL, NULL)', (name,))
    connection.commit()
    connection.close()
    files[1].write_bytes(plistlib.dumps({'MCMMetadataIdentifier': identifier}))
    if own:
        prefs = folder / f'Library/Preferences/{identifier}.plist'
        prefs.parent.mkdir(parents=True)
        prefs.write_bytes(plistlib.dumps({'OwnJabberID': own}))
        files.append(prefs)
    return files


class Context:
    def __init__(self, files):
        self.files = [str(f) for f in files]

    def get_files_found(self):
        return self.files


class TestContainers(unittest.TestCase):
    def test_both_apps_read_other_app_left_out(self):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as directory:  # the base keeps the db open
            root = pathlib.Path(directory)
            files = (container(root, 'A', 'group.net.whatsapp.WhatsApp.shared', 'alice', '111@s.whatsapp.net')
                     + container(root, 'B', 'group.net.whatsapp.WhatsAppSMB.shared', 'bob')
                     + container(root, 'C', 'group.com.example.other', 'decoy'))
            with patch.object(lexis.wa, 'logfunc', create=True):
                headers, rows, source = getattr(lexis, 'whatsAppContacts').__wrapped__(Context(files))
            self.assertEqual(headers[-3:], ('Account ID', 'Account Name', 'App'))
            self.assertEqual(sorted((r[1], r[-3], r[-1]) for r in rows),
                             [('alice', '111@s.whatsapp.net', 'WhatsApp'),
                              ('bob', 'group.net.whatsapp.WhatsAppSMB.shared', 'WhatsApp Business')])
            self.assertEqual(len(source.split('\n')), 2)
            self.assertNotIn('/C/', source.replace('\\', '/'))

    def test_every_key_replaced_and_loaded(self):
        from scripts import plugin_loader  # pylint: disable=import-outside-toplevel
        with patch('builtins.print'):
            loader = plugin_loader.PluginLoader([plugin_loader.PLUGINPATH])
        specs = {spec.name: spec for spec in loader.plugins}
        keys = set(lexis.wa.__artifacts_v2__) | set(lexis.wax.__artifacts_v2__)
        self.assertEqual(set(lexis.__artifacts_v2__) - keys, {'whatsAppRecoveredChats', 'whatsAppUnattributedCarvedRecords',
                                                                    'whatsAppAccountIdentification',
                                                                    'whatsAppRecentlySearchedChats', 'whatsAppBusinessProfiles',
                                                                    'whatsAppSearchIndexNotInChatStorage',
                                                                    'whatsAppMessageParentLinks'})
        for key in lexis.__artifacts_v2__:
            self.assertEqual(specs[key].module_name, 'LEXIS_WhatsApp', key)
        self.assertEqual(lexis.__artifacts_v2__['whatsAppRecoveredChats']['name'], 'WhatsApp - Recovered Chats')
        self.assertEqual(lexis.__artifacts_v2__['whatsAppUnattributedCarvedRecords']['name'],
                         'WhatsApp - Unattributed Carved Records')


SCHEMA = '''
CREATE TABLE ZWACHATSESSION (Z_PK INTEGER PRIMARY KEY, ZPARTNERNAME TEXT, ZCONTACTJID TEXT);
CREATE TABLE ZWAMESSAGE (Z_PK INTEGER PRIMARY KEY, ZMESSAGEDATE REAL, ZISFROMME INTEGER, ZFROMJID TEXT, ZTOJID TEXT,
    ZMEDIAITEM INTEGER, ZTEXT TEXT, ZSTARRED INTEGER, ZMESSAGETYPE INTEGER, ZCHATSESSION INTEGER, ZSTANZAID TEXT,
    ZGROUPEVENTTYPE INTEGER);
CREATE TABLE ZWAMEDIAITEM (Z_PK INTEGER PRIMARY KEY, ZMESSAGE INTEGER, ZLONGITUDE REAL, ZLATITUDE REAL,
    ZMEDIALOCALPATH TEXT, ZXMPPTHUMBPATH TEXT, ZMETADATA BLOB);
'''
PEER, GONE = '111@s.whatsapp.net', '222@s.whatsapp.net'


def by_name(headers, rows):
    names = [h if isinstance(h, str) else h[0] for h in headers]
    return [dict(zip(names, r)) for r in rows]


class TestCarving(unittest.TestCase):
    """ChatStorage.sqlite in write-ahead-log mode: the older page versions keep the row ids. Message 1
    edited (same ZSTANZAID and chat), message 2 deleted and its row id given to another message,
    message 3 deleted with its chat."""

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        folder = pathlib.Path(self.tmp.name) / 'private/var/mobile/Containers/Shared/AppGroup/A'
        folder.mkdir(parents=True)
        path = folder / 'ChatStorage.sqlite'
        db = sqlite3.connect(path)
        db.executescript(SCHEMA)
        db.executemany('INSERT INTO ZWACHATSESSION VALUES (?, ?, ?)', [(1, 'Alice', PEER), (2, 'Gone', GONE)])
        db.executemany('INSERT INTO ZWAMESSAGE VALUES (?, ?, 0, ?, NULL, NULL, ?, 0, 0, ?, ?, NULL)',
                       [(1, 700000001.0, PEER, 'hello one', 1, 'S1' * 10), (2, 700000002.0, PEER, 'two', 1, 'S2' * 10),
                        (3, 700000003.0, GONE, 'three', 2, 'S3' * 10)])
        db.commit()
        db.execute('PRAGMA journal_mode = WAL')
        db.execute('PRAGMA wal_autocheckpoint = 0')
        db.execute("UPDATE ZWAMESSAGE SET ZTEXT = 'hello one edited' WHERE Z_PK = 1")
        db.execute('DELETE FROM ZWAMESSAGE WHERE Z_PK = 2')
        db.execute("INSERT INTO ZWAMESSAGE VALUES (2, 700000004.0, 0, ?, NULL, NULL, ?, 0, 0, 1, ?, NULL)",
                   (PEER, 'new ' * 40, 'S9' * 10))
        db.execute('DELETE FROM ZWAMESSAGE WHERE Z_PK = 3')
        db.execute('DELETE FROM ZWACHATSESSION WHERE Z_PK = 2')
        db.commit()
        reader = sqlite3.connect(f'file:{path}?mode=ro', uri=True)
        reader.execute('SELECT count(*) FROM ZWAMESSAGE').fetchone()  # keeps the log on disk past close()
        self.addCleanup(reader.close)
        db.close()
        self.context = Context([path, pathlib.Path(str(path) + '-wal')])
        lexis._RESULTS.clear()  # pylint: disable=protected-access

    def tearDown(self):
        self.tmp.cleanup()

    def run_artifact(self, name):
        with patch.object(lexis.carving, 'logfunc'),                 patch.object(lexis.wa, 'logfunc', create=True):
            headers, rows, _ = getattr(lexis, name).__wrapped__(self.context)
        return headers, by_name(headers, rows)

    def test_reused_row_id_deleted_edit_in_history_chat_gone(self):
        headers, rows = self.run_artifact('whatsAppMessages')
        self.assertEqual(headers[-8:], ('Account ID', 'Account Name', 'App') + lexis.carving.RECOVERY)
        by_text = {r['Message']: r for r in rows}
        self.assertEqual(sorted(by_text), ['hello one edited', 'new ' * 40, 'three', 'two'])
        self.assertEqual(len(rows), 4)                                  # the older text is no row
        self.assertEqual(by_text['hello one edited']['Record Status'], '')
        self.assertRegex(by_text['hello one edited']['Edit History'], r'^Earlier Message \(.*, reliability [^)]*\): hello one$')
        reused = by_text['two']
        self.assertEqual((reused['Record Status'], reused['Recovered Via']), ('Deleted', 'carving'))
        self.assertIn(lexis.carving.TIERS['reused'], reused['Recovered'])
        gone = by_text['three']
        self.assertEqual((gone['Record Status'], gone['Chat ID'], gone['Chat In Active Database']),
                         ('Deleted', GONE, 'No'))

    def test_recovered_chats(self):
        _, rows = self.run_artifact('whatsAppRecoveredChats')
        self.assertEqual([(r['Chat Key'], r['Subject'], r['Messages Recovered With It'], r['App']) for r in rows],
                         [(GONE, 'Gone', 1, 'WhatsApp')])
        self.assertEqual(self.run_artifact('whatsAppUnattributedCarvedRecords')[1], [])


class TestUnattributed(unittest.TestCase):
    def test_freed_page_fitting_two_tables(self):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as directory:
            folder = pathlib.Path(directory) / 'private/var/mobile/Containers/Shared/AppGroup/A'
            folder.mkdir(parents=True)
            path = folder / 'ChatStorage.sqlite'
            db = sqlite3.connect(path)
            db.executescript(SCHEMA)
            db.execute('PRAGMA secure_delete = 0')
            for name in ('TWIN_A', 'TWIN_B', 'TWIN_C'):
                db.execute(f'CREATE TABLE {name} (P TEXT, Q TEXT, R TEXT, S BLOB)')
            db.executemany('INSERT INTO TWIN_C VALUES (?, ?, ?, ?)',
                           ((f'p{n}', f'q{n}', f'r{n}', b'\x01' * 8) for n in range(300)))
            db.commit()
            db.execute('DROP TABLE TWIN_C')
            db.commit()
            db.close()
            with patch.object(lexis.carving, 'logfunc'):
                headers, rows, source = getattr(lexis, 'whatsAppUnattributedCarvedRecords').__wrapped__(Context([path]))
            rows = by_name(headers, rows)
            self.assertTrue(rows)
            self.assertEqual({(r['Database'], r['Table Candidates'], r['App']) for r in rows},
                             {(str(path), 'TWIN_A, TWIN_B', 'WhatsApp')})
            self.assertEqual(source, str(path))


if __name__ == '__main__':
    unittest.main()


def _pb_varint(value):
    out = b''
    while True:
        byte, value = value & 0x7F, value >> 7
        out += bytes([byte | (0x80 if value else 0)])
        if not value:
            return out


def _pb(field, value):
    """One protobuf field: an int as a varint, bytes or str length-delimited."""
    if isinstance(value, int):
        return _pb_varint(field << 3) + _pb_varint(value)
    value = value.encode() if isinstance(value, str) else value
    return _pb_varint(field << 3 | 2) + _pb_varint(len(value)) + value


class TestQuotesAndReactions(unittest.TestCase):
    """Field 5 of ZWAMEDIAITEM.ZMETADATA names the stanza id replied to; field 7 of
    ZWAMESSAGEINFO.ZRECEIPTINFO holds the reactions (7.1 with a JID, 7.2 without). The public whatsApp now reads
    both (it merged the LEXIS reading): this guards that LEXIS keeps them, in the public columns and values, with
    the LEXIS columns after them."""

    def test_quotes_and_reactions(self):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as directory:
            folder = pathlib.Path(directory) / 'private/var/mobile/Containers/Shared/AppGroup/A'
            folder.mkdir(parents=True)
            path = folder / 'ChatStorage.sqlite'
            db = sqlite3.connect(path)
            db.executescript(SCHEMA.replace('ZGROUPEVENTTYPE INTEGER)',
                                            'ZGROUPEVENTTYPE INTEGER, ZMESSAGEINFO INTEGER, ZGROUPMEMBER INTEGER)') + '''
                CREATE TABLE ZWAMESSAGEINFO (Z_PK INTEGER PRIMARY KEY, ZMESSAGE INTEGER, ZRECEIPTINFO BLOB);
                CREATE TABLE ZWAGROUPMEMBER (Z_PK INTEGER PRIMARY KEY, ZMEMBERJID TEXT);''')
            db.execute("INSERT INTO ZWACHATSESSION VALUES (1, 'Group', 'g@g.us')")
            db.execute("INSERT INTO ZWAGROUPMEMBER VALUES (1, ?)", (PEER,))
            db.executemany('INSERT INTO ZWAMESSAGE VALUES (?, ?, ?, ?, NULL, ?, ?, 0, ?, 1, ?, NULL, ?, ?)', [
                (1, 700000001.0, 0, 'g@g.us', None, 'original', 0, 'Q1', 1, 1),
                (2, 700000002.0, 1, None, 1, 'reply', 0, 'Q2', None, None),
                (3, 700000003.0, 0, 'g@g.us', 2, 'orphan', 0, 'Q3', None, 1),
                (4, 700000004.0, 1, None, None, None, 1, 'Q4', None, None),
                (5, 700000005.0, 0, 'g@g.us', 3, 'to my photo', 0, 'Q5', None, 1)])
            # LEXIS: a reply in another chat quoting a message of the group
            db.execute(f"INSERT INTO ZWACHATSESSION VALUES (2, 'Peer', '{PEER}')")
            db.execute('INSERT INTO ZWAMESSAGE VALUES (6, 700000006.0, 1, NULL, NULL, 4, ?, 0, 0, 2, ?, NULL, '
                       'NULL, NULL)', ('private reply', 'Q6'))
            db.executemany('INSERT INTO ZWAMEDIAITEM (Z_PK, ZMESSAGE, ZMETADATA) VALUES (?, ?, ?)', [
                (1, 2, _pb(1, 7) + _pb(5, 'Q1') + _pb(21, 'x')),   # field 5 after another field
                (2, 3, _pb(5, 'GONE')),
                (3, 5, _pb(5, 'Q4')),
                (4, 6, _pb(5, 'Q1'))])
            receipt = _pb(7, _pb(1, _pb(1, 'Q1') + _pb(2, GONE) + _pb(3, '👍') + _pb(4, 1700000002000))
                          + _pb(2, _pb(1, 'Q1') + _pb(2, '❤') + _pb(3, 1700000001000))
                          + _pb(2, _pb(1, 'Q1') + _pb(2, '') + _pb(3, 1700000003000)))   # removed: not listed
            db.execute('INSERT INTO ZWAMESSAGEINFO VALUES (1, 1, ?)', (receipt,))
            db.commit()
            db.close()
            with patch.object(lexis.wa, 'check_in_media', lambda *a: ''):
                headers, rows, _ = lexis.whatsAppMessages.__wrapped__(Context([path]))
            named = by_name(headers, rows)
            got = {r['Message']: (r['Quoted Sender'], r['Quoted Message'], r['Reactions']) for r in named}
            other = {r['Message']: r['Quoted In Another Chat'] for r in named}
            self.assertEqual(got, {
                'original': ('', '', f'❤; 👍 {GONE}'),
                'reply': (PEER, 'original', ''),
                'orphan': ('', '[no match in this chat: stanza id GONE]', ''),
                None: ('', '', ''),
                'to my photo': ('Local User', '[message type 1]', ''),
                'private reply': ('', '[no match in this chat: stanza id Q1]', '')})
            self.assertEqual(other['private reply'], f'g@g.us: {PEER}: original')
            self.assertEqual(other['orphan'], '')   # no message anywhere has GONE
            self.assertEqual(other['reply'], '')    # matched in its own chat
            names = [h if isinstance(h, str) else h[0] for h in headers]
            start = names.index('Chat Address Book Name (from LID)') + 1   # the last public column
            self.assertEqual(names[start:start + 6], ['Message Type', 'Description', 'Quoted In Another Chat',
                                                      'Account ID', 'Account Name', 'App'])


class TestProfilePhotos(unittest.TestCase):
    """Media/Profile of each WhatsApp container, through the public WhatsApp - Profile Photos (JID from
    ZWAPROFILEPICTUREITEM only, the full photo before the thumbnail, the newest picture first) with the LEXIS JID
    built from the file name after the public columns, and a container without ChatStorage.sqlite read too."""
    def test_rows_per_container(self):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as directory:
            root = pathlib.Path(directory)
            files = []
            group = '1' * 16   # over the 15 digits of E.164: a group
            for uuid, identifier, own, names in (
                    ('A', 'group.net.whatsapp.WhatsApp.shared', '111@s.whatsapp.net',
                     ['Photo.jpg', '222-100.thumb', '222-100.jpg', '222-90.thumb', f'{group}-5.thumb', '333-7.thumb',
                      'x.jpg']),
                    ('B', 'group.net.whatsapp.WhatsAppSMB.shared', None, ['222-100.thumb']),
                    ('C', 'group.com.example.other', None, ['444-1.jpg'])):
                files += container(root, uuid, identifier, 'n', own)
                folder = root / 'private/var/mobile/Containers/Shared/AppGroup' / uuid
                (folder / 'Media/Profile').mkdir(parents=True)
                for name in names:
                    (folder / 'Media/Profile' / name).write_bytes(b'\xff\xd8\xff')
                    files.append(folder / 'Media/Profile' / name)
                if uuid == 'A':
                    db = sqlite3.connect(folder / 'ChatStorage.sqlite')
                    db.execute('CREATE TABLE ZWAPROFILEPICTUREITEM (ZJID TEXT, ZPATH TEXT)')
                    db.execute("INSERT INTO ZWAPROFILEPICTUREITEM VALUES ('333@lid', 'Media/Profile/333-7')")
                    db.commit()
                    db.close()
                    files.append(folder / 'ChatStorage.sqlite')
            with patch.object(lexis.wa, 'check_in_media', lambda path, name='': name):
                headers, rows, source = lexis.whatsAppProfilePhotos.__wrapped__(Context(files))
            self.assertEqual(headers, ('JID', 'User ID (file name)', 'Kind', ('Photo', 'media'), 'JID Built From File Name',
                                       'Account ID', 'Account Name', 'App'))
            own, biz = ('111@s.whatsapp.net', '', 'WhatsApp'), ('group.net.whatsapp.WhatsAppSMB.shared', '', 'WhatsApp Business')
            self.assertEqual(rows, [
                ('', group, 'Unknown', f'{group}-5.thumb', f'{group}@g.us') + own,
                ('', '222', 'Unknown', '222-100.jpg', '222@s.whatsapp.net') + own,
                ('', '222', 'Unknown', '222-90.thumb', '222@s.whatsapp.net') + own,
                ('333@lid', '333', 'Contact (LID)', '333-7.thumb', '') + own,
                ('', '', 'Local account (inferred)', 'Photo.jpg', '') + own,
                ('', '222', 'Unknown', '222-100.thumb', '222@s.whatsapp.net') + biz])
            self.assertEqual(len(source.split('\n')), 7)   # the six photos and the ChatStorage.sqlite that named one
            self.assertNotIn('/C/', source.replace('\\', '/'))


class TestAccountIdentification(unittest.TestCase):
    """The number of each container from its preferences, in order, and why none was found; a container with no
    metadata file is named by its preferences."""
    def test_sources_and_reasons(self):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as directory:
            base = pathlib.Path(directory) / 'private/var/mobile/Containers/Shared/AppGroup'
            files = []
            for uuid, identifier, prefs, metadata in (
                    ('A', 'group.net.whatsapp.WhatsApp.shared', {'LastOwnJabberID': '111@s.whatsapp.net', 'FullUserName': ' Al '}, False),
                    ('B', 'group.net.whatsapp.WhatsAppSMB.shared', {'OwnCountryCode': '39', 'OwnPhoneNumber': '222 333'}, True),
                    ('C', 'group.net.whatsapp.WhatsApp.shared', {'FullUserName': 'Cy'}, True),
                    ('D', 'group.net.whatsapp.WhatsApp.shared', None, True)):
                folder = base / uuid
                folder.mkdir(parents=True)
                (folder / 'ChatStorage.sqlite').write_bytes(b'')
                files.append(folder / 'ChatStorage.sqlite')
                if metadata:
                    (folder / lexis._METADATA).write_bytes(plistlib.dumps({'MCMMetadataIdentifier': identifier}))  # pylint: disable=protected-access
                    files.append(folder / lexis._METADATA)  # pylint: disable=protected-access
                if prefs is not None:
                    path = folder / f'Library/Preferences/{identifier}.plist'
                    path.parent.mkdir(parents=True)
                    path.write_bytes(plistlib.dumps(prefs))
                    files.append(path)
            headers, rows, source = lexis.whatsAppAccountIdentification.__wrapped__(Context(files))
            self.assertEqual(headers, ('App', 'Account ID', 'Number Source', 'Push Name', 'Reason Number Not Found'))
            self.assertEqual(rows, [
                ('WhatsApp', '111@s.whatsapp.net', 'LastOwnJabberID', 'Al', ''),
                ('WhatsApp Business', '39222333@s.whatsapp.net', 'OwnCountryCode and OwnPhoneNumber', '', ''),
                ('WhatsApp', 'group.net.whatsapp.WhatsApp.shared', '', 'Cy', 'preferences present, no number in them'),
                ('WhatsApp', 'group.net.whatsapp.WhatsApp.shared', '', '', 'app preferences not in the extraction')])
            self.assertEqual(len(source.split('\n')), 3)

    def test_country_code_prefixed_unless_the_number_is_written_international(self):
        """A national number that begins with the country code digits keeps the code, and Number Source says so;
        only + or 00 marks a number as already international. Invented values."""
        self.assertEqual(lexis._number({'OwnCountryCode': '39', 'OwnPhoneNumber': '393 111 2222'}),  # pylint: disable=protected-access
                         ('393931112222@s.whatsapp.net', 'OwnCountryCode and OwnPhoneNumber (the number begins with '
                          'the country code: read as national, the code prefixed)'))
        self.assertEqual(lexis._number({'OwnCountryCode': '39', 'OwnPhoneNumber': '+39 333 111 2222'}),  # pylint: disable=protected-access
                         ('393331112222@s.whatsapp.net', 'OwnPhoneNumber'))
        self.assertEqual(lexis._number({'OwnCountryCode': '39', 'OwnPhoneNumber': '0039 333 111 2222'})[0],  # pylint: disable=protected-access
                         '393331112222@s.whatsapp.net')


def _wire(number, value):
    """One protobuf field: an int as a varint, bytes as length-delimited."""
    def varint(v):
        out = b''
        while True:
            out += bytes([(v & 0x7F) | (0x80 if v > 0x7F else 0)])
            v >>= 7
            if not v:
                return out
    if isinstance(value, int):
        return varint(number << 3) + varint(value)
    return varint(number << 3 | 2) + varint(len(value)) + value


class TestLoggedCall(unittest.TestCase):
    """A type-59 message with no CallHistory call reads its call off ZMETADATA field 87.1 (invented values, real shape)."""
    @staticmethod
    def blob(video, outcome, seconds):
        log = _wire(1, video) + _wire(2, outcome) + _wire(3, seconds) + _wire(5, _wire(1, b'100000000000001@lid'))
        return _wire(35, 1767225600) + _wire(87, _wire(1, log) + _wire(3, 1)) + _wire(117, 1)

    def test_fields_worded_as_call_history_calls(self):
        logged = lexis.wa._logged_call  # pylint: disable=protected-access
        self.assertEqual(logged(self.blob(1, 3, 125), True),
                         'Outgoing video call · Rejected (call log outcome 3) · 00:02:05 · from the message metadata')
        self.assertEqual(logged(self.blob(0, 1, 0), False),
                         'Incoming voice call · Missed (call log outcome 1) · 00:00:00 · from the message metadata')
        self.assertEqual(logged(self.blob(0, 2, 3725), False),   # no label for 2: as stored
                         'Incoming voice call · call log outcome 2 · 01:02:05 · from the message metadata')

    def test_no_call_log_gives_nothing(self):
        logged = lexis.wa._logged_call  # pylint: disable=protected-access
        for metadata in (None, 'text', b'', _wire(17, 2), self.blob(1, 0, 60)[:-12]):
            self.assertEqual(logged(metadata, True), '')


class TestMessageTypes(unittest.TestCase):
    """Every ZMESSAGETYPE is named and a row with no text or media says what it holds (invented values, real shape)."""
    @staticmethod
    def row(message_type, **cols):
        base = {'ZMESSAGETYPE': message_type, 'ZTEXT': None, 'ZMEDIALOCALPATH': None, 'ZVCARDNAME': None,
                'ZVCARDSTRING': None, 'ZLATITUDE': None, 'ZLONGITUDE': None, 'MEDIATITLE': None}
        return base | cols

    def test_labels(self):
        label = lexis.wa._type_label  # pylint: disable=protected-access
        self.assertEqual(label(4, 'BEGIN:VCARD'), 'Contact card (type 4)')
        self.assertEqual(label(54, 'video/mp4'), 'Video (type 54)')       # unlabelled: by its media item's MIME type
        self.assertEqual(label(38, 'image/jpeg'), 'Image (type 38)')
        self.assertEqual(label(66, None), 'Type 66 (as stored)')
        self.assertEqual(label(77, '51.5;6.7'), 'Type 77 (as stored)')    # not a MIME type
        self.assertEqual(label(None, None), '')

    def test_descriptions(self):
        describe = lexis.wa._description  # pylint: disable=protected-access
        vcard = 'BEGIN:VCARD\nVERSION:3.0\nFN:Ada Example\nitem1.TEL;waid=15550001111:+1 555 000 1111\nTEL;TYPE=HOME:+1 555 2\nEND:VCARD'
        self.assertEqual(describe(self.row(4, ZVCARDNAME='Ada Example', ZVCARDSTRING=vcard), 'Contact card (type 4)'),
                         'Contact card: Ada Example · +1 555 000 1111, +1 555 2')
        self.assertEqual(describe(self.row(5, ZLATITUDE=51.5, ZLONGITUDE=6.75), 'Location (type 5)'), 'Location: 51.5, 6.75')
        self.assertEqual(describe(self.row(14, MEDIATITLE='3EB0AAAABBBBCCCCDDDD'), 'Deleted message (type 14)'),
                         'Deleted message (type 14) · ID 3EB0AAAABBBBCCCCDDDD (ZTITLE as stored)')
        self.assertEqual(describe(self.row(66), 'Type 66 (as stored)'),
                         'Type 66 (as stored) · no text, file path or call is stored in this message')
        self.assertEqual(describe(self.row(0, ZTEXT='hello'), 'Text (type 0)'), '')
        self.assertEqual(describe(self.row(1, ZMEDIALOCALPATH='Media/x.jpg'), 'Image (type 1)'), '')

    def test_lexis_description_keeps_what_the_public_columns_leave_blank(self):
        """A call logged in a type-59 message's metadata and the types of a type-6 row, which the public Call Result
        and System Event leave blank, are in Description."""
        describe = lexis.wa._lexis_description  # pylint: disable=protected-access
        extra = {'ZMETADATA': None, 'ZISFROMME': 0, 'ZGROUPEVENTTYPE': None}
        self.assertEqual(describe(self.row(59, **(extra | {'ZMETADATA': TestLoggedCall.blob(0, 1, 0)})), 'Call (type 59)'),
                         'Incoming voice call · Missed (call log outcome 1) · 00:00:00 · from the message metadata')
        self.assertEqual(describe(self.row(59, **extra), 'Call (type 59)'),
                         'Call (type 59) · no text, file path or call is stored in this message')
        self.assertEqual(describe(self.row(6, **(extra | {'ZGROUPEVENTTYPE': 3})), 'System message (type 6)'),
                         'message type 6, event type 3 (as stored)')
