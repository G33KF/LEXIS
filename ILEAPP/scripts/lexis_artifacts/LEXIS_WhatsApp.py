"""LEXIS replacement for the WhatsApp artifacts of whatsApp.py and whatsAppExtended.py: same keys,
names and columns, run once per app group container. The standard functions read the first
ChatStorage.sqlite matched, so WhatsApp Business, whose container holds the same files, was
read only when WhatsApp was absent. Account ID, Account Name and App columns are added."""
import copy
import os
import re
import sqlite3

from scripts.ilapfuncs import artifact_processor, convert_cocoa_core_data_ts_to_utc, convert_unix_ts_to_utc, get_plist_content, get_plist_file_content, logfunc, open_sqlite_db_readonly
from scripts.lexis_artifacts.lexis_common import HERE, load, load_base


wa = load_base('whatsApp', 'lexis_whatsApp_base')
wax = load_base('whatsAppExtended', 'lexis_whatsAppExtended_base')
carving = load(HERE / 'lexis_carving.py', 'lexis_carving_helper_whatsapp_ios')
_CARVED = ('whatsAppMessages',)

_GROUP = re.compile(r'(.*/Containers/Shared/AppGroup/[^/]+)/')
_METADATA = '.com.apple.mobile_container_manager.metadata.plist'
_APPS = {'group.net.whatsapp.WhatsApp.shared': 'WhatsApp',
         'group.net.whatsapp.WhatsAppSMB.shared': 'WhatsApp Business'}
_EXTRA_PATHS = (f'*/mobile/Containers/Shared/AppGroup/*/{_METADATA}',
                '*/mobile/Containers/Shared/AppGroup/*/Library/Preferences/group.net.whatsapp.*.plist')


def _plist(path):
    # the tolerant reader: WhatsApp's preferences can hold a date plistlib rejects, losing every key
    value = get_plist_file_content(path)
    return value if isinstance(value, dict) else {}


def _identify(files):
    """(app, identifier, prefs file, prefs) of a container: the identifier from its metadata, else from the
    name of the WhatsApp preferences it holds; ('', '', '', {}) for a container of another app."""
    identifier = next((_plist(f).get('MCMMetadataIdentifier', '') for f in files
                       if os.path.basename(f) == _METADATA), '')
    if identifier and identifier not in _APPS:
        return '', '', '', {}
    if not identifier:   # no metadata file: the preferences name the app
        identifier = next((i for i in _APPS for f in files if os.path.basename(f) == f'{i}.plist'), '')
    path = next((f for f in files if identifier and os.path.basename(f) == f'{identifier}.plist'), '')
    return _APPS.get(identifier, 'WhatsApp'), identifier, path, _plist(path) if path else {}


def _number(prefs):
    """(Account ID, Number Source) from the container preferences, ('', '') when they hold no number."""
    for key in ('OwnJabberID', 'LastOwnJabberID'):
        if str(prefs.get(key) or '').strip():
            return str(prefs[key]).strip(), key
    raw = str(prefs.get('OwnPhoneNumber') or '').strip()
    phone = re.sub(r'\D', '', raw)
    if phone:
        if raw.startswith(('+', '00')):   # already international: only a + or 00 says so
            return f"{phone[2:] if raw.startswith('00') else phone}@s.whatsapp.net", 'OwnPhoneNumber'
        cc = re.sub(r'\D', '', str(prefs.get('OwnCountryCode') or ''))
        source = 'OwnCountryCode and OwnPhoneNumber'
        if cc and phone.startswith(cc):
            source += ' (the number begins with the country code: read as national, the code prefixed)'
        return f'{cc}{phone}@s.whatsapp.net', source
    return '', ''


def _groups(context, details=False):
    """[(app, account, name, files)] per app group container holding WhatsApp data. The app is named
    from the container's MCMMetadataIdentifier, else from its preferences file; a container whose
    identifier names another app is left out, one with neither is read as WhatsApp's. With details,
    each tuple also carries the Number Source and the reason no number was found."""
    groups = {}
    for file_found in context.get_files_found():
        file_found = str(file_found)
        match = _GROUP.match(file_found.replace('\\', '/'))
        if match:
            groups.setdefault(match.group(1), []).append(file_found)
    out = []
    for _, files in sorted(groups.items()):
        app, identifier, path, prefs = _identify(files)
        if not app:
            continue
        number, source = _number(prefs)
        reason = '' if number else ('app preferences not in the extraction' if not path else
                                    'preferences present, no number in them')
        account = number or identifier or app
        if any(os.path.basename(f) != _METADATA and not f.endswith('.plist') for f in files):
            row = (app, account, str(prefs.get('FullUserName') or '').strip(), files)
            out.append(row + (source, reason) if details else row)
    return out


_APP_COLUMNS = ('Account ID', 'Account Name', 'App')   # after the standard columns of every artifact
# Columns telling a reused row id from an edit: an edit keeps the message's stanza id and chat.
_IDENTITY = {'ZWAMESSAGE': ('ZSTANZAID', 'ZCHATSESSION')}
_CHAT_TABLES = {'ZWACHATSESSION': ('ZCONTACTJID', 'ZPARTNERNAME')}   # {chat table: (key column, subject column)}
_CHAT_CELLS = ('Chat ID',)   # ZWACHATSESSION.ZCONTACTJID of the row
_RESULTS = {}


def _carved(func, context, files, live):
    """lexis_carving.recovered() of one container, kept for the Recovered Chats artifact."""
    result = carving.recovered_safe(lambda fs: func.__wrapped__(carving.Files(context, fs)), files, live, context,
                                    identity=_IDENTITY, chat_tables=tuple(_CHAT_TABLES), name=func.__name__)
    _RESULTS[(func.__name__, tuple(files))] = result
    return result


def _per_container(func, context, recovered=False):
    headers, rows, sources = None, [], []
    for app, account, name, files in _groups(context):
        headers, live, source = func.__wrapped__(carving.Files(context, files))
        sources += str(source or '').split('\n')
        if not recovered:
            rows += [tuple(row) + (account, name, app) for row in live]
            continue
        # Deleted records still in the pages of ChatStorage.sqlite, read with the same query.
        result = _carved(func, context, files, live)
        _, marked = carving.marked(headers, live, result[0], result.edits, tuple(_CHAT_TABLES), _CHAT_CELLS)
        width = len(headers)   # the standard columns, then Account ID, Account Name and App, then RECOVERY
        rows += [row[:width] + (account, name, app) + row[width:] for row in marked]
        sources += result[1]
    if headers is None:
        headers = func.__wrapped__(carving.Files(context, []))[0]
    headers = tuple(headers) + _APP_COLUMNS + (carving.RECOVERY if recovered else ())
    return headers, rows, '\n'.join(dict.fromkeys(s for s in sources if s))


_NOTE = (' LEXIS: this module replaces the artifact with the same key and name and runs it once per app '
         'group container, WhatsApp (group.net.whatsapp.WhatsApp.shared) and WhatsApp Business '
         '(group.net.whatsapp.WhatsAppSMB.shared), named from the container metadata, else from the name of '
         'the WhatsApp preferences it holds. Account ID is OwnJabberID of the container preferences, else '
         'LastOwnJabberID, else OwnCountryCode and OwnPhoneNumber as a JID, else the container identifier '
         '(WhatsApp - Account Identification says why); '
         'Account Name is their FullUserName, the name the account shows to others, empty when absent.')
_CARVE_NOTE = (' Deleted records still in the pages of ChatStorage.sqlite are carved (lexis_carving) and read '
               'with the same query when the active database holds neither their row id nor their UNIQUE key, '
               'with Record Status Deleted, Recovered Via carving and Recovered naming each table the row needs '
               'with its reliability. A carved ZWAMESSAGE record whose row id is live counts as an edit of that '
               'row when ZSTANZAID and ZCHATSESSION are equal, and its older text goes to Edit History; when they '
               'differ the row id was reused and the record is deleted. Chat In Active Database of a carved row is '
               'No when its ZWACHATSESSION record was carved too, Yes when Chat ID names a live chat, empty when '
               'Chat ID is empty; a live message whose chat alone was carved has Record Status Chat deleted. The '
               'recovery columns are empty on live rows, Edit History aside. Verified on synthetic databases only. '
               + carving.KNOWN_LIMIT)

__artifacts_v2__ = {}
for _module in (wa, wax):
    for _key, _info in _module.__artifacts_v2__.items():
        _info = copy.deepcopy(_info)
        _info['paths'] = tuple(dict.fromkeys(tuple(_info['paths']) + _EXTRA_PATHS))
        _info['notes'] = _info.get('notes', '') + _NOTE + (_CARVE_NOTE if _key in _CARVED else '')
        _info['author'] = ', '.join(dict.fromkeys(a.strip() for a in f"{_info['author']}, @G33KF, Claude".split(',') if a.strip()))
        _info['last_update_date'] = '2026-10-26'
        __artifacts_v2__[_key] = _info


def _replacement(func):
    def run(context):
        return _per_container(func, context, func.__name__ in _CARVED)
    run.__name__ = run.__qualname__ = func.__name__   # the name decides the artifact and its LAVA table
    return artifact_processor(run)


for _module in (wa, wax):
    for _key in _module.__artifacts_v2__:
        globals()[_key] = _replacement(getattr(_module, _key))


# -- carved chat records and unattributed records ------------------------------------------

_CARVED_INFO = {'author': '@G33KF, Claude', 'creation_date': '2026-11-03', 'last_update_date': '2026-11-03',
                'requirements': 'none', 'category': wa.__artifacts_v2__['whatsAppMessages']['category'],
                'output_types': 'standard', 'artifact_icon': 'trash-2',
                'paths': __artifacts_v2__['whatsAppMessages']['paths']}
__artifacts_v2__['whatsAppRecoveredChats'] = dict(
    _CARVED_INFO, name='WhatsApp - Recovered Chats',
    description='Deleted chat records carved from ChatStorage.sqlite',
    notes='Records of ZWACHATSESSION carved from ChatStorage.sqlite that it no longer holds (Record Status Deleted '
          'in WhatsApp - Messages), one row per record, with its reliability and where the carver found it. Chat '
          'Key is ZCONTACTJID as stored, Subject ZPARTNERNAME. Messages Recovered With It counts the carved message '
          'rows that need it (blank: not counted). A deleted chat with no recovered message is listed too. Verified '
          'on synthetic databases only. ' + carving.KNOWN_LIMIT)
__artifacts_v2__['whatsAppUnattributedCarvedRecords'] = dict(
    _CARVED_INFO, name='WhatsApp - Unattributed Carved Records',
    description='Records carved from the WhatsApp databases that no single table can claim',
    notes='Records carved from the SQLite databases of the WhatsApp app group containers that no single table can '
          'claim: a freed page whose records fit more than one table (Table Candidates lists them), or a record '
          'with NULL in a NOT NULL column, which was never a row of its table. They are not shown in any chat. '
          'Values As Stored lists the cells as the carver read them. Verified on synthetic databases only.')


@artifact_processor
def whatsAppRecoveredChats(context):
    rows, sources = [], []
    for app, account, name, files in _groups(context):
        if ('whatsAppMessages', tuple(files)) not in _RESULTS:   # not run yet: run order is not guaranteed
            _per_container(wa.whatsAppMessages, carving.Files(context, files), True)
        chats = _RESULTS.get(('whatsAppMessages', tuple(files)), carving.Result([], [])).chats
        rows += [row + (account, name, app) for row in carving.chat_rows(chats, _CHAT_TABLES)]
        sources += [c['path'] for c in chats]
    return carving.CHATS + _APP_COLUMNS, rows, '\n'.join(dict.fromkeys(sources))


# -- the local account, as ALEAPP's WhatsApp - Account Identification ----------------------

@artifact_processor
def whatsAppAccountIdentification(context):
    rows, sources = [], []
    for app, account, name, files, source, reason in _groups(context, details=True):
        rows.append((app, account, source, name, reason))
        sources += [f for f in files if f.endswith('.plist') and os.path.basename(f) != _METADATA]
    return (('App', 'Account ID', 'Number Source', 'Push Name', 'Reason Number Not Found'), rows,
            '\n'.join(dict.fromkeys(sources)))


__artifacts_v2__['whatsAppAccountIdentification'] = dict(
    _CARVED_INFO, name='WhatsApp - Account Identification', artifact_icon='user-check', creation_date='2026-11-24',
    last_update_date='2026-11-24', paths=__artifacts_v2__['whatsAppMessages']['paths'],
    description='The local account of each WhatsApp and WhatsApp Business app group container: the number, where '
                'it was read, the profile name, and why no number was found when none was',
    notes='Number Source, in order: OwnJabberID, LastOwnJabberID, OwnCountryCode and OwnPhoneNumber of the '
          'container preferences (Library/Preferences/<container identifier>.plist); OwnPhoneNumber alone when '
          'it is written with + or 00, else the country code is always prefixed and Number Source says when the '
          'number already began with it. Push Name is their '
          'FullUserName. Reason Number Not Found is one of: app preferences not in the extraction; preferences '
          'present, no number in them. Account ID is then the container identifier. Columns as ALEAPP\'s WhatsApp '
          '- Account Identification. On the public iOS 17 image: OwnJabberID present.')


@artifact_processor
def whatsAppUnattributedCarvedRecords(context):
    rows, sources = [], []
    for app, account, name, files in _groups(context):
        for path in carving.databases(files):
            records = carving.classify(path).unattributed
            relative = context.get_relative_path(path) if hasattr(context, 'get_relative_path') else path
            rows += [row + (account, name, app) for row in carving.unattributed(relative, records)]
            sources += [path] if records else []
    return carving.UNATTRIBUTED + _APP_COLUMNS, rows, '\n'.join(sources)


# -- search index entries whose message ChatStorage no longer holds ------------------------

_INDEX = 'ChatSearchV5f.sqlite'


def _live(store):
    """({ZWAMESSAGE.ZDOCID}, {ZWAMESSAGE.ZTEXT}) of ChatStorage.sqlite."""
    db = open_sqlite_db_readonly(store)
    try:
        found = db.execute('SELECT ZDOCID, ZTEXT FROM ZWAMESSAGE').fetchall()
    finally:
        db.close()
    return {d for d, _ in found if d is not None}, {t for _, t in found if t}


def _index_rows(index):
    db = open_sqlite_db_readonly(index)
    try:
        return db.execute('SELECT d.docid, m.date, d.c0text, d.c1contact, d.c2chat, d.c3documentType '
                          'FROM docs_content d LEFT JOIN metadata m ON m.docID = d.docid ORDER BY m.date, d.docid').fetchall()
    finally:
        db.close()


@artifact_processor
def whatsAppSearchIndexNotInChatStorage(context):
    rows, sources = [], []
    for app, account, name, files in _groups(context):
        store = next((f for f in files if os.path.basename(f) == 'ChatStorage.sqlite'), '')
        index = next((f for f in files if os.path.basename(f) == _INDEX), '')
        if not (store and index):
            continue
        try:
            ids, texts = _live(store)
            found = _index_rows(index)
        except sqlite3.Error as error:
            logfunc(f'WhatsApp search index not read ({type(error).__name__}: {error})')
            continue
        for docid, date, text, contact, chat, kind in found:
            if docid not in ids:
                rows.append((convert_cocoa_core_data_ts_to_utc(date) if date else '', text or '',
                             'Yes' if text in texts else 'No', chat or '', contact or '', kind or '', docid,
                             account, name, app))
                sources.append(index)
    return ((('Metadata Date', 'datetime'), 'Text', 'Same Text In ChatStorage', 'Chat Key', 'Contact Key',
             'Document Type', 'Doc ID') + _APP_COLUMNS, rows, '\n'.join(dict.fromkeys(sources)))


__artifacts_v2__['whatsAppSearchIndexNotInChatStorage'] = dict(
    _CARVED_INFO, name='WhatsApp - Search Index Entries Not In ChatStorage', artifact_icon='search',
    creation_date='2026-12-09', last_update_date='2026-12-09',
    paths=tuple(dict.fromkeys(__artifacts_v2__['whatsAppMessages']['paths']
                              + ('*/mobile/Containers/Shared/AppGroup/*/fts/ChatSearchV5f.sqlite*',))),
    description='Text kept in the WhatsApp search index (fts/ChatSearchV5f.sqlite) for messages that '
                'ChatStorage.sqlite no longer holds',
    notes='The search index of each WhatsApp and WhatsApp Business app group container is an fts4 table, docs, '
          'with a custom tokenizer (wa_tokenizer); its content table docs_content is read directly, with metadata '
          'joined on docID. A row is listed when its docid is the ZDOCID of no ZWAMESSAGE row of the same '
          'container\'s ChatStorage.sqlite, so it may be the text of a deleted message. Same Text In ChatStorage '
          'is Yes when a live message has exactly that ZTEXT. Chat Key (c2chat) and Contact Key (c1contact) are '
          'shown as stored: on a private sample one key was shared by several chats and several senders, so they '
          'are not resolved to a chat or a JID. Metadata Date is metadata.date read as Cocoa time; on a private '
          'sample it rarely equalled ZMESSAGEDATE of the live message with the same docid, so its meaning is '
          'not established. Document Type (c3documentType) is shown as stored, empty on most rows; its meaning '
          'is not established. Seen on a private sample.')


# -- ExtChatDB/ExtChatDatabase.sqlite and Biz/Biz.sqlite -------------------------------------

def _file(files, name):
    return next((f for f in files if os.path.basename(f) == name), '')


def _select(path, sql, what):
    """The rows of sql on path, [] (logged) when the file is absent or the query fails."""
    if not path:
        return []
    db = open_sqlite_db_readonly(path)
    try:
        return db.execute(sql).fetchall()
    except sqlite3.Error as error:
        logfunc(f'WhatsApp {what} not read ({type(error).__name__}: {error})')
        return []
    finally:
        db.close()


_EXT = '*/mobile/Containers/Shared/AppGroup/*/ExtChatDB/ExtChatDatabase.sqlite*'
_EXT_INFO = dict(_CARVED_INFO, creation_date='2026-12-09', last_update_date='2026-12-09',
                 paths=tuple(dict.fromkeys(__artifacts_v2__['whatsAppMessages']['paths'] + (_EXT,))))


@artifact_processor
def whatsAppRecentlySearchedChats(context):
    rows, sources = [], []
    for app, account, name, files in _groups(context):
        ext = _file(files, 'ExtChatDatabase.sqlite')
        found = _select(ext, 'SELECT search_timestamp, recent_chat_row_id FROM recently_searched_chats '
                             'ORDER BY search_timestamp DESC', 'recently searched chats')
        chats = {pk: (jid, partner) for pk, jid, partner in _select(
            _file(files, 'ChatStorage.sqlite') if found else '',
            'SELECT Z_PK, ZCONTACTJID, ZPARTNERNAME FROM ZWACHATSESSION', 'chats')}
        for stamp, chat in found:
            jid, partner = chats.get(chat, ('', ''))
            rows.append((convert_unix_ts_to_utc(stamp), chat, jid or '', partner or '', account, name, app))
            sources.append(ext)
    return ((('Search Time', 'datetime'), 'Chat Row ID', 'Chat (matched by row id)',
             'Chat Name (matched by row id)') + _APP_COLUMNS, rows, '\n'.join(dict.fromkeys(sources)))


__artifacts_v2__['whatsAppRecentlySearchedChats'] = dict(
    _EXT_INFO, name='WhatsApp - Recently Searched Chats', artifact_icon='history',
    description='The chats listed as recently searched in ExtChatDB/ExtChatDatabase.sqlite',
    notes='One row per recently_searched_chats row of each WhatsApp and WhatsApp Business app group container, '
          'newest first. Search Time is search_timestamp read as Unix seconds: read as Cocoa time the values of a '
          'private sample fell decades in the future. Chat Row ID is recent_chat_row_id as stored. Chat and Chat '
          'Name (matched by row id) are ZCONTACTJID and ZPARTNERNAME of the ZWACHATSESSION row of the same '
          'container\'s ChatStorage.sqlite whose Z_PK equals it, empty when none does: a match by value, as no '
          'schema or documentation says what the id refers to; on a private sample every id matched a ZWACHATSESSION '
          'row whose ZCONTACTJID ends in @lid. Upstream iLEAPP reads nothing from ExtChatDatabase.sqlite. Seen on a private sample.')


@artifact_processor
def whatsAppMessageParentLinks(context):
    rows, sources = [], []
    for app, account, name, files in _groups(context):
        ext = _file(files, 'ExtChatDatabase.sqlite')
        found = _select(ext, 'SELECT sort, chat_jid, stanza_id, parent_stanza_id, type FROM message_parent_association '
                             'ORDER BY chat_jid, sort', 'message parent links')
        texts = {}   # {(stanza id, chat JID): ZTEXT}, None when more than one message has that key
        store = _file(files, 'ChatStorage.sqlite') if found else ''
        sql = ('SELECT m.ZSTANZAID, c.ZCONTACTJID, m.ZTEXT, m.ZMESSAGETYPE, m.ZVCARDSTRING FROM ZWAMESSAGE m '
               'JOIN ZWACHATSESSION c ON c.Z_PK = m.ZCHATSESSION WHERE m.ZSTANZAID IS NOT NULL')
        # ZVCARDSTRING is absent from some versions: read as NULL there, as WhatsApp - Messages does
        for stanza, jid, text, kind, vcard in _select(store, wa.null_absent_columns(store, sql) if store else sql,
                                                      'messages'):
            texts[(stanza, jid)] = None if (stanza, jid) in texts else (
                text or f'[{wa._type_label(kind, vcard)}]')  # pylint: disable=protected-access
        for sort, jid, stanza, parent, kind in found:
            rows.append((sort, jid, stanza, texts.get((stanza, jid)) or '', parent, texts.get((parent, jid)) or '',
                         kind, account, name, app))
            sources.append(ext)
    return (('Sort', 'Chat ID', 'Stanza ID', 'Message (matched by stanza id)', 'Parent Stanza ID',
             'Parent Message (matched by stanza id)', 'Type') + _APP_COLUMNS, rows, '\n'.join(dict.fromkeys(sources)))


__artifacts_v2__['whatsAppMessageParentLinks'] = dict(
    _EXT_INFO, name='WhatsApp - Message Parent Links', artifact_icon='link',
    description='Message to parent message links of ExtChatDB/ExtChatDatabase.sqlite (message_parent_association)',
    notes='One row per message_parent_association row of each WhatsApp and WhatsApp Business app group container, '
          'by chat and sort. Sort (sort), Chat ID (chat_jid), Stanza ID (stanza_id), Parent Stanza ID '
          '(parent_stanza_id) and Type (type) are shown as stored; the meaning of Type and Sort is not established '
          '(on a private sample Type held a few distinct integer values and every Chat ID ended in @lid). Message and Parent '
          'Message (matched by stanza id) are ZTEXT of the one ZWAMESSAGE row of the same container\'s '
          'ChatStorage.sqlite with that ZSTANZAID in the chat whose ZCONTACTJID is Chat ID, or its Message Type in '
          'brackets (as WhatsApp - Messages labels it) when it has no text; empty when no single message matches. orphan_message_store, also in this database, is not parsed. '
          'Upstream iLEAPP reads nothing from ExtChatDatabase.sqlite. Seen on a '
          'private sample.')


def _archived(blob):
    """An NSKeyedArchiver blob as plain values; its bytes in hex when it does not decode."""
    value = get_plist_content(bytes(blob)) if blob else ''
    # get_plist_content returns {} when the blob does not decode (an archived empty dictionary too)
    return bytes(blob).hex() if blob and value == {} else value


def _listed(value, sep):
    if isinstance(value, list):
        return sep.join(', '.join(f'{k} {v}' for k, v in sorted(i.items())) if isinstance(i, dict) else str(i)
                        for i in value)
    return value


@artifact_processor
def whatsAppBusinessProfiles(context):
    rows, sources = [], []
    for app, account, name, files in _groups(context):
        biz = _file(files, 'Biz.sqlite')
        found = _select(biz, 'SELECT p.Z_PK, p.ZMEMBERSINCEDATE, p.ZMEMBERSINCETEXT, p.ZJID, v.ZNAME, '
                             'v.ZVERIFICATIONLEVEL, v.ZPHONENUMBERJID, p.ZADDRESS, p.ZLATITUDE, p.ZLONGITUDE, '
                             'p.ZEMAIL, p.ZWEBSITES, p.ZBUSINESSDESCRIPTION, p.ZTIMEZONE, p.ZHOURSCONFIGS '
                             'FROM ZWABIZPROFILEDATA p LEFT JOIN ZWABIZVERIFIEDNAMEDATA v ON v.ZJID = p.ZJID '
                             'ORDER BY p.ZMEMBERSINCEDATE', 'business profiles')
        categories, areas = {}, {}
        for profile, category in _select(biz if found else '', 'SELECT ZPROFILE, ZNAME FROM ZWABIZCATEGORYDATA '
                                                               'ORDER BY Z_PK', 'business categories'):
            categories.setdefault(profile, []).append(category or '')
        for profile, lat, lon, radius, about_area in _select(biz if found else '', 'SELECT ZPROFILE, ZLATITUDE, ZLONGITUDE, '
                                                 'ZAREARADIUSMETERS, ZAREADESCRIPTION FROM ZWABIZSERVICEAREADATA ORDER BY Z_PK',
                                                 'business service areas'):
            areas.setdefault(profile, []).append((f'{about_area}: ' if about_area else '') + f'{lat}, {lon} ({radius} m)')
        for pk, since, text, jid, verified, level, phone, address, lat, lon, email, sites, about, zone, hours in found:
            rows.append((convert_cocoa_core_data_ts_to_utc(since) if since else '', text or '', jid or '',
                         verified or '', level, phone or '', address or '', lat, lon, email or '',
                         _listed(_archived(sites), ', '), about or '', zone or '', ', '.join(categories.get(pk, [])),
                         '; '.join(areas.get(pk, [])), _listed(_archived(hours), '; '), account, name, app))
            sources.append(biz)
    return ((('Member Since', 'datetime'), 'Member Since Text', 'JID', 'Verified Name', 'Verification Level',
             'Phone Number JID', 'Address', ('Latitude', 'latitude'), ('Longitude', 'longitude'), 'Email', 'Websites',
             'Description', 'Time Zone', 'Categories', 'Service Areas', 'Hours') + _APP_COLUMNS, rows,
            '\n'.join(dict.fromkeys(sources)))


__artifacts_v2__['whatsAppBusinessProfiles'] = dict(
    _CARVED_INFO, name='WhatsApp - Business Profiles', artifact_icon='map-pin', output_types='all',
    creation_date='2026-12-09', last_update_date='2026-12-09',
    paths=tuple(dict.fromkeys(__artifacts_v2__['whatsAppMessages']['paths']
                              + ('*/mobile/Containers/Shared/AppGroup/*/Biz/Biz.sqlite*',))),
    description='The business profiles WhatsApp keeps in Biz/Biz.sqlite for business accounts',
    notes='One row per ZWABIZPROFILEDATA row of Biz/Biz.sqlite in each WhatsApp and WhatsApp Business app group '
          'container, each read on its own (App says which). Member Since is ZMEMBERSINCEDATE read as Cocoa time, '
          'Member Since Text ZMEMBERSINCETEXT as stored. Verified Name, Verification Level (as stored) and Phone '
          'Number JID come from the ZWABIZVERIFIEDNAMEDATA row with the same ZJID. Latitude and Longitude are the '
          'profile row\'s ZLATITUDE and ZLONGITUDE as stored; their meaning beyond the column names is not '
          'established. Websites (ZWEBSITES) and Hours (ZHOURSCONFIGS) are NSKeyedArchiver blobs, shown decoded '
          'with their keys as stored, in hex when they do not decode (day, mode, openTime, closeTime: their units are not established). Categories lists ZNAME of '
          'ZWABIZCATEGORYDATA, Service Areas ZAREADESCRIPTION, ZLATITUDE, ZLONGITUDE and ZAREARADIUSMETERS (metres, from the column '
          'name) of ZWABIZSERVICEAREADATA, both joined on ZPROFILE. The other ZWABIZ tables (cover photo URLs, bot '
          'and direct connection settings, profile options) are not shown. Upstream iLEAPP reads nothing from '
          'Biz.sqlite. Seen on a private sample.')
