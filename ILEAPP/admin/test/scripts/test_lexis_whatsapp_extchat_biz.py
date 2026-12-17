"""LEXIS_WhatsApp: recently searched chats and message parent links (ExtChatDB/ExtChatDatabase.sqlite) and business
profiles (Biz/Biz.sqlite). The ExtChatDatabase and Biz tables copy the real schema seen on a private sample; the
ChatStorage tables keep only the columns read. Every row value is invented."""
import pathlib
import plistlib
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_WhatsApp as wa  # pylint: disable=wrong-import-position

EXT = '''
CREATE TABLE message_parent_association( stanza_id TEXT NOT NULL, parent_stanza_id TEXT NOT NULL, type INTEGER NOT NULL,
  sort LONG_INT NOT NULL, chat_jid TEXT NOT NULL, PRIMARY KEY (stanza_id, chat_jid, type) );
CREATE TABLE recently_searched_chats( recent_chat_row_id INTEGER NOT NULL PRIMARY KEY, search_timestamp INTEGER NOT NULL );
INSERT INTO recently_searched_chats VALUES (2, 1700000000), (9, 1700000500);
INSERT INTO message_parent_association VALUES ('S2', 'S1', 1, 1, 'c1@lid'), ('S3', 'S1', 10, 2, 'c1@lid');
'''
STORE = '''
CREATE TABLE ZWACHATSESSION (Z_PK INTEGER PRIMARY KEY, ZCONTACTJID VARCHAR, ZPARTNERNAME VARCHAR);
CREATE TABLE ZWAMESSAGE (Z_PK INTEGER PRIMARY KEY, ZCHATSESSION INTEGER, ZMESSAGETYPE INTEGER, ZSTANZAID VARCHAR,
  ZTEXT VARCHAR, ZVCARDSTRING VARCHAR);
INSERT INTO ZWACHATSESSION VALUES (2, 'c1@lid', 'Chat one');
INSERT INTO ZWAMESSAGE VALUES (1, 2, 1, 'S1', NULL, NULL), (2, 2, 0, 'S2', 'reply', NULL), (3, 2, 0, 'S3', 'a', NULL),
  (4, 2, 0, 'S3', 'b', NULL);
'''
BIZ = '''
CREATE TABLE ZWABIZCATEGORYDATA ( Z_PK INTEGER PRIMARY KEY, Z_ENT INTEGER, Z_OPT INTEGER, ZPROFILE INTEGER,
  Z_FOK_PROFILE INTEGER, ZCATEGORYID VARCHAR, ZNAME VARCHAR );
CREATE TABLE ZWABIZPROFILEDATA ( Z_PK INTEGER PRIMARY KEY, Z_ENT INTEGER, Z_OPT INTEGER, ZFLAGS INTEGER, ZTAG INTEGER,
  ZBOTDATA INTEGER, ZCOVERPHOTO INTEGER, ZCURRENTPRICETIER INTEGER, ZDIRECTCONNECTION INTEGER, ZPROFILEOPTIONS INTEGER,
  ZSTRUCTUREDADDRESS INTEGER, ZLATITUDE FLOAT, ZLONGITUDE FLOAT, ZMEMBERSINCEDATE TIMESTAMP, ZADDRESS VARCHAR,
  ZBUSINESSDESCRIPTION VARCHAR, ZCANONICALVERTICAL VARCHAR, ZCUSTOMURL VARCHAR, ZEMAIL VARCHAR, ZJID VARCHAR,
  ZMEMBERSINCETEXT VARCHAR, ZTIMEZONE VARCHAR, ZVERTICAL VARCHAR, ZWELCOMEMESSAGEPROTOCOLMODE VARCHAR,
  ZCALLHOURSDATA BLOB, ZHOURSCONFIGS BLOB, ZLINKEDACCOUNTS BLOB, ZWEBSITES BLOB , ZOBAPHONENUMBER VARCHAR,
  ZPARENTCOMPANYNAME VARCHAR, ZPARENTCOMPANYLOGOURL VARCHAR, ZISAUTHORIZEDAGENT INTEGER);
CREATE TABLE ZWABIZSERVICEAREADATA ( Z_PK INTEGER PRIMARY KEY, Z_ENT INTEGER, Z_OPT INTEGER, ZAREARADIUSMETERS INTEGER,
  ZPROFILE INTEGER, ZLATITUDE FLOAT, ZLONGITUDE FLOAT, ZAREADESCRIPTION VARCHAR );
CREATE TABLE ZWABIZVERIFIEDNAMEDATA ( Z_PK INTEGER PRIMARY KEY, Z_ENT INTEGER, Z_OPT INTEGER, ZVERIFICATIONLEVEL INTEGER,
  ZEXPIRES TIMESTAMP, ZJID VARCHAR, ZNAME VARCHAR, ZPHONENUMBERJID VARCHAR, ZCERTIFICATEDETAILS BLOB );
INSERT INTO ZWABIZCATEGORYDATA (Z_PK, ZPROFILE, ZNAME) VALUES (1, 10, 'Shop'), (2, 10, 'Cafe');
INSERT INTO ZWABIZSERVICEAREADATA (Z_PK, ZPROFILE, ZLATITUDE, ZLONGITUDE, ZAREARADIUSMETERS) VALUES (1, 10, 1.5, 2.5, 0);
INSERT INTO ZWABIZVERIFIEDNAMEDATA (Z_PK, ZJID, ZNAME, ZVERIFICATIONLEVEL, ZPHONENUMBERJID)
  VALUES (1, 'b1@lid', 'Business one', 2, '100@s.whatsapp.net');
'''


def _archive(strings):
    """A minimal NSKeyedArchiver NSArray of strings."""
    return plistlib.dumps({'$archiver': 'NSKeyedArchiver', '$version': 100000, '$top': {'root': plistlib.UID(1)},
                           '$objects': ['$null', {'NS.objects': [plistlib.UID(3 + i) for i in range(len(strings))],
                                                  '$class': plistlib.UID(2)},
                                        {'$classname': 'NSArray', '$classes': ['NSArray', 'NSObject']}] + strings},
                          fmt=plistlib.PlistFormat.FMT_BINARY)


class Context:
    def __init__(self, files):
        self.files = files

    def get_files_found(self):
        return self.files


def _db(path, script, rows=()):
    pathlib.Path(path).parent.mkdir(parents=True, exist_ok=True)
    con = sqlite3.connect(path)
    con.executescript(script)
    for sql, values in rows:
        con.execute(sql, values)
    con.commit()
    con.close()
    return path


class TestExtChatAndBiz(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()  # pylint: disable=consider-using-with
        self.group = pathlib.Path(self.tmp.name) / 'private/var/mobile/Containers/Shared/AppGroup/ABC'

    def tearDown(self):
        self.tmp.cleanup()

    def test_recently_searched_and_parent_links(self):
        ext = _db(str(self.group / 'ExtChatDB' / 'ExtChatDatabase.sqlite'), EXT)
        store = _db(str(self.group / 'ChatStorage.sqlite'), STORE)
        headers, rows, source = wa.whatsAppRecentlySearchedChats.__wrapped__(Context([ext, store]))
        self.assertEqual(headers[0], ('Search Time', 'datetime'))
        self.assertEqual([r[1:4] for r in rows], [(9, '', ''), (2, 'c1@lid', 'Chat one')])
        self.assertEqual(rows[1][0].year, 2023)
        self.assertEqual(source, ext)
        _, rows, _ = wa.whatsAppMessageParentLinks.__wrapped__(Context([ext, store]))
        # S1 has no text: its type label in brackets; S3 is held by two messages: no single match, left empty
        label = f'[{wa.wa._type_label(1, None)}]'  # pylint: disable=protected-access
        self.assertEqual([r[:7] for r in rows], [(1, 'c1@lid', 'S2', 'reply', 'S1', label, 1),
                                                 (2, 'c1@lid', 'S3', '', 'S1', label, 10)])

    def test_business_profiles(self):
        insert = ('INSERT INTO ZWABIZPROFILEDATA (Z_PK, ZJID, ZMEMBERSINCEDATE, ZMEMBERSINCETEXT, ZLATITUDE, ZLONGITUDE, '
                  'ZWEBSITES, ZHOURSCONFIGS) VALUES (?, ?, ?, ?, ?, ?, ?, ?)')
        biz = _db(str(self.group / 'Biz' / 'Biz.sqlite'), BIZ, [
            (insert, (10, 'b1@lid', 700000000, 'text', 3.5, 4.5, _archive(['https://a.invalid', 'https://b.invalid']), b'xx')),
            (insert, (11, 'b2@lid', 600000000, 'text', None, None, None, None))])
        headers, rows, source = wa.whatsAppBusinessProfiles.__wrapped__(Context([biz]))
        self.assertIn(('Latitude', 'latitude'), headers)
        self.assertEqual([r[2] for r in rows], ['b2@lid', 'b1@lid'])
        first = dict(zip([h[0] if isinstance(h, tuple) else h for h in headers], rows[1]))
        self.assertEqual(first['Member Since'].year, 2023)
        self.assertEqual((first['Verified Name'], first['Verification Level']), ('Business one', 2))
        self.assertEqual((first['Latitude'], first['Longitude']), (3.5, 4.5))
        self.assertEqual(first['Websites'], 'https://a.invalid, https://b.invalid')
        self.assertEqual(first['Hours'], '7878')   # not an archive: shown in hex
        self.assertEqual(first['Categories'], 'Shop, Cafe')
        self.assertEqual(first['Service Areas'], '1.5, 2.5 (0 m)')
        self.assertEqual(rows[0][3:5], ('', None))
        self.assertEqual(source, biz)


if __name__ == '__main__':
    unittest.main()
