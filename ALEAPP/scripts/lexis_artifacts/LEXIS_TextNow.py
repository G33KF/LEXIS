"""LEXIS: textnow, and the TextNow tables and files no public module reports.

Call Logs, Messages, Contacts and Conversation Files are the public scripts/artifacts/textnow.py with
lexis_artifacts/patches/textnow.diff applied at run time (lexis_common.extend): the upstream columns first with their
values, then the stored columns (contact, direction, state, group, ids, the other entries of a conversation file,
Source File); messages with a NULL message_type kept; a store without the group tables read; a NULL date an empty
cell, not a failed artifact. Here Call Logs, Messages and Contacts also get the deleted records of textnow_data.db
carved (lexis_carving.with_carving). When the patch no longer applies, the public module runs under its own name.
Conversations, Group Members, Blocked Contacts and Caller ID (tables of the same textnow_data.db that no public module
reports) are LEXIS's own keys."""
# Imports the patch adds, named here so the PyInstaller build bundles them (packaging/build.py).
# pylint: disable=unused-import
import sqlite3
# pylint: enable=unused-import

from scripts.ilapfuncs import artifact_processor
from scripts.lexis_artifacts.lexis_common import HERE, extend, load

__artifacts_v2__ = {}
base = extend(globals(), 'textnow')
tables = load(HERE / 'lexis_tables.py', 'lexis_tables_helper_textnow')
_blank = tables.blank

_PATHS = ('*/com.enflick.android.TextNow/databases/textnow_data.db*',)
_TESTED = (' Real data (tier 1): the public Android 12 image (Pixel 3), where every data table of textnow_data.db '
           '(messages, contacts, conversations, groups, group_members, blocked_contacts, caller_id, proxy, '
           'country_codes, message_attributes) is empty, only android_metadata (1 row) and sqlite_sequence (3 rows: '
           '34 messages, 44 contacts and 34 conversations inserted earlier) hold rows, and no deleted record is carved '
           '(no freelist page, 0 records found): 0 rows here, a checked absence. The 17 conversation preference files '
           'remain (Text Now - Conversation Files). Not reported: proxy and message_attributes, empty here '
           'and not exercised (excluded because they are empty on the tested image, not for lack of value), '
           'country_codes (calling and SMS rates the app fetches); vessel-db and Vessel-API (theme, migration state, '
           'an integrity session token), the analytics, event and work databases, and the other shared_prefs (app '
           'and SDK state).')


def _carved(key):
    """The patched artifact key with the deleted records of each textnow_data.db carved."""
    run = getattr(base, key).__wrapped__

    def artifact(context):
        return tables.carving.with_carving(run, context, key, tables.stores(context, 'textnow_data.db'))
    artifact.__name__ = artifact.__qualname__ = key
    return artifact_processor(artifact)


for _key in [k for k in __artifacts_v2__ if k.startswith('get_textnow_')]:  # empty when the patch no longer applies
    __artifacts_v2__[_key]['notes'] += ' Deleted records are carved and marked in Record Status (lexis_carving).'
    globals()[_key] = _carved(_key)


def _entry(name, description, notes, icon):
    return {'name': name, 'description': description, 'author': '@G33KF, Claude', 'creation_date': '2026-11-14',
            'last_update_date': '2026-11-27', 'requirements': 'none', 'category': 'Messaging',
            'notes': notes + _TESTED, 'paths': _PATHS, 'output_types': 'standard', 'artifact_icon': icon,
            'sample_data': {'public_android_12': 'Android 12 | 0 rows'}}


__artifacts_v2__.update({
    'textnow_caller_id': _entry(
        'Text Now - Caller ID',
        'Numbers TextNow tied to a caller name, with the date the name was cached',
        'One row per caller_id row: caller_id_number, caller_id_name and caller_id_cache_date as stored. The name '
        'is one the app looked up or kept for the number, not necessarily one the user typed. Cache Date is kept as '
        'stored: no row on the tested image shows its unit.',
        'phone-incoming'),
    'textnow_conversations': _entry(
        'Text Now - Conversations',
        'TextNow conversations: contact, name, the message count the app keeps and the notification setting',
        'One row per conversations row; Message Count is message_count as the app keeps it, not a count made here. '
        'Notifications Disabled is notification_disabled as stored.',
        'message-circle'),
    'textnow_group_members': _entry(
        'Text Now - Group Members',
        'Members of TextNow group conversations with the group title',
        'One row per group_members row, with the title of its groups row (empty when none).',
        'users'),
    'textnow_blocked_contacts': _entry(
        'Text Now - Blocked Contacts',
        'Contacts blocked in TextNow: user name, number, e-mail and display name',
        'One row per blocked_contacts row, columns as stored.',
        'slash'),
})


def _plain(_context, row):
    return tuple(_blank(v) for v in row)


for _key, _query, _headers in (
        ('textnow_conversations', lambda db: 'SELECT ' + tables.columns(
            db, 'conversations', ('contact_value', 'contact_name', 'contact_type', 'message_count',
                                  'notification_disabled', '_id')) + ' FROM conversations',
         ('Contact', 'Name', 'Contact Type (as stored)', 'Message Count', 'Notifications Disabled (as stored)',
          'Row ID')),
        ('textnow_group_members', 'SELECT m.contact_value, g.title, m.member_contact_value, m.member_display_name, '
                                  'm.member_contact_type, m._id FROM group_members AS m '
                                  'LEFT JOIN groups AS g ON g.contact_value = m.contact_value',
         ('Group', 'Group Title', 'Member', 'Member Name', 'Member Type (as stored)', 'Row ID')),
        ('textnow_blocked_contacts', 'SELECT blocked_username, blocked_e164_number, blocked_email, '
                                     'blocked_contact_display_name, _id FROM blocked_contacts',
         ('User Name', 'Number', 'E-mail', 'Display Name', 'Row ID')),
        ('textnow_caller_id', 'SELECT caller_id_cache_date, caller_id_number, caller_id_name, _id FROM caller_id',
         ('Cache Date (as stored)', 'Number', 'Name', 'Row ID'))):
    tables.table_artifact(globals(), _key, 'textnow_data.db', _headers, _query, _plain, 'TextNow')
