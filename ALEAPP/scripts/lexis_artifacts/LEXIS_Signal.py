"""LEXIS: Signal Android edit history and names as Signal shows them. The public signalAndroid.py with
patches/signalAndroid.diff (lexis_common.extend): Signal - Messages (same key and name) gets Record Status, Edited At
and Edit History (lexis_signal_columns); Messages, Calls, Groups, Contacts and Attachments get, after the public
columns, the people named in Signal's own order (address-book contact name before profile name, "(Contact Name
First)" columns), and Contacts a Profile Name column. The public columns keep upstream's values. Signal - Message Edits
lists every revision of an edited message and Signal - Stories the stories; those two run also when the patch no
longer applies, and the public Signal artifacts then run unchanged."""
from scripts.ilapfuncs import artifact_processor, convert_unix_ts_to_utc, logfunc
from scripts.lexis_artifacts import lexis_signal_columns as cols
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
sig = extend(globals(), 'signalAndroid')
NAME_NOTE = (' LEXIS: the "(Contact Name First)" columns name each person as Signal does (Recipient.kt '
             'getNameFromLocalData): system_joined_name, the address-book contact name, before profile_joined_name, '
             'then the number and the username; the public columns keep the profile name first.')
_NAMES = {'get_signalMessages': cols.NOTE + NAME_NOTE, 'get_signalCalls': NAME_NOTE, 'get_signalGroups': NAME_NOTE,
          'get_signalAttachments': NAME_NOTE,
          'get_signalContacts': NAME_NOTE + ' Profile Name is profile_joined_name as stored.'}
if getattr(sig, 'lexis_applied', False):
    for _key, _note in _NAMES.items():
        _info = __artifacts_v2__[_key]
        _info['author'] = ', '.join(dict.fromkeys(
            a.strip() for a in f"{_info.get('author', '')}, @G33KF, Claude".split(',') if a.strip()))
        _info['notes'] = (_info.get('notes') or '') + _note
        _info['last_update_date'] = '2026-12-14'


def _databases(context):
    """(connection, source path, {recipient _id: display name}) of each decryptable signal.db, opened as the public
    module opens them (one per Android user, the storage views of one database read once)."""
    for connection, source in sig._open_signal_database(context):  # pylint: disable=protected-access
        order = {'name': sig._signal_name} if getattr(sig, 'lexis_applied', False) else {}  # pylint: disable=protected-access
        yield connection, source, sig._recipient_names(  # pylint: disable=protected-access
            connection, cols.columns(connection, 'recipient'), **order)


def _result(context, headers, rows, sources):
    """Each row ends with its database; a Source File column only when the rows come from more than one."""
    if len(set(sources)) > 1:
        return (tuple(headers) + ('Source File',),
                [row[:-1] + (context.get_relative_path(row[-1]),) for row in rows], '\n'.join(sources))
    return tuple(headers), [row[:-1] for row in rows], '\n'.join(sources)


def _direction(kind):
    if kind is None:
        return 'Unknown'
    return sig.MESSAGE_DIRECTIONS.get(kind & sig.MESSAGE_BASE_TYPE_MASK, 'Unknown')


@artifact_processor
def get_signalMessageEdits(context):
    rows, sources = [], []
    for connection, source, names in _databases(context):
        sources.append(source)
        available = cols.columns(connection, 'message')
        if {'original_message_id', 'latest_revision_id'} <= available:
            wanted = ['date_sent', 'original_message_id', 'revision_number', 'latest_revision_id',
                      'from_recipient_id', 'body', 'thread_id', '_id']
            for sent, original, revision, latest, sender, body, thread, row_id in connection.execute(
                    f'SELECT {cols.select(available, wanted)} FROM message WHERE original_message_id IS NOT NULL '
                    'OR _id IN (SELECT original_message_id FROM message) '
                    'ORDER BY COALESCE(original_message_id, _id), revision_number, _id'):
                rows.append((convert_unix_ts_to_utc(sent), original or row_id, revision, 'No' if latest else 'Yes',
                             names.get(sender, ''), body or '', thread, row_id, source))
        else:
            logfunc('LEXIS Signal: this Signal version records no message edits')
        connection.close()
    return _result(context, (('Date Sent', 'datetime'), 'Original Message ID', 'Revision', 'Current', 'Sender',
                             'Message', 'Thread ID', 'Message ID'), rows, sources)


@artifact_processor
def get_signalStories(context):
    rows, sources = [], []
    for connection, source, names in _databases(context):
        sources.append(source)
        available = cols.columns(connection, 'message')
        if 'story_type' in available:
            replies = {}
            if 'parent_story_id' in available:
                for parent, count in connection.execute(
                        'SELECT ABS(parent_story_id), COUNT(*) FROM message WHERE parent_story_id != 0 GROUP BY 1'):
                    replies[parent] = count
            wanted = ['date_sent', 'from_recipient_id', 'type', 'body', 'story_type', 'story_archived', 'thread_id',
                      '_id']
            for sent, sender, kind, body, story_type, archived, thread, row_id in connection.execute(
                    f'SELECT {cols.select(available, wanted)} FROM message WHERE story_type > 0 ORDER BY date_sent'):
                rows.append((convert_unix_ts_to_utc(sent), names.get(sender, ''), _direction(kind), body or '',
                             story_type, 'Yes' if archived else 'No', replies.get(row_id, 0), thread, row_id, source))
        else:
            logfunc('LEXIS Signal: this Signal version records no stories')
        connection.close()
    return _result(context, (('Date Sent', 'datetime'), 'Sender', 'Direction', 'Message', 'Story Type (as stored)',
                             'Archived', 'Replies', 'Thread ID', 'Message ID'), rows, sources)


_PUBLIC = sig.__artifacts_v2__['get_signalMessages']
_NEW = {'author': '@G33KF, Claude', 'creation_date': '2026-10-22', 'last_update_date': '2026-11-26',
        'requirements': 'none', 'category': _PUBLIC['category'], 'output_types': 'standard',
        'paths': _PUBLIC['paths']}
__artifacts_v2__['get_signalMessageEdits'] = dict(
    _NEW, name='Signal - Message Edits', artifact_icon='edit',
    description='Every revision of each edited Signal message, in order, with the current one marked',
    notes='Requires the SQLCipher key from extra/Secrets/secrets.json, as Signal - Messages. A Source File column is '
          'added when the rows come from more than one signal.db. ' + cols.SOURCE)
__artifacts_v2__['get_signalStories'] = dict(
    _NEW, name='Signal - Stories', artifact_icon='image',
    description='Signal stories sent and received: time, author, text, archived, and how many replies each has',
    notes='Requires the SQLCipher key from extra/Secrets/secrets.json, as Signal - Messages. Replies counts the '
          'messages whose parent_story_id names the story. A Source File column is added when the rows come from '
          'more than one signal.db. ' + cols.SOURCE)
