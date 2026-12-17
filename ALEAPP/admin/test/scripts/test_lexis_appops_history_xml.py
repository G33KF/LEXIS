"""LEXIS_AppOpsHistoryXml (appOpsHistoryXml extension): the Android 10 additions, from a made-up interval file.

history_a10 follows the android10-release layout, which has no ftr level (history > ops > uid > pkg > op > st).
Every value is invented. The rest of the module is upstream's and is covered by test_appops_history_xml.py.
"""
import sys
import tempfile
import unittest
from pathlib import Path
from types import SimpleNamespace

sys.path.insert(0, str(Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_AppOpsHistoryXml as ah  # pylint: disable=wrong-import-position

REFERENCE = 1767225600  # 2026-01-01 00:00:00 UTC, in seconds
BASE = 900000
TOP_SELF_PROXIED = (200 << 31) | 0x1 | 0x8 | 0x40


def history_a10(begin, end, code=26, key=TOP_SELF_PROXIED):
    """The android10-release form: no ftr level, op directly under pkg."""
    return (f'<?xml version="1.0" encoding="utf-8"?>\n<history ver="2">'
            f'<ops beg="{begin}" end="{end}"><uid na="10002"><pkg na="com.example.old">'
            f'<op na="{code}"><st na="{key}" ac="2"/></op>'
            f'</pkg></uid></ops></history>')


class AppOpsHistoryXmlAndroid10Test(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.folder = Path(self.temp.name) / 'data' / 'system' / 'appops' / 'history'
        self.folder.mkdir(parents=True)

    def tearDown(self):
        self.temp.cleanup()

    def write(self, name, text):
        path = self.folder / f'{name}.xml'
        path.write_text(text)
        return name, str(path)

    def rows(self, files, num_ops=121, modified=REFERENCE, no_zone=None):
        shortest = min(files, key=lambda item: (len(str(item[0])), item[0]))[1]
        times = SimpleNamespace(modified=modified, modified_no_zone=no_zone)
        seeker = SimpleNamespace(file_infos={shortest: SimpleNamespace(times=times)})
        return ah._folder_rows(seeker, files, num_ops)  # pylint: disable=protected-access

    def test_extension_applied(self):
        self.assertTrue(getattr(ah.base, 'lexis_applied', False))
        self.assertEqual(set(ah.__artifacts_v2__), {'app_ops_history_xml', 'app_ops_history_xml_summary'})

    def test_android10_ops_directly_under_pkg(self):
        files = [self.write(BASE, history_a10(0, 900000, code=89))]
        row = self.rows(files, num_ops=90)[0]
        self.assertEqual(row[4:14], ('com.example.old', '10002', 'READ_DEVICE_IDENTIFIERS', '89', '',
                                     'TOP', 'SELF | TRUSTED_PROXIED | 64', '2', '', ''))
        self.assertEqual((row[14], row[15]), (900000, 0))
        code_90 = [self.write(BASE, history_a10(0, 900000, code=90))]
        self.assertEqual(self.rows(code_90, num_ops=90)[0][6:8], ('', '90'))

    def test_sdk_29_names_codes_below_90(self):
        prop = Path(self.temp.name) / 'system' / 'build.prop'
        prop.parent.mkdir(parents=True, exist_ok=True)
        prop.write_text('ro.build.version.sdk=29\n')
        self.assertEqual(ah._num_ops(str(self.folder), [str(prop)], []), (90, str(prop)))  # pylint: disable=protected-access
        # no release found: codes 90 to 99 exist only from Android 11, so they keep their names
        self.assertEqual(ah._num_ops(str(self.folder), [], [])[0], 100)  # pylint: disable=protected-access


if __name__ == '__main__':
    unittest.main()
