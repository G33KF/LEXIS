"""The public settingsSecure lists every secure setting, which LEXIS reads for the security posture (LEXIS's own
override was dropped once upstream did the same); LEXIS_DeviceAdmins, the public deviceAdmins with the LEXIS patch,
lists admins and owners per user, the device owner of device_owner_2.xml included. Synthetic files."""
import pathlib
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.artifacts import settingsSecure as secure  # pylint: disable=wrong-import-position
from scripts.lexis_artifacts import LEXIS_DeviceAdmins as admins  # pylint: disable=wrong-import-position


class Context:
    def __init__(self, files):
        self.files = [str(f) for f in files]

    def get_files_found(self):
        return self.files

    @staticmethod
    def get_relative_path(path):
        return path


class TestDevicePosture(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        self.root = pathlib.Path(self.tmp.name)

    def tearDown(self):
        self.tmp.cleanup()

    def write(self, rel, text):
        path = self.root / rel
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding='utf-8')
        return path

    def test_every_secure_setting_with_its_package(self):
        path = self.write('data/system/users/0/settings_secure.xml', """<?xml version='1.0' encoding='utf-8' standalone='yes' ?>
<settings version="34">
  <setting id="1" name="android_id" value="0000000000000001" package="android" />
  <setting id="2" name="enabled_accessibility_services" value="com.example.spy/com.example.spy.Svc:com.android.talkback/.T" package="com.android.settings" />
  <setting id="3" name="always_on_vpn_app" value="com.example.vpn" />
</settings>""")
        mirror = self.write('sbin/.magisk/mirror/data/system/users/0/settings_secure.xml', path.read_text(encoding='utf-8'))
        with patch.object(secure, 'logdevinfo'):
            headers, rows, source = secure.get_settingsSecure.__wrapped__(Context([path, mirror]))  # pylint: disable=no-member
        self.assertEqual(headers, ('User', 'Name', 'Value', 'Package'))
        self.assertEqual([r[1] for r in rows], ['android_id', 'enabled_accessibility_services', 'always_on_vpn_app'])
        self.assertEqual(rows[1], ('0', 'enabled_accessibility_services',
                                   'com.example.spy/com.example.spy.Svc:com.android.talkback/.T', 'com.android.settings'))
        self.assertIsNone(rows[2][3])
        self.assertEqual(source, str(path))
        self.assertEqual(secure.__artifacts_v2__['get_settingsSecure']['name'], 'settingsSecure')

    def test_admins_and_owners_per_user(self):
        files = [
            self.write('data/system/device_policies.xml', """<?xml version='1.0' encoding='utf-8' standalone='yes' ?>
<policies setup-complete="true"><admin name="com.example.spy/com.example.spy.Admin"><policies flags="17" /></admin>
<admin name="com.google.android.gms/com.google.android.gms.mdm.receivers.MdmDeviceAdminReceiver" /></policies>"""),
            self.write('data/system/users/10/device_policies.xml',
                       '<policies><admin name="com.example.work/.Admin" /></policies>'),
            self.write('data/system/device_owner_2.xml', """<root>
<device-owner package="com.example.mdm" name="" component="com.example.mdm/.Receiver" />
<device-owner-context userId="0" />
<profile-owner package="com.example.work" name="" component="com.example.work/.Admin" userId="10" /></root>"""),
            self.write('data/system/users/0/device_policies.xml', '<policies><admin name='),  # not well formed
            self.write('mirror/data/system/device_policies.xml',  # a Magisk mirror copy: not read
                       '<policies><admin name="com.example.x/.A" /></policies>'),
        ]
        headers, rows, source = admins.deviceAdmins.__wrapped__(Context(files))  # pylint: disable=no-member
        self.assertEqual(headers, ('Android User', 'Role', 'Package', 'Admin Component'))
        self.assertEqual(sorted(rows), sorted([
            ('0', 'device admin', 'com.example.spy', 'com.example.spy/com.example.spy.Admin'),
            ('0', 'device admin', 'com.google.android.gms',
             'com.google.android.gms/com.google.android.gms.mdm.receivers.MdmDeviceAdminReceiver'),
            ('10', 'device admin', 'com.example.work', 'com.example.work/.Admin'),
            ('0', 'device owner', 'com.example.mdm', 'com.example.mdm/.Receiver'),
            ('10', 'profile owner', 'com.example.work', 'com.example.work/.Admin')]))
        self.assertEqual(len(source.split('\n')), 3)   # the unreadable file is not a source


if __name__ == '__main__':
    unittest.main()
