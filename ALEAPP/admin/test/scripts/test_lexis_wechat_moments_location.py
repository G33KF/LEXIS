"""LEXIS weChat (Android, base/weChat.py): a Moments post gets Latitude and Longitude only when both are stored in
field 6, so a post holding one coordinate is not placed on the equator or the prime meridian. Synthetic protobuf."""
import pathlib
import struct
import sys
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts.lexis_common import load_base  # pylint: disable=wrong-import-position

base = load_base('weChat', 'test_lexis_wechat_moments_base')


def location(*fields):
    """A SnsInfo content blob: field 5 text, field 6 a message holding the given (number, float) fixed32 fields."""
    inner = b''.join(bytes([number << 3 | 5]) + struct.pack('<f', value) for number, value in fields)
    return b'\x2a\x01x' + b'\x32' + bytes([len(inner)]) + inner


class MomentLocation(unittest.TestCase):
    def test_one_coordinate_gives_no_location(self):
        _, latitude, longitude, _, _ = base._moment_fields(location((1, 116.5)))  # pylint: disable=protected-access
        self.assertEqual((latitude, longitude), ('', ''))

    def test_both_coordinates_reported(self):
        _, latitude, longitude, _, _ = base._moment_fields(location((1, 116.5), (2, 39.5)))  # pylint: disable=protected-access
        self.assertEqual((latitude, longitude), (39.5, 116.5))


if __name__ == '__main__':
    unittest.main()
