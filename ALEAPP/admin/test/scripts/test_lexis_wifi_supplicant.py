"""LEXIS_WifiSupplicant (the public wifiSupplicant with the LEXIS patch: Wi-Fi Direct - Device Identity with every
global setting, and the LEXIS key Wi-Fi Supplicant - Networks): global settings and network blocks of
wpa_supplicant.conf and p2p_supplicant.conf under /data/vendor/wifi/wpa (the location of the public Android 12 image,
which holds global lines only) and the older /data/misc/wifi; quoted and hex SSIDs, unknown keys kept, an
unterminated block logged, a second copy read once, the vendor templates not matched. Synthetic values only."""
import datetime
import fnmatch
import pathlib
import shutil
import sys
import tempfile
import unittest
from unittest import mock

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_WifiSupplicant as wpa  # pylint: disable=wrong-import-position

FILE_TIME = 1_638_000_000
HEX_PSK = 'ab' * 32

WPA = ('ctrl_interface=/data/misc/wifi/sockets\n'
       'update_config=1\n'
       '# a comment\n'
       '\n'
       'network={\n'
       '\tssid="Home Net"\n'
       '\tpsk="secretpass"\n'
       '\tkey_mgmt=WPA-PSK\n'
       '\tpriority=5\n'
       '\tid_str="%7B%22configKey%22%7D"\n'
       '}\n'
       'network={\n'
       '\tssid=436166c3a9\n'
       f'\tpsk={HEX_PSK}\n'
       '\tkey_mgmt=SAE\n'
       '\tbssid=02:00:00:00:00:01\n'
       '\tmode=5\n'
       '\tdisabled=1\n'
       '}\n')

P2P = ('device_name=Example_1a2b\n'
       'persistent_reconnect=1\n'
       'oddline\n'
       'network={\n'
       '\tssid="DIRECT-xy-Example"\n'
       '\tbssid=02:00:00:00:00:02\n'
       '\tpsk="groupphrase"\n'
       '\tmode=3\n'
       '\tdisabled=2\n'
       '\tp2p_client_list=02:00:00:00:00:03\n')  # no closing brace: truncated


class Info:
    def __init__(self, seconds):
        self.modification_date = seconds


class Seeker:
    def __init__(self, infos):
        self.file_infos = infos


class Context:
    def __init__(self, root, key):
        patterns = wpa.__artifacts_v2__[key]['paths']
        self.found = sorted(str(p) for p in root.rglob('*') if p.is_file() and any(
            fnmatch.fnmatchcase('root/' + p.relative_to(root).as_posix(), pat) for pat in patterns))
        self.infos = {p: Info(FILE_TIME) for p in self.found}

    def get_files_found(self):
        return self.found

    def get_seeker(self):
        return Seeker(self.infos)

    @staticmethod
    def get_relative_path(path):
        return path


def run(root, key):
    headers, rows, source = getattr(wpa, key).__wrapped__(Context(root, key))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    for row in rows:
        assert len(row) == len(names)
    return [dict(zip(names, r)) for r in rows], source


class TestSupplicant(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)

    def write(self, folder, name, text):
        path = self.root / folder
        path.mkdir(parents=True, exist_ok=True)
        (path / name).write_text(text, encoding='utf-8')

    def lay(self, base=''):
        self.write(f'{base}data/vendor/wifi/wpa', 'wpa_supplicant.conf', WPA)
        self.write(f'{base}data/vendor/wifi/wpa', 'p2p_supplicant.conf', P2P)

    def test_settings(self):
        self.lay()
        self.write('vendor/etc/wifi', 'wpa_supplicant.conf', 'update_config=1\n')  # shipped template, not matched
        rows, source = run(self.root, 'wifiSupplicantConfig')
        self.assertEqual(len(source.split('\n')), 2)
        got = [(pathlib.Path(r['Configuration File']).name, r['Key'], r['Value'], r['Line']) for r in rows]
        self.assertEqual(got, [('p2p_supplicant.conf', 'device_name', 'Example_1a2b', 1),
                               ('p2p_supplicant.conf', 'persistent_reconnect', '1', 2),
                               ('p2p_supplicant.conf', '', 'oddline', 3),
                               ('wpa_supplicant.conf', 'ctrl_interface', '/data/misc/wifi/sockets', 1),
                               ('wpa_supplicant.conf', 'update_config', '1', 2)])
        self.assertEqual(rows[0]['File Time (modified, UTC)'],
                         datetime.datetime.fromtimestamp(FILE_TIME, datetime.timezone.utc))

    def test_networks(self):
        self.lay()
        with mock.patch.object(wpa.base, 'logfunc') as log:
            rows = run(self.root, 'lexisWifiSupplicantNetworks')[0]
        group, home, hexed = rows
        self.assertEqual((group['Block'], group['SSID (decoded)'], group['Mode'], group['Disabled'],
                          group['Other Keys (as stored)']),
                         ('network (unterminated)', 'DIRECT-xy-Example', '3', '2 (P2P persistent group)',
                          '{"p2p_client_list": "02:00:00:00:00:03"}'))
        self.assertTrue(any('not closed' in c[0][0] for c in log.call_args_list))
        self.assertEqual((home['SSID (as stored)'], home['SSID (decoded)'], home['Key (as stored)'],
                          home['Key Management'], home['Priority'], home['Line']),
                         ('"Home Net"', 'Home Net', '"secretpass"', 'WPA-PSK', '5', 5))
        self.assertIn('id_str', home['Other Keys (as stored)'])
        self.assertEqual((hexed['SSID (as stored)'], hexed['SSID (decoded)'], hexed['Key (as stored)'],
                          hexed['BSSID'], hexed['Mode'], hexed['Disabled']),
                         ('436166c3a9', 'Café', HEX_PSK, '02:00:00:00:00:01', '5', '1 (disabled)'))

    def test_old_location(self):
        self.write('data/misc/wifi', 'wpa_supplicant.conf', WPA)
        self.assertEqual(len(run(self.root, 'lexisWifiSupplicantNetworks')[0]), 2)

    def test_second_copy_not_doubled(self):
        self.lay()
        self.lay('other_root/')
        self.assertEqual(len(run(self.root, 'lexisWifiSupplicantNetworks')[0]), 3)

    def test_blob(self):
        text = ('update_config=1\nblob-base64-cert1={\nQUJD\nRA==\n}\n' + WPA.split('# a comment\n', 1)[1]
                + 'blob-base64-cut={\nQUJD\n')
        self.write('data/vendor/wifi/wpa', 'wpa_supplicant.conf', text)
        with mock.patch.object(wpa.base, 'logfunc') as log:
            rows = run(self.root, 'wifiSupplicantConfig')[0]
        self.assertEqual([(r['Key'], r['Value'], r['Line']) for r in rows],
                         [('update_config', '1', 1), ('blob-base64-cert1', 'QUJDRA==', 2),
                          ('blob-base64-cut (unterminated)', 'QUJD', 22)])
        self.assertTrue(any('blob at line 22 not closed' in c[0][0] for c in log.call_args_list))
        nets = run(self.root, 'lexisWifiSupplicantNetworks')[0]
        self.assertEqual([r['Block'] for r in nets], ['network', 'network'])

    def test_lexis_serves_the_public_key(self):
        self.assertTrue(wpa.base.lexis_applied)
        self.assertEqual(tuple(wpa.__artifacts_v2__), ('wifiSupplicantConfig', 'lexisWifiSupplicantNetworks'))
        for key in wpa.__artifacts_v2__:
            self.assertEqual(getattr(wpa, key).__wrapped__.__module__, wpa.__name__)

    def test_identity_rows_as_public(self):
        self.write('data/vendor/wifi/wpa', 'p2p_supplicant.conf',
                   'device_name="Example 1" # set by the user\np2p_device_persistent_mac_addr=02:00:00:00:00:04\n')
        rows = run(self.root, 'wifiSupplicantConfig')[0]
        self.assertEqual([(r['Key'], r['Value'], r['Line']) for r in rows],
                         [('device_name', '"Example 1"', 1),
                          ('p2p_device_persistent_mac_addr', '02:00:00:00:00:04', 2)])

    def test_decode_ssid(self):
        self.assertEqual(wpa.base.decode_ssid('ff'), '')
        self.assertEqual(wpa.base.decode_ssid('P"a\\x41"'), '')

    def test_malformed(self):
        self.write('data/vendor/wifi/wpa', 'wpa_supplicant.conf', 'network={\n\xff\x00ssid\n}}\n')
        rows = run(self.root, 'lexisWifiSupplicantNetworks')[0]
        self.assertEqual(len(rows), 1)


if __name__ == '__main__':
    unittest.main()
