"""LEXIS_CoverMe: vault logins, passwords, account, settings, private numbers, plans and calls, chats and messages,
hidden album, secretary, app events and protection preferences read as stored; one store per Android user; deleted messages carved; an older
schema without a column or a table still gives rows or logs."""
import inspect
import json
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_CoverMe as cm  # pylint: disable=wrong-import-position

_D8 = ',data1 text,data2 text,data3 text,data4 text,data5 text,data6 text,data7 text,data8 text'
SCHEMA = (
    'CREATE TABLE successloginlogs (id integer primary key autoincrement,location text,loginTime text,'
    'messageSendNum integer,phoneCallTime integer,photoSendNum integer,photoReceiveNum integer,dataSend text,'
    'dataReceive text,isMainPassword integer,userFaceImage text,authorityId integer' + _D8 + ')',
    'CREATE TABLE failedloginlogs (id integer primary key autoincrement,failedPassword text,userFaceImage text,'
    'loginTime text,location text,authorityId integer' + _D8 + ')',
    'CREATE TABLE kexinuser (id integer primary key autoincrement,parentId integer,password text,isMainPassword '
    'integer,voicePassword text,question text,aeskey blob,answer text' + _D8 + ')',
    'CREATE TABLE myProfile (id integer primary key autoincrement,userId integer,kexinId integer,headPath text,'
    'fullName text,gender integer,birthday text,mobile text,email text,countryId integer,city text,state text,'
    'company text,versionCode integer,friendVersionCode integer,aboutme text' + _D8 + ')',
    'CREATE TABLE setting (id integer primary key autoincrement,key text,value text,time text' + _D8 + ')',
    'CREATE TABLE tb_private_number (_id integer primary key autoincrement,userId text,displayName text,rewardTime '
    'long,countryCode integer,areaCode integer,voicemailExpireTime long,provision integer,phoneNumber text,'
    'defaultGreetings integer,voicemailStatus integer,useVoicemail integer,voicemailId text,autoSMSReply integer,'
    'autoSMSContent text,payType integer,status integer,tradeNo long,couponId text,productId text,paymentId text,'
    'payWay integer,getNumberTime long,gainTime long,payTime long,expireTime long,primaryFlag integer,silentFlag '
    'integer,suspendFlag integer,callForwardFlag integer,forwardCountryCode integer,forwardDestCode integer,'
    'readFlag integer,planId integer,forwardNumber long' + _D8 + ')',
    'CREATE TABLE tb_private_trialcall (planId text,userId text,planType integer,productId text,phoneNumber text,'
    'planName text,usedMinutesIn long,usedMinutesOut long,maxTotalMinutes long,usedTextsIn long,usedTextsOut long,'
    'maxTotalTexts long,expiration text,startTime long,endTime long,callScope text,textScope text' + _D8 + ')',
    'CREATE TABLE tb_private_history (_id integer primary key autoincrement,userId text,myPhone text,friendPhone '
    'text,call_time long,call_type integer,friend_country_code integer,my_country_code integer,call_length long'
    + _D8 + ')',
    'CREATE TABLE chatgroup (id integer primary key autoincrement,serverId integer,groupType integer,authorityId '
    'integer,groupId text,groupOwnerId text,lastLockLevel integer,lastLockTime integer,groupName text' + _D8 + ')',
    'CREATE TABLE chatgroupmessage (_id integer primary key autoincrement,chatGroupId integer,jucoreMsgId integer,'
    'message text,messgeType integer,messageHigh integer,kexinId text,isSelf integer,chatterName text,time text,'
    'isReadedFlag integer,subMessage text,faceIndex text,albumlevel integer,lockTime text,lockBeginTime text,'
    'isDeleteFromRemote integer,readedCount integer,deleteCount integer,fileProgress integer,fileObjectId integer,'
    'deliverConfirm integer,receiverReceivedFlag integer,senderReceivedTime text,senderReceivedReceiverReadTime '
    'text,aeskeyDecryptFailed integer,lockLevel integer' + _D8 + ', block_modify integer default 1, block integer '
    'default 0, modify_flag integer default 1)',
    'CREATE TABLE album (_id integer primary key autoincrement,orderId integer,albumName text,albumType integer,'
    'albumSubType integer,authorityId integer,defaultFlag integer,field1 integer,field2 integer,field3 text,'
    'field4 text)',
    'CREATE TABLE albumdata (_id integer primary key autoincrement,aId integer,imageUrl text,receiveTime text,'
    'sendOtherFlag integer,albumType integer,deleteTimeFlag integer,msgId integer,videoFlag integer,videoTime '
    'text,videoUrl text,authorityId integer,field1 integer,field2 integer,field3 text,field4 text, backupState '
    'integer default 0)',
    'CREATE TABLE secretary (id integer primary key autoincrement,content integer,time datetime,sender integer,'
    'level integer,state integer,type integer,pre1 integer,pre2 integer,pre3 integer,pre4 integer,pre5 text,'
    'pre6 text' + _D8 + ')',
)
EVENTS = ('CREATE TABLE dt_event_list ( id INTEGER PRIMARY KEY AUTOINCREMENT,backup1,country,appVersion,data,'
          'appName,idfa,sign,sessionid,deviceid,userid INTEGER,osVersion,backup8,osType INTEGER,backup6,backup7,'
          'backup4,bid,backup5,backup2,backup3 )')
PKG = 'ws.coverme.im'


def kexin(folder, messages=2, deleted=(), schema=SCHEMA):
    folder.mkdir(parents=True, exist_ok=True)
    db = sqlite3.connect(folder / 'kexin.db')
    db.execute('PRAGMA secure_delete = OFF')
    for statement in schema:
        db.execute(statement)
    have = {r[0] for r in db.execute("SELECT name FROM sqlite_master WHERE type = 'table'")}

    def put(table, sql, *rows):
        if table in have:
            db.executemany(sql, rows)
    put('successloginlogs', 'INSERT INTO successloginlogs (location, loginTime, messageSendNum, isMainPassword, '
        'authorityId) VALUES (?, ?, ?, 1, 1)', (None, '2026-01-02 10:00:00', 0),
        ('(-1.5,2.5)', '2026-01-02 11:00:00', 3))
    put('failedloginlogs', 'INSERT INTO failedloginlogs (failedPassword, userFaceImage, loginTime) VALUES (?, ?, ?)',
        ('9999', 'images/face/x.jpg', '2026-01-02 09:59:00'))
    put('kexinuser', 'INSERT INTO kexinuser (parentId, password, isMainPassword, aeskey, data8) VALUES (?, ?, ?, ?, ?)',
        (0, 'ab' * 20, 1, b'k' * 64, 'main'))
    put('myProfile', 'INSERT INTO myProfile (userId, kexinId, fullName, gender, countryId, city, email, '
        'friendVersionCode) VALUES (?, ?, ?, ?, ?, ?, ?, ?)',
        (12_345, 678, 'Q2lwaGVy\n', 0, 44, 'Springfield', '', 7))
    put('setting', 'INSERT INTO setting (key, value, time) VALUES (?, ?, ?)',
        ('BindedEmail', 'someone@example.org', str(1_767_348_000_000)),
        ('isShowStartAppAnimation', 'true', str(1_767_348_000_001)))
    put('tb_private_number', 'INSERT INTO tb_private_number (userId, displayName, countryCode, areaCode, phoneNumber, '
        'gainTime, expireTime, status, primaryFlag) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)',
        ('1', 'Number 1', 1, 555, '+1555010', 1_767_348_000_000, 1_767_434_400_000, 0, 1))
    put('tb_private_trialcall', 'INSERT INTO tb_private_trialcall (planId, phoneNumber, planName, startTime, endTime, '
        'usedMinutesOut) VALUES (?, ?, ?, ?, ?, ?)', ('7', '+1555010', 'Plan', 1_767_348_000, 1_767_434_400, 4))
    put('tb_private_history', 'INSERT INTO tb_private_history (userId, myPhone, friendPhone, call_time, call_type, '
        'call_length) VALUES (?, ?, ?, ?, ?, ?)', ('1', 'bXk=\n', 'b3Ro\n', 1_767_348_000_000, 3, 82_000))
    put('chatgroup', 'INSERT INTO chatgroup (groupType, groupId, groupOwnerId, lastLockLevel) VALUES (?, ?, ?, ?)',
        (10, '+1555020', '+1555010', 3))
    lock = 'lockBeginTime' in {r[1] for r in db.execute('PRAGMA table_info(chatgroupmessage)')}
    put('chatgroupmessage', 'INSERT INTO chatgroupmessage (_id, chatGroupId, jucoreMsgId, message, messgeType, '
        'kexinId, isSelf, chatterName, time, messageHigh, fileProgress' + (', lockBeginTime' if lock else '')
        + ') VALUES (?, 1, ?, ?, 100, ?, ?, ?, ?, ?, ?' + (', ?' if lock else '') + ')',
        *[(i, 500 + i, f'Q{i}' + 'x' * 60 + '\n', '+1555020', i % 2, '+1555020' if i % 2 == 0 else None,
           f'2026-01-02 10:0{i}:00', -7 if i == 2 else 0, -7 if i == 2 else None)
          + (('1.7673492E9' if i == 1 else None,) if lock else ())
          for i in range(1, messages + 1)])
    put('album', 'INSERT INTO album (_id, albumName, albumType) VALUES (?, ?, ?)', (1, 'QWxidW0=\n', 1))
    put('albumdata', 'INSERT INTO albumdata (aId, imageUrl, albumType, videoFlag) VALUES (?, ?, ?, ?)',
        (1, 'images/hidden/1.dat', 1, 0))
    put('secretary', 'INSERT INTO secretary (content, time, sender, level, state, type, pre5) VALUES '
        '(?, ?, ?, ?, ?, ?, ?)', ('U2VjcmV0\n', '2026-01-02 12:00:00', 0, 3, 1, 111, '+1555010'))
    for i in deleted:
        db.execute('DELETE FROM chatgroupmessage WHERE _id = ?', (i,))
    db.commit()
    db.close()


def prefs(folder, text=None):
    folder.mkdir(parents=True, exist_ok=True)
    (folder / 'kexin.xml').write_text(text if text is not None else (
        "<?xml version='1.0' encoding='utf-8' standalone='yes' ?>\n<map>\n"
        '    <string name="securitysettings_photo_intruder">true</string>\n'
        '    <boolean name="Have_Show_Commentdialog" value="false" />\n'
        f'    <long name="SecretaryLastLoginTime" value="{1_767_348_000_000}" />\n'
        '    <string name="RegistTime">2026-01-02</string>\n'
        '    <int name="LoginSuccessFrequency" value="5" />\n</map>\n'), encoding='utf-8')


def events(folder):
    folder.mkdir(parents=True, exist_ok=True)
    db = sqlite3.connect(folder / 'dt_event.db')
    db.execute(EVENTS)
    db.executemany('INSERT INTO dt_event_list (data, appVersion, sessionid) VALUES (?, ?, ?)',
                   [(json.dumps({'category': 'call', 'event': 'call_end', 'index': 1, 'time': 1_767_348_000_000,
                                 'value': 0}), '2.8', 's1'), ('not json', '2.8', 's1')])
    db.commit()
    db.close()


class Seeker:
    def __init__(self, root):
        self.root = root

    def search(self, pattern):
        return [str(p) for p in self.root.rglob('*') if p.is_file()
                and pathlib.PurePath(str(p).replace('\\', '/')).match(pattern)]


class Context:
    def __init__(self, root):
        self.root = root
        self.found = sorted(str(p) for p in root.rglob('*') if p.suffix in ('.db', '.xml'))

    def get_files_found(self):
        return self.found

    def get_seeker(self):
        return Seeker(self.root)

    @staticmethod
    def get_relative_path(path):
        return path


def run(root, key):
    headers, rows, _ = getattr(cm, key).__wrapped__(Context(root))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    return [dict(zip(names, r)) for r in rows]


class TestCoverMe(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)
        self.dbs = self.root / f'data/data/{PKG}/databases'

    def test_rows(self):
        kexin(self.dbs)
        events(self.dbs)
        logins = run(self.root, 'coverme_success_logins')
        self.assertEqual([(r['Login Time (local, as stored)'], r['Location (as stored)'], r['Messages Sent'])
                          for r in logins],
                         [('2026-01-02 10:00:00', '', 0), ('2026-01-02 11:00:00', '(-1.5,2.5)', 3)])
        failed = run(self.root, 'coverme_failed_logins')[0]
        self.assertEqual((failed['Password Attempted (as stored)'], failed['Intruder Photo (as stored)']),
                         ('9999', 'images/face/x.jpg'))
        vault = run(self.root, 'coverme_vault_passwords')[0]
        self.assertEqual((vault['Password Hash (as stored)'], vault['AES Key Length'], vault['Voice Password'],
                          vault['Label (as stored)']), ('ab' * 20, 64, 'no', 'main'))
        account = run(self.root, 'coverme_account')[0]
        self.assertEqual((account['User ID'], account['CoverMe ID'], json.loads(account['Other Profile Fields'])),
                         (12_345, 678, {'gender': 0, 'city': 'Springfield', 'friendVersionCode': 7}))
        self.assertEqual(account['Country ID (as stored)'], 44)
        settings = run(self.root, 'coverme_settings')
        self.assertEqual([(r['Key'], r['Written'].year) for r in settings], [('BindedEmail', 2026)])
        number = run(self.root, 'coverme_private_numbers')[0]
        gained = number['Gain Time (as stored)']
        self.assertEqual((number['Number'], (number['Expires'] - gained).total_seconds()),
                         ('+1555010', 86_400))
        plan = run(self.root, 'coverme_calling_plans')[0]
        self.assertEqual(((plan['End'] - plan['Start']).total_seconds(), plan['Minutes Out']), (86_400, 4))
        call = run(self.root, 'coverme_private_calls')[0]
        self.assertEqual((call['Call Time'].year, call['Call Type (as stored)'], call['Length (ms, as stored)'],
                          (call['Call End (computed)'] - call['Call Time']).total_seconds()), (2026, 3, 82_000, 82))
        chat = run(self.root, 'coverme_chats')[0]
        self.assertEqual((chat['Messages'], chat['First Message (as stored)'], chat['Chat ID']),
                         (2, '2026-01-02 10:01:00', '+1555020'))
        messages = run(self.root, 'coverme_messages')
        self.assertEqual([(m['Direction'], m['Chat ID']) for m in messages],
                         [('Outgoing', '+1555020'), ('Incoming', '+1555020')])
        self.assertEqual(messages[0]['Lock Begin'].timestamp(), 1_767_349_200)
        self.assertEqual([(m['Message High (as stored)'], m['File Progress (as stored)']) for m in messages],
                         [(0, ''), (-7, -7)])
        album = run(self.root, 'coverme_hidden_album')[0]
        self.assertEqual((album['Path (as stored)'], album['Album Name (ciphertext)']),
                         ('images/hidden/1.dat', 'QWxidW0=\n'))
        secretary = run(self.root, 'coverme_secretary')[0]
        self.assertEqual((secretary['Type (as stored)'], secretary['Number (as stored)']), (111, '+1555010'))
        app = run(self.root, 'coverme_app_events')
        self.assertEqual([(r['Event'], r['Data (as stored, when not JSON)']) for r in app],
                         [('call_end', ''), ('', 'not json')])
        self.assertEqual(app[0]['Time'].timestamp(), 1_767_348_000)

    def test_protection_prefs(self):
        prefs(self.root / f'data/data/{PKG}/shared_prefs')
        found = run(self.root, 'coverme_protection_prefs')
        self.assertEqual([(r['Key'], r['Value (as stored)'], r['Kind']) for r in found],
                         [('securitysettings_photo_intruder', 'true', 'string'),
                          ('SecretaryLastLoginTime', str(1_767_348_000_000), 'long'),
                          ('RegistTime', '2026-01-02', 'string'), ('LoginSuccessFrequency', '5', 'int')])
        self.assertEqual(found[1]['Time (when Unix ms)'].timestamp(), 1_767_348_000)
        self.assertEqual([r['Time (when Unix ms)'] for r in found if r['Key'] != 'SecretaryLastLoginTime'],
                         ['', '', ''])

    def test_broken_prefs_give_no_rows(self):
        prefs(self.root / f'data/data/{PKG}/shared_prefs', text='<map><string name="x">')
        self.assertEqual(run(self.root, 'coverme_protection_prefs'), [])

    def test_public_columns_first(self):
        # the extension keeps the public module's columns, in its order and with its values, then the LEXIS ones
        from scripts.artifacts import coverMe  # pylint: disable=import-outside-toplevel
        kexin(self.dbs)
        events(self.dbs)
        for key in coverMe.__artifacts_v2__:
            pub_headers, pub_rows, _ = getattr(coverMe, key).__wrapped__(Context(self.root))
            headers, rows, _ = getattr(cm, key).__wrapped__(Context(self.root))
            width = len(pub_headers)
            self.assertTrue(pub_rows, key)
            self.assertEqual(tuple(headers[:width]), tuple(pub_headers), key)
            lexis = [tuple(r[:width]) for r in rows]
            if key == 'coverme_app_events':  # LEXIS reports every event, upstream the call and chat ones
                self.assertEqual([r for r in lexis if r in pub_rows], [tuple(r) for r in pub_rows], key)
            else:
                self.assertEqual(lexis, [tuple(r) for r in pub_rows], key)
            self.assertIn('Source File', headers[width:], key)

    def test_wrapper_finds_the_entry_and_file(self):
        for key in cm.__artifacts_v2__:
            func = getattr(cm, key).__wrapped__
            self.assertEqual(func.__globals__['__artifacts_v2__'][key]['category'], 'Messaging')
            self.assertEqual(inspect.getfile(func), cm.__file__)

    def test_one_store_per_android_user(self):
        kexin(self.dbs, messages=4)
        shutil.copytree(self.root / f'data/data/{PKG}', self.root / f'data/user/0/{PKG}')
        kexin(self.root / f'data/user/10/{PKG}/databases', messages=1)
        self.assertEqual(len(run(self.root, 'coverme_messages')), 4 + 1)

    def test_deleted_message_carved(self):
        kexin(self.dbs, messages=3, deleted=[2])
        carved = [r for r in run(self.root, 'coverme_messages') if r['Record Status'] == 'Deleted']
        self.assertEqual([r['Text (ciphertext)'] for r in carved], ['Q2' + 'x' * 60 + '\n'])

    def test_older_schema(self):
        old = tuple(s.replace(',lockBeginTime text', '') for s in SCHEMA if 'chatgroup (' not in s
                    and 'successloginlogs' not in s)
        kexin(self.dbs, schema=old)
        messages = run(self.root, 'coverme_messages')
        # no chatgroup: the chat's ids are empty, the message's own chatGroupId is Local Chat ID
        self.assertEqual([(m['Chat ID'], m['Local Chat ID'], m['Lock Begin']) for m in messages],
                         [('', 1, ''), ('', 1, '')])
        self.assertEqual(run(self.root, 'coverme_success_logins'), [])
        self.assertEqual(run(self.root, 'coverme_chats'), [])


if __name__ == '__main__':
    unittest.main()
