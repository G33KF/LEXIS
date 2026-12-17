"""LEXIS: the Threema module with the LEXIS part (Modified, ID State) reads a database of an older client (version 66,
as on a public Android 12 image) and of a current one; Posted and the groups and distribution lists are upstream's.
Rows are constructed."""
import datetime
import importlib
import pathlib
import sqlite3
import sys
import unittest
from types import SimpleNamespace
from unittest.mock import patch

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_Threema
# pylint: disable=protected-access  # the tests build the patched module's own store records

T = LEXIS_Threema.base  # the patched public module: its artifacts run there

MESSAGE_V66 = ('id', 'uid', 'apiMessageId', 'identity', 'outbox', 'type', 'body', 'correlationId', 'caption', 'isRead',
               'isSaved', 'isQueued', 'state', 'postedAtUtc', 'createdAtUtc', 'modifiedAtUtc', 'isStatusMessage',
               'quotedMessageId', 'messageContentsType', 'messageFlags')
TABLES_V66 = {
    'contacts': ('identity', 'publicKey', 'firstName', 'lastName', 'publicNickName', 'verificationLevel', 'state',
                 'androidContactId', 'threemaAndroidContactId', 'isSynchronized', 'featureLevel', 'color',
                 'avatarExpires', 'isWork', 'type', 'profilePicSent', 'dateCreated', 'isHidden', 'isRestored',
                 'isArchived', 'readReceipts', 'typingIndicators'),
    'message': MESSAGE_V66,
    'm_group': ('id', 'apiGroupId', 'name', 'creatorIdentity', 'createdAt', 'synchronizedAt', 'deleted', 'isArchived',
                'groupKind'),
    'group_member': ('id', 'identity', 'groupId', 'isActive'),
    'm_group_message': MESSAGE_V66 + ('groupId',),
    'distribution_list': ('id', 'name', 'createdAt', 'isArchived'),
    'distribution_list_member': ('id', 'identity', 'distributionListId'),
    'distribution_list_message': MESSAGE_V66 + ('distributionListId',),
}
T0 = 1_700_000_000_000  # a made-up time, Unix milliseconds


def utc(ms):
    return datetime.datetime.fromtimestamp(ms / 1000, datetime.timezone.utc)


class LexisThreemaOldSchemaTest(unittest.TestCase):
    def run_artifact(self, name, rows, tables=None):
        """Rows are (table, {column: value}); every artifact closes its connection, so each call builds its own."""
        module = T
        con = sqlite3.connect(':memory:')
        for table, columns in (tables or TABLES_V66).items():
            con.execute(f'CREATE TABLE {table}({",".join(columns)})')
        for table, values in rows:
            con.execute(f'INSERT INTO {table}({",".join(values)}) VALUES({",".join("?" * len(values))})',
                        list(values.values()))
        store = T._Store(con, T._new_container(('0', 'ch.threema.app')) | {'db': 'store', 'keys': []})
        with patch.object(module, '_decrypted_connections', return_value=[store]), \
                patch.object(module, 'unique_files', return_value=[]):
            headers, data, source = getattr(module, name).__wrapped__(
                SimpleNamespace(get_files_found=lambda: [], get_relative_path=lambda path: path))
        self.assertEqual(source, 'store')
        heads = [h[0] if isinstance(h, tuple) else h for h in headers]
        self.assertTrue(all(len(row) == len(heads) for row in data))
        return [dict(zip(heads, row)) for row in data]

    def test_the_lexis_part_applies_to_the_live_public_module(self):
        self.assertTrue(T.lexis_applied)
        self.assertLessEqual({'threema_messages', 'threema_groups', 'threema_distribution_list_messages'},
                             set(LEXIS_Threema.__artifacts_v2__))

    def test_contacts_add_the_stored_state(self):
        rows = self.run_artifact('threema_contacts', [
            ('contacts', {'identity': 'AAAAAAAA', 'firstName': 'First', 'lastName': 'Last', 'verificationLevel': 2,
                          'state': 'ACTIVE', 'dateCreated': T0, 'isHidden': 0, 'isArchived': 0}),
            ('contacts', {'identity': 'BBBBBBBB', 'publicNickName': 'nick', 'verificationLevel': 0,
                          'state': 'INACTIVE', 'dateCreated': T0 + 1000, 'isHidden': 1, 'isArchived': 1})])
        self.assertEqual([(r['Threema ID'], r['Date Created'], r['Group-Only / Removed'], r['ID State']) for r in rows],
                         [('AAAAAAAA', utc(T0), '', 'ACTIVE'), ('BBBBBBBB', utc(T0 + 1000), 'Yes', 'INACTIVE')])

    def test_messages_of_an_old_database_add_posted(self):
        rows = self.run_artifact('threema_messages', [
            ('contacts', {'identity': 'AAAAAAAA', 'firstName': 'First', 'lastName': 'Last'}),
            ('message', {'id': 1, 'uid': 'u1', 'identity': 'AAAAAAAA', 'outbox': 0, 'type': 0, 'body': 'hello',
                         'isRead': 1, 'createdAtUtc': T0, 'postedAtUtc': T0 - 2000, 'modifiedAtUtc': T0 + 1020})])
        self.assertEqual([rows[0][h] for h in ('Created', 'Posted', 'Modified', 'Delivered', 'Read At', 'Edited',
                                               'Deleted', 'Direction', 'Message')],
                         [utc(T0), utc(T0 - 2000), utc(T0 + 1020), None, None, None, None, 'Received', 'hello'])

    def test_messages_of_a_current_database_keep_every_stored_time(self):
        tables = dict(TABLES_V66, message=MESSAGE_V66 + ('deliveredAtUtc', 'readAtUtc', 'editedAtUtc', 'deletedAtUtc'))
        rows = self.run_artifact('threema_messages', [
            ('contacts', {'identity': 'AAAAAAAA'}),
            ('message', {'id': 1, 'uid': 'u1', 'identity': 'AAAAAAAA', 'outbox': 1, 'type': 0, 'body': 'x',
                         'createdAtUtc': T0, 'postedAtUtc': T0, 'deliveredAtUtc': T0 + 1000, 'readAtUtc': T0 + 2000,
                         'modifiedAtUtc': T0 + 1000, 'editedAtUtc': T0 + 3000, 'deletedAtUtc': T0 + 4000})], tables)
        # a sent row whose Modified equals Delivered with Read At set elsewhere, as seen on hickman_a13
        self.assertEqual([rows[0][h] for h in ('Created', 'Posted', 'Modified', 'Delivered', 'Read At', 'Edited',
                                               'Deleted')],
                         [utc(T0), utc(T0), utc(T0 + 1000), utc(T0 + 1000), utc(T0 + 2000), utc(T0 + 3000),
                          utc(T0 + 4000)])

    def test_lexis_columns_after_the_public_ones(self):
        public = importlib.import_module('scripts.artifacts.Threema')
        contact = ('contacts', {'identity': 'AAAAAAAA'})
        stored = {'threema_contacts': [contact],
                  'threema_messages': [contact, ('message', {'id': 1, 'uid': 'u1', 'identity': 'AAAAAAAA', 'outbox': 1,
                                                             'type': 0, 'body': 'x', 'createdAtUtc': T0})]}
        for key, added in (('threema_messages', 'Modified'), ('threema_contacts', 'ID State')):
            names = list(self.run_artifact(key, stored[key])[0])
            with patch.object(public, '_decrypted_connections', return_value=[]):
                headers = getattr(public, key).__wrapped__(
                    SimpleNamespace(get_files_found=lambda: [], get_relative_path=lambda path: path))[0]
            self.assertEqual(names, [h[0] if isinstance(h, tuple) else h for h in headers] + [added], key)

    def test_groups_without_the_later_columns_and_with_a_date_text(self):
        rows = self.run_artifact('threema_groups', [
            ('contacts', {'identity': 'AAAAAAAA', 'firstName': 'First'}),
            ('m_group', {'id': 1, 'apiGroupId': 'g1', 'name': 'Numbers', 'creatorIdentity': 'AAAAAAAA',
                         'createdAt': T0}),
            ('m_group', {'id': 2, 'apiGroupId': 'g2', 'name': 'Text', 'creatorIdentity': 'ZZZZZZZZ',
                         'createdAt': '2021-11-26 15:39:34'}),
            ('group_member', {'id': 1, 'identity': 'AAAAAAAA', 'groupId': 1, 'isActive': 1}),
            ('group_member', {'id': 2, 'identity': 'ZZZZZZZZ', 'groupId': 1, 'isActive': 1}),
            ('distribution_list', {'id': 5, 'name': 'List', 'createdAt': '2021-11-27 08:00:00'}),
            ('distribution_list_member', {'id': 1, 'identity': 'AAAAAAAA', 'distributionListId': 5})])
        self.assertEqual([(r['Kind'], r['Name'], r['Created'], r['Created (as stored)'], r['Last Update'], r['Creator'],
                           r['Membership Rows'], r['Members'], r['Description'], r['User State (as stored)'],
                           r['Local ID'], r['Group API ID'])
                          for r in rows],
                         [('Group', 'Numbers', utc(T0), '', None, 'First (AAAAAAAA)', 2,
                           'First (AAAAAAAA) (isActive 1), ZZZZZZZZ (isActive 1)', '', '', 1, 'g1'),
                          ('Group', 'Text', None, '2021-11-26 15:39:34', None, 'ZZZZZZZZ', 0, '', '', '', 2, 'g2'),
                          ('Distribution list', 'List', None, '2021-11-27 08:00:00', None, '', 1, 'First (AAAAAAAA)',
                           '', '', 5, '')])

    def test_distribution_list_messages_decode_as_the_one_to_one_ones(self):
        rows = self.run_artifact('threema_distribution_list_messages', [
            ('contacts', {'identity': 'AAAAAAAA', 'firstName': 'First'}),
            ('distribution_list', {'id': 5, 'name': 'List'}),
            ('distribution_list_message', {'id': 3, 'distributionListId': 5, 'identity': 'AAAAAAAA', 'outbox': 1,
                                           'type': 0, 'body': 'to all', 'createdAtUtc': T0 + 2000,
                                           'postedAtUtc': T0 + 2100}),
            ('distribution_list_message', {'id': 4, 'distributionListId': 5, 'identity': 'AAAAAAAA', 'outbox': 1,
                                           'type': 9, 'body': '[1,{"status":2,"duration":8}]',
                                           'createdAtUtc': T0 + 3000})])
        self.assertEqual([(r['Distribution List'], r['Sender'], r['Direction'], r['Content Type'], r['Created'],
                           r['Posted'], r['Message ID'], r['Distribution List ID'], r['Conversation']) for r in rows],
                         [('List', 'Local account', 'Sent', 'Text', utc(T0 + 2000), utc(T0 + 2100), 3, 5,
                           'Distribution list: List (#5)'),
                          ('List', 'Local account', 'Sent', 'Call', utc(T0 + 3000), None, 4, 5,
                           'Distribution list: List (#5)')])


if __name__ == '__main__':
    unittest.main()
