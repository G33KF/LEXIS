"""LEXIS: coverMe, and the CoverMe vault, settings and secretary.

The eight public CoverMe artifacts (Account, Private Numbers, Calling Plans, Private Number Calls, Chats, Messages, Hidden
Album, Call and Chat Events) are the public scripts/artifacts/coverMe.py with lexis_artifacts/patches/coverMe.diff
applied at run time (lexis_common.extend): the upstream columns first with their values, then the LEXIS readings
(ciphertext as stored, the other profile fields, lock and file fields, the album name), then Source File; the events
are all reported, not only the call and messaging labels. Here each also gets the deleted records of its database
carved (lexis_carving.with_carving) and Messages its conversation view. When the patch no longer applies, the public
module runs under its own name. The vault logins, failed logins, vault passwords, account and protection settings,
protection preferences (shared_prefs/kexin.xml) and secretary notices, which the public module does not read, are
LEXIS's own keys."""
import re
import sqlite3
import xml.etree.ElementTree as ET

from scripts.ilapfuncs import artifact_processor, logfunc
from scripts.lexis_artifacts.lexis_common import HERE, extend, load

__artifacts_v2__ = {}
base = extend(globals(), 'coverMe')
tables = load(HERE / 'lexis_tables.py', 'lexis_tables_helper_coverme')
_utc, _blank = tables.utc, tables.blank

_KEXIN = ('*/ws.coverme.im/databases/kexin.db*',)
_STORE = ('kexin.db of ws.coverme.im. The app keeps message texts, names and the numbers of its call history '
          'encrypted: they are reported as stored and not decrypted. On the tested image every message, subMessage, '
          'fullName, albumName, myPhone and friendPhone value is Base64 in the URL-safe alphabet (\'-\' and \'_\', '
          'never \'+\' or \'/\'), ends in a line break and decodes to a whole number of 16-byte blocks (15, 15, 1, '
          '2, 2 and 2 values), the shape of a block cipher; the secretary contents (4 of 4) are wrapped over several '
          'lines and decode to 16n+1 bytes, a different form. ')
_LOCAL = ('Times written as YYYY-MM-DD HH:MM:SS carry no zone and are kept as stored: on the tested image the time of '
          'each of the 7 chat messages that also carry a Unix time (lockBeginTime) is 5 hours behind it, so these '
          'texts read as local device time (UTC-5 there). ')
_TESTED = ' Real data (tier 1): the public Android 12 image (Pixel 3), CoverMe 2.8.49.'
_EXCLUDED = (
    'Not reported (row counts on the tested image): of the 55 tables of kexin.db, 34 were empty: FriendControlMsg, '
    'ReSendMsgCache, aesKeyChain, appLock, autoaddfriend, calllog, chatgroupmember, chatnormalsms, circle, '
    'circlemember, friend, friendDetail, groupmember, grouprecommend, hiddencontacts, hiddencontactsdetail, '
    'invitefriend, kgroup, matchedfriend, note, photo, pm_whiteblacklist, privatedoc, privatedoctransferlog, '
    'purchase, rss, saverequest, smsmessage, tb_password_child, tb_password_details, tb_password_manager, '
    'tb_private_tradeno, tb_private_whitelist, transferTask. Non-empty but not reported: localAesKey (2) and '
    'rsaKeychain (2), key material (see CoverMe - Vault Passwords); virtualNumberManagerInChat (2), one record per '
    'number, the private number on one and the chat partner\'s number (the Chat ID of CoverMe - Chats) with the '
    'private number in data2 on the other, so it repeats the Chat ID and Owner ID pairing, plus server gateway '
    'ids (one value per gateway column); tb_private_infonotification (10), the notice kinds shown for the private '
    'number with a result code; lockscreen (3) and chatpersonalset (1), wallpaper and chat background paths and a '
    'font size (interface); album (2), read through CoverMe - Hidden Album; the 60 other setting records; '
    'android_metadata and sqlite_sequence. Other stores: BTL_2015.db (BackupTaskList 0 rows), '
    'com.google.android.datatransport.events (0 events), google_analytics_v4.db (hits2 0, properties 1, the '
    'analytics client) and google_app_measurement_local.db (messages 0); the other shared_prefs (Google, Firebase, '
    'Adjust and AppsFlyer analytics, DT_Event) and files (Crashlytics, Adjust, analytics client id); app_config '
    '(ping server lists and core configuration), backup/config.back, data/country_code_*.db (a country code '
    'catalogue) and the map caches. Android/data/ws.coverme.im/files/coverme/log/*.log (3 files) are the app\'s '
    'own logs and are not read here. The 3 snapshots of kexin.db in files/coverme/backup/s/*.s hold no message, '
    'login or call record that the live database lacks; they differ in an earlier myProfile record (another '
    'fullName ciphertext, gender, versionCode and friendVersionCode, in the first), an earlier secretary state and '
    'earlier plan counters (usedMinutesOut, usedTextsIn, usedTextsOut, in the second and third) and 5, 19 and 22 '
    'setting records rewritten since: they are not reported, and an examiner who needs that history opens them as '
    'SQLite databases.')


_LEXIS_NOTES = {
    'coverme_account': ' ' + _STORE + 'Full Name (ciphertext), Mobile and E-mail are fullName, mobile and email as stored; Other '
                       'Profile Fields lists the other non-empty columns among gender, birthday, city, state, company, '
                       'aboutme, headPath, versionCode and friendVersionCode as JSON. User ID equals the userid of the '
                       'events of dt_event.db on the tested image. The e-mail bound to the account is in CoverMe - '
                       'Account and Protection Settings (BindedEmail). ' + _EXCLUDED,
    'coverme_private_numbers': ' Auto SMS Text is autoSMSContent as stored.',
    'coverme_private_calls': ' ' + _STORE + 'My Number and Other Number are myPhone and friendPhone, ciphertext as stored; Owner is '
                             'userId as stored.',
    'coverme_chats': ' Last Lock Level and Last Lock Time are lastLockLevel and lastLockTime, stored numbers.',
    'coverme_messages': ' ' + _STORE + 'Text is message, ciphertext as stored; Sub Message is subMessage when it differs from it. '
                        'Lock Level, Decrypt Failed, Message High, File Progress and Is Self are lockLevel, '
                        'aeskeyDecryptFailed, messageHigh, fileProgress and isSelf as stored; no label is given. An '
                        'older kexin.db without chatgroup still gives its messages, Chat ID and Owner ID empty. '
                        + _LOCAL,
    'coverme_hidden_album': ' ' + _STORE + 'Album Name is album.albumName of the item\'s album, ciphertext as stored.',
    'coverme_app_events': ' Every event of dt_event_list is reported, not only the call and messaging labels: the '
                          'vault, login and other events too. Value is the value field of the JSON data and Session ID '
                          'sessionid as stored; a record whose data is not JSON keeps it in Data (as stored, when not '
                          'JSON), the other columns empty.',
}


def _carved(key):
    """The patched artifact key with the deleted records of its database carved."""
    run = getattr(base, key).__wrapped__
    database = 'dt_event.db' if key == 'coverme_app_events' else 'kexin.db'

    def artifact(context):
        return tables.carving.with_carving(run, context, key, tables.stores(context, database))
    artifact.__name__ = artifact.__qualname__ = key
    return artifact_processor(artifact)


for _key in list(__artifacts_v2__):  # empty when the patch no longer applies
    __artifacts_v2__[_key]['notes'] += (' LEXIS:' + _LEXIS_NOTES.get(_key, '') + ' Source File names the database of '
                                        'each row; deleted records are carved and marked in Record Status '
                                        '(lexis_carving).')
    globals()[_key] = _carved(_key)
if 'coverme_messages' in __artifacts_v2__:
    __artifacts_v2__['coverme_messages']['data_views'] = {
        'conversation': {'conversationDiscriminatorColumn': 'Chat ID', 'textColumn': 'Text (ciphertext)',
                         'directionColumn': 'Direction', 'directionSentValue': 'Outgoing',
                         'timeColumn': 'Time (as stored)', 'senderColumn': 'Chatter Name'}}


def _entry(name, description, notes, icon, rows, paths=_KEXIN, store=_STORE, **more):
    return {'name': name, 'description': description, 'author': '@G33KF, Claude', 'creation_date': '2026-11-14',
            'last_update_date': '2026-12-14', 'requirements': 'none', 'category': 'Messaging',
            'notes': store + notes + _TESTED, 'paths': paths, 'output_types': 'standard', 'artifact_icon': icon,
            'sample_data': {'public_android_12': f'Android 12 | {rows}'}, **more}


__artifacts_v2__.update({
    'coverme_success_logins': _entry(
        'CoverMe - Vault Logins',
        'Successful logins to the CoverMe vault as the app logged them: time, stored location, password kind, counters',
        'One row per successloginlogs record. ' + _LOCAL + 'Location is the stored text, two numbers in brackets '
        '(filled on 1 of 3 rows; which number is the latitude is not established here). Main Password is '
        'isMainPassword as stored (1 on 3 of 3). The counters messageSendNum, phoneCallTime, photoSendNum, '
        'photoReceiveNum, dataSend and dataReceive are kept as stored: 0 on 3 of 3, so what they count is not '
        'established. Authority ID is authorityId as stored (1 on 3 of 3, the id of the one kexinuser record). '
        'userFaceImage was empty on 3 of 3 and is not reported here (it is in Failed Vault Logins). '
        'shared_prefs/kexin.xml (CoverMe - Protection Preferences) holds a LoginSuccessFrequency and a '
        'SecretaryLastLoginTime that falls 19 minutes after the last row here (read as local time UTC-5), so the '
        'table does not hold every entry to the vault.',
        'log-in', '3 rows'),
    'coverme_failed_logins': _entry(
        'CoverMe - Failed Vault Logins',
        'Failed logins to the CoverMe vault as the app logged them: time and the password typed, as stored',
        'One row per failedloginlogs record. ' + _LOCAL + 'Password Attempted is failedPassword as stored: on the '
        'tested image a 4-digit text in clear. Intruder Photo is userFaceImage as stored and Location as in Vault '
        'Logins; both, and authorityId, were empty on the 1 row of the tested image, although '
        'securitysettings_photo_intruder in shared_prefs/kexin.xml was true (CoverMe - Protection Preferences): the '
        'intruder photo was enabled at extraction and the 1 failed attempt still has none. Whether it was enabled '
        'at the time of the attempt is not established.',
        'alert-octagon', '1 row'),
    'coverme_vault_passwords': _entry(
        'CoverMe - Vault Passwords',
        'The passwords of the CoverMe vault as stored (hashes), which one is the main password, and recovery fields',
        'One row per kexinuser record. Password Hash (as stored) is the password column: 40 hexadecimal characters '
        'on the tested image, the length of a SHA-1 digest (the algorithm and any salt are not verified here). Main '
        'Password is isMainPassword and Label data8 as stored ("main" on the 1 row). Security Question and Security '
        'Answer are reported as stored and Voice Password says whether a voicePassword is stored: all three empty on '
        'the tested image. AES Key Length is the length in bytes of the aeskey blob (64 on the 1 row), which is key '
        'material and is not reported; data6, a Base64 text of 64 characters, is not reported either. Where the key '
        'material seems to be (by shape and name only; none of it is reported, used or tried): kexinuser.aeskey and '
        'data6; the setting AesEncryptSecureCookie (a Base64 text); localAesKey, 2 records of a 49-byte keyBytes '
        'blob with two owner ids each; rsaKeychain, 2 records of keyBytes blobs of 176 and 640 bytes. Which of '
        'them, with the password, opens the ciphertext is not established.',
        'lock', '1 row'),
    'coverme_settings': _entry(
        'CoverMe - Account and Protection Settings',
        'Settings of the CoverMe account and of its protection (bound e-mail, password and lock options, wrong logins)'
        ', with the time each was written',
        'The setting records of 15 keys chosen by name: BindedEmail, LoginBindEmailAccount, queryBindedEmail, '
        'passwordAtMd5, hasSuperPassword, is_set_login_password_2_super_password, '
        'new_set_super_password_process_settingtable, StrongPassword, securitysettings_hide_mode, applocksecretary, '
        'wrongLoginTime, SecretaryFirstLoginTime, macaddress, ip2LocCityName, ip2LocCountryIso; the key is reported '
        'as the app names it and its meaning is not established beyond the name. Written is time, Unix milliseconds '
        '(13 digits on all 75 setting records): a key is rewritten under a new record id when its value changes, so '
        'it is the last write. On the tested image passwordAtMd5 holds 32 hexadecimal characters (the length of an '
        'MD5 digest, not verified) and macaddress 16 hexadecimal characters, which is not the form of a MAC '
        'address; ip2Loc* are a city and a country code, their source (the name suggests an IP lookup) is not '
        'established. The other 60 setting records (guide pages, alerts, premium and cloud offers, server '
        'configuration such as coreconfig and the media packages) are the state of the interface or server data '
        'and are not reported; AesEncryptSecureCookie (a Base64 text) is not reported either.',
        'settings', '15 rows'),
    'coverme_protection_prefs': _entry(
        'CoverMe - Protection Preferences',
        'Protection and account preferences of CoverMe (shared_prefs/kexin.xml): intruder photo, auto-lock, '
        'password kind, registration and last vault login',
        'One row per entry of shared_prefs/kexin.xml whose name is one of 18 chosen: '
        'securitysettings_photo_intruder, securitysettings_auto_lock, securitysettings_auto_lock_in_background, '
        'SecretaryAutoLockScreen, loginPasswordType, LoginSuccessFrequency, SecretaryLastLoginTime, RegistTime, '
        'currentUserId, hasDeactivate, deactivateUserId, isFirstLogin, directLogin, VersionName, '
        'AutoUploadPrivateContactsTime, SecretaryLastTime4Decoy, coverme_app_normal_running_time_mark, '
        'SecretaryVoiceMailAfterImcomingCall. Key is the name as the app writes it and Value the value as stored, '
        'Kind the XML type (boolean, int, long, string); the meaning of a key is not established beyond its name. '
        'Time is the value read as Unix milliseconds when it has 13 digits (4 of the 18 on the tested image: '
        'SecretaryLastLoginTime, AutoUploadPrivateContactsTime, SecretaryLastTime4Decoy and '
        'coverme_app_normal_running_time_mark), otherwise empty. On the tested image securitysettings_photo_intruder '
        'was true (see CoverMe - Failed Vault Logins), securitysettings_auto_lock a number, RegistTime a date '
        'without time equal to the day of the first setting write, SecretaryLastLoginTime 19 minutes after the last '
        'successloginlogs record (read as local time UTC-5), and SecretaryVoiceMailAfterImcomingCall an 11-digit '
        'number in clear, whose role is not established. The other 26 entries (premium purchase flags, guides, '
        'analytics and media switches) are the state of the interface and are not reported. A preferences file is '
        'not carved.',
        'shield', '18 rows', paths=('*/ws.coverme.im/shared_prefs/kexin.xml',), store=''),
    'coverme_secretary': _entry(
        'CoverMe - Secretary Notices',
        'Notices of the CoverMe secretary (the app\'s own message channel): time, type, state and the encrypted text',
        'One row per secretary record. Time is the time text, kept as stored (the same format as the chat times, '
        'read as local time). Content is ciphertext as stored. Type, State, Level and Sender are the stored numbers '
        '(4 types on 4 rows; Level 3 and Sender 0 on 4 of 4). Number is pre5 as stored (filled on 1 of 4, the '
        'private number).',
        'bell', '4 rows'),
})

# setting keys that describe the account or its protection (the others are the state of the interface)
_SETTING_KEYS = ('BindedEmail', 'LoginBindEmailAccount', 'queryBindedEmail', 'passwordAtMd5', 'hasSuperPassword',
                 'is_set_login_password_2_super_password', 'new_set_super_password_process_settingtable',
                 'StrongPassword', 'securitysettings_hide_mode', 'applocksecretary', 'wrongLoginTime',
                 'SecretaryFirstLoginTime', 'macaddress', 'ip2LocCityName', 'ip2LocCountryIso')


def _has(db, table):
    return db.execute("SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = ?", (table,)).fetchone()


def _q(table, wanted, order, where=''):
    """SELECT wanted (NULL for a column an older version lacks) FROM table; a missing table raises (logged)."""
    def query(db):
        if not _has(db, table):
            raise sqlite3.OperationalError(f'no {table} table')
        return f'SELECT {tables.columns(db, table, wanted)} FROM "{table}"{where} ORDER BY {order}'
    return query


def _plain(_context, row):
    return tuple(_blank(v) for v in row)


def _first_ms(_context, row):
    return (_utc(row[0]),) + _plain(_context, row[1:])


def _vault(_context, row):
    voice, aeskey = row[6], row[7]
    return _plain(_context, row[:6]) + ('yes' if voice else 'no', len(aeskey) if aeskey else '', _blank(row[8]))


_PREF_KEYS = ('securitysettings_photo_intruder', 'securitysettings_auto_lock',
              'securitysettings_auto_lock_in_background', 'SecretaryAutoLockScreen', 'loginPasswordType',
              'LoginSuccessFrequency', 'SecretaryLastLoginTime', 'RegistTime', 'currentUserId', 'hasDeactivate',
              'deactivateUserId', 'isFirstLogin', 'directLogin', 'VersionName', 'AutoUploadPrivateContactsTime',
              'SecretaryLastTime4Decoy', 'coverme_app_normal_running_time_mark',
              'SecretaryVoiceMailAfterImcomingCall')


@artifact_processor
def coverme_protection_prefs(context):
    rows, sources = [], []
    for path in sorted(tables.stores(context, 'kexin.xml')):
        try:
            root = ET.parse(path).getroot()
        except (ET.ParseError, OSError) as ex:
            logfunc(f'CoverMe: {context.get_relative_path(path)}: {ex}')
            continue
        sources.append(path)
        for entry in root:
            key = entry.get('name') or ''
            if key not in _PREF_KEYS:
                continue
            value = entry.get('value') if entry.get('value') is not None else (entry.text or '')
            rows.append((_utc(value) if re.fullmatch(r'\d{13}', value) else '', key, value, entry.tag,
                         context.get_relative_path(path)))
    return ((('Time (when Unix ms)', 'datetime'), 'Key', 'Value (as stored)', 'Kind', 'Source File'), rows,
            '\n'.join(sources))


_LOCAL_TIME = 'Time (local, as stored)'
for _key, _database, _headers, _query, _convert in (
    ('coverme_success_logins', 'kexin.db',
     ('Login Time (local, as stored)', 'Location (as stored)', 'Main Password (as stored)', 'Messages Sent',
      'Call Time (as stored)', 'Photos Sent', 'Photos Received', 'Data Sent', 'Data Received',
      'Authority ID (as stored)', 'Record ID'),
     _q('successloginlogs', ('loginTime', 'location', 'isMainPassword', 'messageSendNum', 'phoneCallTime',
                             'photoSendNum', 'photoReceiveNum', 'dataSend', 'dataReceive', 'authorityId', 'id'),
        'loginTime, id'), _plain),
    ('coverme_failed_logins', 'kexin.db',
     ('Login Time (local, as stored)', 'Password Attempted (as stored)', 'Intruder Photo (as stored)',
      'Location (as stored)', 'Authority ID (as stored)', 'Record ID'),
     _q('failedloginlogs', ('loginTime', 'failedPassword', 'userFaceImage', 'location', 'authorityId', 'id'),
        'loginTime, id'), _plain),
    ('coverme_vault_passwords', 'kexin.db',
     ('Record ID', 'Parent ID', 'Main Password (as stored)', 'Password Hash (as stored)', 'Label (as stored)',
      'Security Question (as stored)', 'Voice Password', 'AES Key Length', 'Security Answer (as stored)'),
     _q('kexinuser', ('id', 'parentId', 'isMainPassword', 'password', 'data8', 'question', 'voicePassword',
                      'aeskey', 'answer'), 'id'), _vault),
    ('coverme_settings', 'kexin.db',
     (('Written', 'datetime'), 'Key', 'Value (as stored)', 'Record ID'),
     _q('setting', ('time', 'key', 'value', 'id'), 'id',
        ' WHERE key IN (' + ', '.join(f"'{k}'" for k in _SETTING_KEYS) + ')'), _first_ms),
    ('coverme_secretary', 'kexin.db',
     (_LOCAL_TIME, 'Type (as stored)', 'State (as stored)', 'Level (as stored)', 'Sender (as stored)',
      'Number (as stored)', 'Content (ciphertext)', 'Record ID'),
     _q('secretary', ('time', 'type', 'state', 'level', 'sender', 'pre5', 'content', 'id'), 'time, id'), _plain),
):
    tables.table_artifact(globals(), _key, _database, _headers, _query, _convert, 'CoverMe')
