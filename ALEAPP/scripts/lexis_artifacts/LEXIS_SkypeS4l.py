# LEXIS module (c) gk-forensics: free use as provided; its code may not be reused in other software - see LICENSE
"""LEXIS: Skype for Android 8 and later, com.skype.raider: the s4l-<account>.db store, whose tables each hold a key and
a JSON document (messages, call log, conversations, address book, profiles, the signed-in account). The standard skype
module reads the older live:<account>.db layout and matches no s4l file. Deleted records are carved (lexis_tables)."""
import html
import json
import re
import sqlite3
import urllib.parse

_PATHS = ('*/com.skype.raider/databases/s4l-*.db*',)
_STORE = ('s4l-<account>.db keeps each record as a key (nsp_pk) and a JSON document (nsp_data); the tables are read '
          'under every version suffix the store has (messagesv12, conversationsv14, profilecachev8 on the tested '
          'image). The account is in the name of the file (Source File). ')
_TESTED = ' Real data (tier 1): the public Android 12 image, Skype 8.'


def _entry(name, description, notes, icon, **more):
    return {'name': name, 'description': description, 'author': '@G33KF, Claude', 'creation_date': '2026-11-14',
            'last_update_date': '2026-11-14', 'requirements': 'none', 'category': 'Skype',
            'notes': _STORE + notes + _TESTED, 'paths': _PATHS, 'output_types': 'standard', 'artifact_icon': icon,
            **more}


__artifacts_v2__ = {
    'skype_s4l_messages': _entry(
        'Skype - Messages (s4l)',
        'Messages, call events and shared locations of the Skype s4l store, with both stored times',
        'Compose Time is composeTime and Created Time is createdTime, both Unix milliseconds: on the tested image '
        'composeTime equals the composetime and originalarrivaltime of the server copy kept in the record on 61 of 61 '
        'messages, and createdTime equals its id on 61 of 61; the two differ by less than 2 seconds on all 61 (at '
        'most 1.358). Direction is _isMyMessage as stored (1 '
        'Outgoing, 0 Incoming): 1 on every message whose creator is the account of the file, 0 on the others (32 and '
        '29). Text is the content without its markup, empty for the Event/ types; Content (as stored) keeps the '
        'markup. Latitude and Longitude are the location attributes divided by one million (the map link of the same '
        'record carries the same degrees); Address is its address attribute. Call Event and Call Seconds come from '
        'the partlist of an Event/Call (type, longest duration of a part). Ephemeral messages, reactions and edits '
        'are not decoded: none was in the tested data.',
        'message-square',
        sample_data={'public_android_12': 'Android 12 | 61 rows'},
        data_views={'conversation': {'conversationDiscriminatorColumn': 'Conversation', 'textColumn': 'Text',
                                     'directionColumn': 'Direction', 'directionSentValue': 'Outgoing',
                                     'timeColumn': 'Compose Time', 'senderColumn': 'From'}}),
    'skype_s4l_calls': _entry(
        'Skype - Call Log (s4l)',
        'Calls of the Skype s4l call log: start, connect and end times, direction, state and the two parties',
        'Times are the startTime, connectTime and endTime texts (UTC, Z suffix), fractions cut to microseconds. '
        'Direction, State and Type are stored words (incoming or outgoing; accepted; twoParty in the tested data). '
        'Connected Seconds is computed, endTime minus connectTime. Names are percent-decoded. A call also leaves an '
        'Event/Call message (Skype - Messages); group call participants are not decoded: none was in the tested '
        'data.',
        'phone-call', sample_data={'public_android_12': 'Android 12 | 2 rows'}),
    'skype_s4l_conversations': _entry(
        'Skype - Conversations (s4l)',
        'Conversations of the Skype s4l store with their status, counters and last message',
        'Conversation Time is conv._timestamp (Unix milliseconds), equal to the createdTime of the last message on 5 '
        'of 5 conversations of the tested image. Status and Blocked are stored words (Accepted, '
        'AcceptPendingRecipient; False). Unread and Sent By Account are counters the app keeps (unreadCount, '
        'numMessagesSentByUser), not counts made here. Group topics and members are not decoded: no group '
        'conversation was in the tested data.',
        'users', sample_data={'public_android_12': 'Android 12 | 5 rows'}),
    'skype_s4l_contacts': _entry(
        'Skype - Address Book Contacts (s4l)',
        'Entries of the phone address book as the Skype s4l store keeps them, with the Skype identity matched to each',
        'One row per localAddressBookContacts record: the name parts, the phones with their stored type number, the '
        'e-mail addresses and shortCircuitMriMatch, the Skype identity the app matched to the entry (empty when '
        'none). The entry is a copy of a phone contact, not proof of any contact through Skype. The hashes of phones '
        'and e-mails are not reported.',
        'user', sample_data={'public_android_12': 'Android 12 | 3 rows'}),
    'skype_s4l_profiles': _entry(
        'Skype - Profiles (s4l)',
        'Profiles cached in the Skype s4l store: identity, names and when each was fetched',
        'One row per profilecache record. Fetched is fetchedDate (Unix milliseconds). Other Fields is the rest of '
        'the document as JSON, without the colours of the avatar: on the tested image only gender (0 on 7 of 7). A '
        'cached profile is one the app loaded, the account itself included; it is not a contact list.',
        'user-check', sample_data={'public_android_12': 'Android 12 | 7 rows'}),
    'skype_s4l_account': _entry(
        'Skype - Account (s4l)',
        'The signed-in account of the Skype s4l store: Microsoft account identifiers and sign-in id',
        'The priv_myuserstore record of internaldata: msaCid, msaCidHex (the cid of the Skype identity '
        'live:.cid.<hex>, compared without case), msaId and msaIdFromSignIn (the sign-in id: a phone number on the '
        'tested image) and anid. The other internaldata keys (52 on the tested image) are app state and are not '
        'reported.',
        'key', sample_data={'public_android_12': 'Android 12 | 1 row'}),
}

from scripts.lexis_artifacts.lexis_common import HERE, load  # pylint: disable=wrong-import-position

tables = load(HERE / 'lexis_tables.py', 'lexis_tables_helper_skype_s4l')
_utc, _blank, _json, _iso = tables.utc, tables.blank, tables.json_of, tables.iso_utc

_TAG = re.compile(r'<[^>]+>')
_ATTR = re.compile(r'([\w:]+)="([^"]*)"')
_DURATION = re.compile(r'<duration>(\d+(?:\.\d+)?)</duration>')


def _from(prefix, where=''):
    """The SQL reading nsp_pk and nsp_data of every table named prefix or prefix + v<number>."""
    def query(db):
        names = [r[0] for r in db.execute("SELECT name FROM sqlite_master WHERE type = 'table'")
                 if re.fullmatch(prefix + r'(v\d+)?', r[0])]
        if not names:
            raise sqlite3.OperationalError(f'no {prefix} table')
        return ' UNION ALL '.join(f'SELECT nsp_pk, nsp_data FROM "{n}"{where}' for n in sorted(names))
    return query


def _attrs(content, tag):
    """The attributes of the first <tag ...> of content, unescaped."""
    found = re.search(rf'<{tag}\b([^>]*)>', content)
    return {k: html.unescape(v) for k, v in _ATTR.findall(found.group(1))} if found else {}


def _degrees(value):
    try:
        return int(value) / 1e6
    except (TypeError, ValueError):
        return ''


def _text(content):
    return html.unescape(_TAG.sub('', str(content or '')))


def _message(_context, row):
    key, doc = row[0], _json(row[1])
    content, kind, mine = str(doc.get('content') or ''), str(doc.get('messagetype') or ''), doc.get('_isMyMessage')
    place, seconds = _attrs(content, 'location'), [float(s) for s in _DURATION.findall(content)]
    server = doc.get('_serverMessages')
    server = server[0] if isinstance(server, list) and server and isinstance(server[0], dict) else {}
    return (_utc(doc.get('composeTime')), _utc(doc.get('createdTime')), _blank(doc.get('conversationId')),
            _blank(doc.get('creator')), {1: 'Outgoing', 0: 'Incoming'}.get(mine if isinstance(mine, int) else None, ''),
            kind, '' if kind.startswith('Event/') else _text(content), _degrees(place.get('latitude')),
            _degrees(place.get('longitude')), place.get('address', ''), _attrs(content, 'partlist').get('type', ''),
            max(seconds) if seconds else '', content, _blank(server.get('id')), _blank(doc.get('cuid')), key)


def _party(doc, side):
    who = doc.get(side + 'Participant')
    return _blank(doc.get(side)), urllib.parse.unquote(str((who if isinstance(who, dict) else {}).get('displayName') or ''))


def _call(_context, row):
    doc = _json(row[1])
    start, connect, end = (_iso(doc.get(k)) for k in ('startTime', 'connectTime', 'endTime'))
    return (start, connect, end, round((end - connect).total_seconds(), 3) if end and connect else '',
            _blank(doc.get('callDirection')), _blank(doc.get('callState')), _blank(doc.get('callType')),
            *_party(doc, 'originator'), *_party(doc, 'target'), _blank(doc.get('callId')),
            _blank(doc.get('messageCuid')))


def _part(doc, *keys):
    for key in keys:
        doc = doc.get(key) if isinstance(doc, dict) else None
    return doc


def _conversation(_context, row):
    doc = _json(row[1])
    last = _part(doc, 'conv', 'lastMessage') or {}
    return (_utc(_part(doc, 'conv', '_timestamp')), _blank(_part(doc, 'conv', 'id')),
            _blank(_part(doc, 'conv', '_convProps', 'conversationstatus')),
            _blank(_part(doc, 'conv', '_convProps', 'conversationblocked')),
            _iso(_part(doc, 'conv', '_convProps', 'lastimreceivedtime')), _blank(_part(doc, 'counts', 'unreadCount')),
            _blank(_part(doc, 'counts', 'numMessagesSentByUser')), _blank(_part(last, 'messagetype')),
            _text(_part(last, 'content')), _blank(_part(doc, 'conv', '_convProps', 'onetoonethreadid')))


def _contact(_context, row):
    doc = _json(row[1])
    phones = [f"{p.get('number', '')} (type {p.get('type', '')})" for p in doc.get('phones') or [] if isinstance(p, dict)]
    return (' '.join(str(doc[k]) for k in ('firstName', 'middleName', 'lastName') if doc.get(k)), '; '.join(phones),
            '; '.join(map(str, doc.get('emails') or [])), _blank(doc.get('shortCircuitMriMatch')),
            _blank(doc.get('recordId')), _blank(doc.get('id')))


_PROFILE = ('mri', 'fetchedDate', 'fullName', 'displayNameOverride', 'color')


def _profile(_context, row):
    doc = _json(row[1])
    other = {k: v for k, v in doc.items() if k not in _PROFILE}
    return (_utc(doc.get('fetchedDate')), _blank(doc.get('mri')), _blank(doc.get('fullName')),
            _blank(doc.get('displayNameOverride')), json.dumps(other, ensure_ascii=False) if other else '')


def _account(_context, row):
    value = _part(_json(row[1]), 'value') or {}
    return tuple(_blank(_part(value, k)) for k in ('msaId', 'msaIdFromSignIn', 'msaCid', 'msaCidHex', 'anid'))


for _key, _table, _headers, _convert in (
        ('skype_s4l_messages', _from('messages'),
         (('Compose Time', 'datetime'), ('Created Time', 'datetime'), 'Conversation', 'From', 'Direction', 'Type',
          'Text', 'Latitude', 'Longitude', 'Address', 'Call Event', 'Call Seconds', 'Content (as stored)',
          'Server Message ID', 'Client Message ID', 'Record Key'), _message),
        ('skype_s4l_calls', _from('calllogs'),
         (('Start Time', 'datetime'), ('Connect Time', 'datetime'), ('End Time', 'datetime'),
          'Connected Seconds (computed)', 'Direction', 'State', 'Type', 'Originator', 'Originator Name', 'Target',
          'Target Name', 'Call ID', 'Message CUID (as stored)'), _call),
        ('skype_s4l_conversations', _from('conversations'),
         (('Conversation Time', 'datetime'), 'Conversation', 'Status', 'Blocked', ('Last IM Received', 'datetime'),
          'Unread', 'Sent By Account', 'Last Message Type', 'Last Message Text', 'One To One Thread ID'),
         _conversation),
        ('skype_s4l_contacts', _from('localAddressBookContacts'),
         ('Name', 'Phones', 'E-mail Addresses', 'Matched Skype Identity', 'Address Book Record ID', 'Entry ID'),
         _contact),
        ('skype_s4l_profiles', _from('profilecache'),
         (('Fetched', 'datetime'), 'Identity', 'Full Name', 'Display Name Override', 'Other Fields'), _profile),
        ('skype_s4l_account', _from('internaldata', " WHERE nsp_pk = 'Cpriv_myuserstore'"),
         ('Sign-in ID (msaId)', 'Sign-in ID From Sign-in', 'MSA CID', 'MSA CID Hex', 'ANID'), _account)):
    tables.table_artifact(globals(), _key, 's4l-*.db', _headers, _table, _convert, 'Skype s4l')
_REV = '9ffd98285eddfd02f74d'
