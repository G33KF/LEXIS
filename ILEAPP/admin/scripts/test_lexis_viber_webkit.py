"""The public webkit reads the shape that failed the earlier upstream artifact (seen on a private sample): WebKit
cache records of a container with no salt file. The Viber call remnants fix LEXIS_Viber carried (an outgoing call, a
NULL call type) is now in the public viber, and the WebKit salt fix LEXIS_Webkit carried is now in the public webkit,
with no LEXIS extension left for either: these tests stay here as guards that fail at a sync where upstream drops
them, so the extension comes back."""
import pathlib
import struct
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[2]))
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
# pylint: disable=wrong-import-position
from scripts.artifacts import viber
from scripts.artifacts import webkit
from test_lexis_ios_system_stores import MAC_2024, Context, db


class Rows:
    def __init__(self):
        self.rows = []

    def add_row(self, row):
        self.rows.append(row)

    def set_source_path(self, _):
        pass


class WebkitContext(Context):
    def __init__(self, files):
        super().__init__(files)
        self.result = Rows()

    @staticmethod
    def get_artifact_info():
        return {}

    def create_artifact_result(self, headers):
        self.headers = headers  # pylint: disable=attribute-defined-outside-init
        return self.result


class ViberContext(Context):
    def get_source_file_path(self, partial_path):
        return next((f for f in self.files if f.endswith(partial_path)), None)


def vf(text):
    data = text.encode()
    return struct.pack('<I', len(data)) + b'\x01' + data


class TestWebkit(unittest.TestCase):
    def setUp(self):
        self.dir = pathlib.Path(tempfile.mkdtemp())

    def test_outgoing_call_remnant_names_the_local_user(self):
        folder = self.dir / 'com.viber' / 'database'
        folder.mkdir(parents=True)
        contacts = db(folder, 'Contacts.data', '''
            CREATE TABLE ZRECENT (ZDATE REAL, ZRECENTSLINE INTEGER, ZCALLTYPE TEXT, ZDURATION INTEGER,
              ZCALLLOGMESSAGE INTEGER);
            CREATE TABLE Data (key TEXT, value TEXT);''', [
            ("INSERT INTO ZRECENT VALUES (?, NULL, 'outgoing_viber', 12, NULL)", (MAC_2024,)),
            ("INSERT INTO ZRECENT VALUES (?, NULL, 'incoming', 3, NULL)", (MAC_2024,)),
            ("INSERT INTO ZRECENT VALUES (?, NULL, NULL, 1, NULL)", (MAC_2024,)),   # a NULL call type
            ("INSERT INTO Data VALUES ('_myUserName', 'me'), ('_myPhoneNumber', '+100')", ())])
        headers, data, _ = viber.viber_call_remnants.__wrapped__(ViberContext([contacts]))
        names = [h if isinstance(h, str) else h[0] for h in headers]
        rows = [dict(zip(names, r)) for r in data]
        self.assertEqual([(r['Caller'], r['Call Type']) for r in rows],
                         [('me, +100', 'Outgoing Audio Call'), (None, 'Incoming Audio Call'), (None, None)])

    def test_salt_comes_from_the_records_own_cache_folder(self):
        record = vf('part') + vf('Resource') + vf('https://x.test/a')
        files = []
        for container, salt in (('Application', b'\xab\xcd'), ('PluginKitPlugin', None)):
            version = self.dir / container / 'G' / 'Library' / 'Caches' / 'WebKit' / 'NetworkCache' / 'Version 16'
            resource = version / 'Records' / 'R' / 'Resource'
            resource.mkdir(parents=True)
            (resource / 'f').write_bytes(struct.pack('<I', 1) + record)
            files.append(str(resource / 'f'))
            if salt:
                (version / 'salt').write_bytes(salt)
                files.append(str(version / 'salt'))   # after its record: the module reads salts first
        context = WebkitContext(files)
        webkit.webkit_cache_records.__wrapped__(context)  # pylint: disable=no-member
        names = [h if isinstance(h, str) else h[0] for h in context.headers]
        rows = [dict(zip(names, r)) for r in context.result.rows]
        self.assertEqual([(r['URI'], r['Salt']) for r in rows], [('https://x.test/a', 'abcd'), ('https://x.test/a', '')])


if __name__ == '__main__':
    unittest.main()
