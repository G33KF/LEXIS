"""LEXIS_WeChatMultiAccount reads every WeChat account database stored as plain SQLite, reading the uin also
from the cdninfo caches in the account's own directory, and replaces the weChat.py artifacts. The encrypted
databases are in test_lexis_wechat_cipher.py (private tree, the source of the reserved WCdec_LE)."""
import hashlib
import pathlib
import sqlite3
import struct
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_WeChatMultiAccount as lexis  # pylint: disable=wrong-import-position

base = lexis.base


def account_dir(uin):
    return hashlib.md5(f'mm{uin}'.encode()).hexdigest()


def write_bytes(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(data)


def cdninfo(uin):
    """A cache with the uin as a big-endian int32 between unrelated bytes."""
    return b'\x00\x07header' + struct.pack('>i', uin) + b'\x01\x02trailer'


class TestCdninfoUin(unittest.TestCase):
    def test_uin_read_signed_and_unsigned(self):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            negative = root / 'a/cdninfo_new.cache'
            positive = root / 'b/cdninfo_new.cache'
            write_bytes(negative, cdninfo(-777))
            write_bytes(positive, cdninfo(555))
            self.assertEqual(lexis._cdninfo_uin([str(negative)], account_dir(-777)), '-777')  # pylint: disable=protected-access
            self.assertEqual(lexis._cdninfo_uin([str(positive)], account_dir(555)), '555')  # pylint: disable=protected-access
            self.assertEqual(lexis._cdninfo_uin([str(negative), str(positive)], account_dir(555)), '555')  # pylint: disable=protected-access
            self.assertIsNone(lexis._cdninfo_uin([str(positive)], account_dir(556)))  # pylint: disable=protected-access
            with patch.object(base, 'logfunc'):
                self.assertIsNone(lexis._cdninfo_uin([str(root / 'missing.cache')], account_dir(555)))  # pylint: disable=protected-access

    def test_unsigned_spelling(self):
        with tempfile.TemporaryDirectory() as directory:
            path = pathlib.Path(directory) / 'cdninfo_new.cache'
            write_bytes(path, cdninfo(-777))
            unsigned = str(-777 & 0xFFFFFFFF)
            self.assertEqual(lexis._cdninfo_uin([str(path)], account_dir(unsigned)), unsigned)  # pylint: disable=protected-access


class Context:
    def __init__(self, root, files):
        self.root, self.files = root, [str(f) for f in files]

    def get_files_found(self):
        return self.files

    def get_relative_path(self, path):
        return str(pathlib.Path(path).relative_to(self.root)).replace('\\', '/')


def plain_db(path, uin):
    path.parent.mkdir(parents=True, exist_ok=True)
    connection = sqlite3.connect(path)
    connection.execute('CREATE TABLE marker (uin TEXT)')
    connection.execute('INSERT INTO marker VALUES (?)', (uin,))
    connection.commit()
    connection.close()


class TestConnections(unittest.TestCase):
    def test_plain_databases_read_encrypted_ones_need_the_cipher(self):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            home = root / 'data/data/com.tencent.mm'
            prefs = home / 'shared_prefs/auth_info_key_prefs.xml'
            signed_in = home / f'MicroMsg/{account_dir(222)}/EnMicroMsg.db'
            other = home / f'MicroMsg/{account_dir(-777)}/EnMicroMsg.db'
            other_cache = home / f'MicroMsg/{account_dir(-777)}/cdninfo_new.cache'
            unknown = home / f'MicroMsg/{account_dir(888)}/EnMicroMsg.db'       # plain, uin found nowhere
            locked = home / f'MicroMsg/{account_dir(333)}/EnMicroMsg.db'        # not SQLite: encrypted
            write_bytes(prefs, b'<map><int name="_auth_uin" value="222" /></map>')
            plain_db(signed_in, '222')
            plain_db(other, '-777')
            plain_db(unknown, '888')
            write_bytes(other_cache, cdninfo(-777))
            write_bytes(locked, bytes(range(256)) * 8)
            files = [prefs, signed_in, other, other_cache, unknown, locked]

            base._logged.clear()  # pylint: disable=protected-access
            with patch.object(base, 'logfunc') as log, patch.object(lexis, 'cipher', None):
                opened = {}
                for connection, uin, db_path in base._connections(Context(root, files)):  # pylint: disable=protected-access
                    opened[db_path] = (uin, connection.execute('SELECT uin FROM marker').fetchone()[0])
                    connection.close()
            self.assertEqual(opened, {str(signed_in): ('222', '222'), str(other): ('-777', '-777'),
                                      str(unknown): ('', '888')})
            self.assertEqual(lexis._KEYS[str(signed_in)], '')  # pylint: disable=protected-access
            messages = [call.args[0] for call in log.call_args_list]
            self.assertEqual(len(messages), 1, messages)
            self.assertIn(str(locked), messages[0])
            self.assertIn('decrypting it needs an LE licence', messages[0])
            self.assertIs(base._connections, lexis._connections)  # pylint: disable=protected-access


class TestArtifacts(unittest.TestCase):
    def test_same_keys_names_and_columns(self):
        # plus the category's Unattributed Carved Records and Recovered Chats (spec 2026-11-03 §3.2, §3.3)
        self.assertEqual(set(lexis.__artifacts_v2__), set(base.__artifacts_v2__) |
                         {'wechat_unattributed_carved_records', 'wechat_recovered_chats'})
        self.assertEqual(lexis.__artifacts_v2__['wechat_unattributed_carved_records']['name'],
                         'WeChat - Unattributed Carved Records')
        for key, info in base.__artifacts_v2__.items():
            mine = lexis.__artifacts_v2__[key]
            for field in ('name', 'category', 'output_types', 'artifact_icon'):
                self.assertEqual(mine.get(field), info.get(field), (key, field))
            cdninfo_paths = tuple(f'*/com.tencent.mm/MicroMsg/*/{c}'
                                  for c in lexis._CDNINFO)  # pylint: disable=protected-access
            cfg_paths = lexis.cipher.PATHS if lexis.cipher else ()
            self.assertEqual(mine['paths'], tuple(info['paths']) + cdninfo_paths + cfg_paths)
            self.assertIn('cdninfo', mine['notes'])
            if not lexis.cipher:
                self.assertEqual(mine['requirements'], info['requirements'])
            self.assertTrue(hasattr(getattr(lexis, key), '__wrapped__'), key)
        if not lexis.cipher:
            self.assertIn(base.OPEN_NOTE, lexis.__artifacts_v2__['wechat_messages']['notes'])

    def test_paths_ignore_a_decoy_package(self):
        import fnmatch  # pylint: disable=import-outside-toplevel
        decoy = f'data/data/com.tencent.mmx/MicroMsg/{account_dir(1)}/cdninfo_new.cache'
        real = f'data/data/com.tencent.mm/MicroMsg/{account_dir(1)}/cdninfo_new.cache'
        patterns = lexis.__artifacts_v2__['wechat_messages']['paths']
        self.assertFalse(any(fnmatch.fnmatch(decoy, p) for p in patterns))
        self.assertTrue(any(fnmatch.fnmatch(real, p) for p in patterns))


def lvbuffer(*strings):
    """The observed call-row lvbuffer: '{', a four-byte integer, length-prefixed strings, padding."""
    out = b'{' + bytes(4)
    for s in strings:
        data = s.encode('utf-8')
        out += struct.pack('>H', len(data)) + data
    return out + bytes(20)


def message_row(time, kind, text, msg_id):
    return (time, 'Incoming', 's', 'c', text, '', 'wxid_a', 'wxid_a', 0, kind,
            '', '', '', '', '', '', 6, msg_id, text, '', '')


class TestCallText(unittest.TestCase):
    def test_lvbuffer_shape(self):
        self.assertEqual(lexis._lvbuffer_text(lvbuffer('', '通话时长 01:36')), '通话时长 01:36')  # pylint: disable=protected-access
        self.assertEqual(lexis._lvbuffer_text(lvbuffer('', '对方已取消')), '对方已取消')  # pylint: disable=protected-access
        for bad in (None, b'', b'x' + bytes(10), b'{' + bytes(4) + b'\x00\x00\x00\xff' + b'ab',
                    b'{' + bytes(4) + b'\x00\x00\x00\x02\xff\xfe'):
            self.assertEqual(lexis._lvbuffer_text(bad), '', bad)  # pylint: disable=protected-access

    def test_call_rows_show_the_call_text(self):
        xml = '<voipmsg type="VoIPBubbleMsg"><VoIPBubbleMsg><msg><![CDATA[已拒绝]]></msg></VoIPBubbleMsg></voipmsg>'
        stored = [((1700000000000, 'wxid_a', 1, 'voip_content_voice', lvbuffer('', '对方已取消')), None),
                  ((1700000060000, 'wxid_a', 2, xml, lvbuffer('', '已拒绝')), None),
                  ((1700000120000, 'wxid_a', 3, 'voip_content_voice', b'junk'), None)]
        t = [base._ms_time(ms) for ms in (1700000000000, 1700000060000, 1700000120000)]  # pylint: disable=protected-access
        calls = [(t[0], 'Incoming', 's', 'c', 'wxid_a', 'voip_content_voice', '', '', '', 1),
                 (t[1], 'Incoming', 's', 'c', 'wxid_a', '已拒绝', '', '', '', 2),
                 (t[2], 'Incoming', 's', 'c', 'wxid_a', 'voip_content_voice', '', '', '', 3)]
        messages = [message_row(t[0], 50, 'voip_content_voice', 1), message_row(t[1], 50, '', 2),
                    message_row(t[2], 50, 'voip_content_voice', 3), message_row(t[0], 1, 'voip_content_voice', 1)]
        with patch.object(base, '_query', return_value=(stored, [])), \
                patch.object(base.wechat_calls, '__wrapped__', return_value=((), calls, '')), \
                patch.object(base.wechat_messages, '__wrapped__', return_value=((), messages, '')):
            _, got_calls, _ = lexis.wechat_calls.__wrapped__(None)
            _, got_messages, _ = lexis.wechat_messages.__wrapped__(None)
        self.assertEqual([r[5] for r in got_calls], ['对方已取消', '已拒绝', 'voip_content_voice'])
        self.assertEqual([r[4] for r in got_messages],
                         ['对方已取消', '已拒绝', 'voip_content_voice', 'voip_content_voice'])
        self.assertEqual(got_messages[0][18], 'voip_content_voice')   # Content (as stored) is kept


class TestSystemTemplate(unittest.TestCase):
    """A group system message (sysmsgtemplate) reads as its template, each $name$ filled from the link of that name
    in the same document."""
    DOC = ('<sysmsg type="sysmsgtemplate"><sysmsgtemplate><content_template type="tmpl_type_profile">'
           '<plain><![CDATA[]]></plain><template><![CDATA["$username$" invited "$names$" to the group chat '
           '$other$ $gone$]]></template><link_list>'
           '<link name="username" type="link_profile"><memberlist><member><username>wxid_a</username>'
           '<nickname>Anna</nickname></member></memberlist></link>'
           '<link name="names" type="link_profile"><memberlist>'
           '<member><username>wxid_b</username><nickname>Bea</nickname></member>'
           '<member><username>wxid_c</username><nickname></nickname></member></memberlist>'
           '<separator>、</separator></link>'
           '<link name="other" type="link_plain"><title>see more</title></link>'
           '</link_list></content_template></sysmsgtemplate></sysmsg>')

    def test_template_filled_from_its_links(self):
        self.assertEqual(base._readable_content(self.DOC),  # pylint: disable=protected-access
                         ('"Anna" invited "Bea、wxid_c" to the group chat see more $gone$', 'sysmsgtemplate', ''))

    def test_a_group_row_keeps_the_sender_prefix_out(self):
        _, body = base._split_sender('1@chatroom', 0, 'wxid_x:\n' + self.DOC)  # pylint: disable=protected-access
        self.assertTrue(base._readable_content(body)[0].startswith('"Anna"'))  # pylint: disable=protected-access


class TestVoiceMedia(unittest.TestCase):
    def test_a_voice_row_checks_in_its_own_file_as_media(self):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            db_a = root / 'user0/com.tencent.mm/MicroMsg/aaaa/EnMicroMsg.db'
            voice_a = root / 'user0/com.tencent.mm/MicroMsg/aaaa/voice2/ab/cd/msg_v1.amr'
            voice_b = root / 'user10/com.tencent.mm/MicroMsg/bbbb/voice2/ab/cd/msg_v2.amr'
            write_bytes(db_a, b'')
            write_bytes(voice_a, b'\x02#!SILK_V3' + bytes(8))
            write_bytes(voice_b, b'\x02#!SILK_V3' + bytes(8))

            def connections(_context):
                con = sqlite3.connect(':memory:')
                con.executescript('CREATE TABLE voiceinfo (MsgLocalId INTEGER, FileName TEXT);'
                                  "INSERT INTO voiceinfo VALUES (1, 'v1'), (2, 'v2');")
                yield con, '1', str(db_a)

            def row(kind, msg_id):
                return ((1700000000000, 0, 'wxid_b', kind, 'x', '', 3, msg_id), '1', str(db_a))
            # 1: its file is in the row's own container; 2: the name exists only under another
            # Android user's copy of the app; 3: no voiceinfo row; 4: not a voice row
            rows = [row(34, 1), row(34, 2), row(34, 3), row(1, 1)]
            with patch.object(base, '_connections', connections), \
                    patch.object(base, '_query', side_effect=lambda _c, _s, keep_path=False: (rows if keep_path else [], [])), \
                    patch.object(base, '_contact_names', return_value={}), \
                    patch.object(base, '_accounts', return_value={}), \
                    patch.object(base, 'unique_files', return_value=[db_a, voice_a, voice_b]), \
                    patch.object(base, 'check_in_media', side_effect=lambda path, name: f'ref:{name}') as check_in:
                _, got, _ = lexis.wechat_messages.__wrapped__(None)
        self.assertEqual([r[5] for r in got], ['ref:msg_v1.amr', '', '', ''])   # Media
        self.assertEqual([r[12] for r in got], ['msg_v1.amr', '', '', ''])      # Attachment File
        self.assertEqual(got[0][13], 'SILK audio')
        check_in.assert_called_once_with(str(voice_a), 'msg_v1.amr')


PAY = ('<msg><appmsg><wcpayinfo><transferid>T1</transferid></wcpayinfo></appmsg></msg>')


def account_tables(key, old_remittance=False):
    """One account's EnMicroMsg.db: it knows wxid_x under its own remark, holds transfer T1 with its
    own status, and one row in each table the artifacts read; old_remittance: a RemittanceRecord without receiveTime."""
    con = sqlite3.connect(':memory:')
    con.executescript(f'''
        CREATE TABLE rcontact (username TEXT, alias TEXT, nickname TEXT, conRemark TEXT, type INTEGER,
                               verifyFlag INTEGER, createTime INTEGER);
        INSERT INTO rcontact VALUES ('wxid_x', '', 'X', 'remark {key}', 3, 0, 0);
        CREATE TABLE userinfo (id INTEGER, value TEXT);
        INSERT INTO userinfo VALUES (2, 'wxid_{key}'), (4, 'Name {key}');
        CREATE TABLE voiceinfo (MsgLocalId INTEGER, FileName TEXT);
        CREATE TABLE rconversation (conversationTime INTEGER, username TEXT, msgCount INTEGER,
                                    unReadCount INTEGER, digest TEXT, digestUser TEXT, status INTEGER);
        INSERT INTO rconversation VALUES (1700000000000, 'wxid_x', 1, 0, 'hi', '', 0);
        CREATE TABLE message (createTime INTEGER, isSend INTEGER, talker TEXT, type INTEGER, content TEXT,
                              imgPath TEXT, status INTEGER, msgId INTEGER);
        INSERT INTO message VALUES (1700000000000, 0, 'wxid_x', 50, '<voipmsg/>', '', 3, 1),
                                   (1700000000000, 0, 'wxid_x', 48, '<msg><location x="1" y="2"/></msg>', '', 3, 2),
                                   (1700000000000, 0, 'wxid_x', 419430449, '{PAY}', '', 3, 3);
        CREATE TABLE RemittanceRecord (transferId TEXT, receiveStatus INTEGER, receiveTime INTEGER);
        INSERT INTO RemittanceRecord VALUES ('T1', {1 if key == 'a' else 2}, 0);
        CREATE TABLE chatroom (chatroomname TEXT, memberlist TEXT, roomowner TEXT, memberCount INTEGER,
                               roomdata BLOB);
        INSERT INTO chatroom VALUES ('room', 'wxid_x', 'wxid_x', 1, NULL);
    ''')
    if old_remittance:
        con.executescript('''DROP TABLE RemittanceRecord;
            CREATE TABLE RemittanceRecord (transferId TEXT, receiveStatus INTEGER);
            INSERT INTO RemittanceRecord VALUES ('T1', 2);''')
    return con


class TestAccountsApart(unittest.TestCase):
    def test_a_remittance_record_without_receive_time_still_gives_its_status(self):
        HEAD = (0,) + ('',) * len(base._HEAD_HEADERS)  # pylint: disable=protected-access
        def connections(_context):
            yield account_tables('a'), 'a', '/a/EnMicroMsg.db'
            yield account_tables('b', old_remittance=True), 'b', '/b/EnMicroMsg.db'

        with patch.object(base, '_connections', connections), patch.object(base, 'unique_files', return_value=[]), \
                patch.object(base, '_container_of', side_effect=lambda p: p.split('/')[1]), \
                patch.object(base, '_message_rows', return_value=(
                    [(HEAD, PAY, 3, 'k', 'a'), (HEAD, PAY, 3, 'k', 'b')], [])), \
                patch.object(base, '_accounts', return_value={}), patch.object(base, 'logfunc') as log:
            headers, rows, _ = base.wechat_payments.__wrapped__(None)
        names = [h if isinstance(h, str) else h[0] for h in headers]
        status = names.index('Record Status (as stored)')
        self.assertEqual(sorted(r[status] for r in rows), [1, 2])
        log.assert_not_called()

    """Two accounts both know wxid_x, each under its own remark: every row takes the name, the
    transfer record and the Account ID and Name of its own account folder, never the other's."""

    def test_each_row_reads_its_own_account(self):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            folder = {k: root / f'data/data/com.tencent.mm/MicroMsg/{k * 32}' for k in 'ab'}
            files = []
            for k in 'ab':
                sns = folder[k] / 'SnsMicroMsg.db'
                sns.parent.mkdir(parents=True)
                con = sqlite3.connect(sns)
                con.execute('CREATE TABLE SnsInfo (createTime INTEGER, userName TEXT, content BLOB, type INTEGER, '
                            'sourceType INTEGER, snsId INTEGER, attrBuf BLOB)')
                con.execute("INSERT INTO SnsInfo VALUES (1700000000, 'wxid_x', NULL, 1, 0, 7, ?)",
                            (bytes([0x4a, 0x04, 0x0a, 0x02]) + b'wx',))  # field 9: one like by "wx"
                con.commit()
                con.close()
                files += [folder[k] / 'EnMicroMsg.db', sns]

            def connections(_context):
                for k in 'ab':
                    yield account_tables(k), k, str(folder[k] / 'EnMicroMsg.db')

            context = Context(root, files)
            got = {}
            with patch.object(base, '_connections', connections), \
                    patch.object(base, 'unique_files', return_value=files), \
                    patch.object(base, 'logfunc'):
                for name in ('wechat_messages', 'wechat_contacts', 'wechat_conversations', 'wechat_calls',
                             'wechat_payments', 'wechat_locations', 'wechat_moments', 'wechat_moments_reactions',
                             'wechat_group_members'):
                    headers, rows, _ = getattr(base, name).__wrapped__(context)
                    got[name] = (headers, rows)

        for name, (headers, rows) in got.items():
            self.assertEqual(tuple(headers[-2:]), ('Account ID', 'Account Name'), name)
            self.assertEqual(sorted({r[-2:] for r in rows}), [('wxid_a', 'Name a'), ('wxid_b', 'Name b')], name)
        for name in ('wechat_calls', 'wechat_locations', 'wechat_payments'):   # Sender, Conversation Name
            self.assertEqual(sorted((r[2], r[3], r[-2]) for r in got[name][1]),
                             [('remark a', 'remark a', 'wxid_a'), ('remark b', 'remark b', 'wxid_b')], name)
        self.assertEqual(sorted((r[2], r[3], r[-2]) for r in got['wechat_messages'][1])[::3],
                         [('remark a', 'remark a', 'wxid_a'), ('remark b', 'remark b', 'wxid_b')])
        names = [h if isinstance(h, str) else h[0] for h in got['wechat_payments'][0]]
        status = names.index('Record Status (as stored)')
        self.assertEqual(sorted((r[status], r[-2]) for r in got['wechat_payments'][1]),
                         [(1, 'wxid_a'), (2, 'wxid_b')])
        self.assertEqual(sorted((r[2], r[-2]) for r in got['wechat_moments'][1]),
                         [('remark a', 'wxid_a'), ('remark b', 'wxid_b')])
        self.assertEqual(sorted((r[8], r[-2]) for r in got['wechat_moments_reactions'][1]),   # Post Author Name
                         [('remark a', 'wxid_a'), ('remark b', 'wxid_b')])
        self.assertEqual(sorted((r[3], r[-2]) for r in got['wechat_group_members'][1]),       # Member Name
                         [('remark a', 'wxid_a'), ('remark b', 'wxid_b')])


class TestLoader(unittest.TestCase):
    def test_lexis_module_replaces_wechat_once(self):
        from scripts import plugin_loader  # pylint: disable=import-outside-toplevel
        with patch('builtins.print'):  # the loader prints one override line per key
            loader = plugin_loader.PluginLoader([plugin_loader.PLUGINPATH])
        specs = {spec.name: spec for spec in loader.plugins}
        for key, info in base.__artifacts_v2__.items():
            self.assertEqual(specs[key].module_name, 'LEXIS_WeChatMultiAccount', key)
            named = [s for s in loader.plugins if s.artifact_info.get('name') == info['name']]
            self.assertEqual(len(named), 1, info['name'])


if __name__ == '__main__':
    unittest.main()
