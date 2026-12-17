"""LEXIS: the ABX reader takes the 16-bit lengths as unsigned, so a string or a byte array of 32768 bytes or more
(a notification channel with a long vibration pattern, on a real Android 12 image) no longer stops the file."""
import pathlib
import struct
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.ilapfuncs import abxread


def raw(data):
    return struct.pack('>H', len(data)) + data


def interned(name):
    return b'\xff\xff' + raw(name.encode('utf-8'))


class AbxLongStringsTest(unittest.TestCase):
    def test_strings_and_bytes_of_32768_and_more(self):
        long_text = 'v' * 45001
        blob = bytes(range(256)) * 130  # 33280 bytes
        data = (b'ABX\x00\x10'
                + b'\x32' + interned('channel')
                + b'\x2f' + interned('vibration') + raw(long_text.encode('utf-8'))   # string attribute
                + b'\x4f' + interned('blob') + raw(blob)                             # bytes attribute, hex
                + b'\x2f' + b'\x00\x00' + raw(b'again')                              # reference to "channel" as a name
                + b'\x33' + b'\x00\x00'                                              # end tag by reference
                + b'\x11')
        with tempfile.TemporaryDirectory() as folder:
            path = pathlib.Path(folder) / 'notification_policy.xml'
            path.write_bytes(data)
            root = abxread(str(path), False).getroot()
        self.assertEqual(root.tag, 'channel')
        self.assertEqual(root.attrib['vibration'], long_text)
        self.assertEqual(root.attrib['blob'], blob.hex())
        self.assertEqual(root.attrib['channel'], 'again')


if __name__ == '__main__':
    unittest.main()
