"""lexis_ios reads the archived blobs of iOS system stores without failing the artifact: a malformed XML plist gives
nothing, and an NSURL's base (an NSURL of its own) is joined to its relative part. Archives built here, values invented."""
import pathlib
import plistlib
import sys
import unittest

ROOT = next(p for p in pathlib.Path(__file__).resolve().parents if (p / 'scripts' / 'plugin_loader.py').exists())
sys.path.insert(0, str(ROOT))
from scripts.lexis_artifacts import lexis_ios  # noqa: E402  pylint: disable=wrong-import-position

UID = plistlib.UID


def archive(objects):
    return plistlib.dumps({'$archiver': 'NSKeyedArchiver', '$version': 100000, '$top': {'root': UID(1)},
                           '$objects': ['$null', *objects]}, fmt=plistlib.PlistFormat.FMT_BINARY)


class LexisIosPlist(unittest.TestCase):
    def test_malformed_xml_plist_is_none(self):
        self.assertIsNone(lexis_ios.plist(b'<?xml version="1.0"?><plist><dict><key>a</'))
        self.assertEqual(lexis_ios.nska_url(b'<plist><dict>'), '')

    def test_url_joined_to_a_base_nsurl(self):
        blob = archive([{'NS.relative': UID(2), 'NS.base': UID(3)}, 'files/1', {'NS.relative': UID(4), 'NS.base': UID(0)},
                        'https://example.test/api/'])
        self.assertEqual(lexis_ios.nska_url(blob), 'https://example.test/api/files/1')

    def test_url_without_base(self):
        self.assertEqual(lexis_ios.nska_url(archive([{'NS.relative': UID(2), 'NS.base': UID(0)}, 'https://example.test/x'])),
                         'https://example.test/x')


if __name__ == '__main__':
    unittest.main()
