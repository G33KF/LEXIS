"""LEXIS_GoogleMapsGmm: the public Google Maps Directions columns with their values, then Via, Copies, Row IDs, URL
Reading and Source File. gmm_storage_table with the real store's columns; every record and position is invented."""
import pathlib
import sqlite3
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts import plugin_loader  # pylint: disable=wrong-import-position
from scripts.artifacts import googleMapsGmm as public  # pylint: disable=wrong-import-position
from scripts.lexis_artifacts import LEXIS_GoogleMapsGmm as lexis  # pylint: disable=wrong-import-position

# the public googleMapsGmm.py columns first, in its order; the rest are LEXIS's
HEADERS = ('Directions URL', 'Latitude', 'Longitude', 'To Latitude', 'To Longitude', 'Row ID', 'Type', 'Via', 'Copies',
           'Row IDs', 'URL Reading', 'Source File')
STRING, TEXT = 'string field', 'text to the first control byte'


def varint(n):
    out = bytearray()
    while True:
        b = n & 0x7f
        n >>= 7
        out.append(b | (0x80 if n else 0))
        if not n:
            return bytes(out)


def field(url, tag=b'\x62'):
    """The URL as a protobuf string field (tag, varint length, text), between other fields as in a record."""
    raw = url.encode()
    return b'\x08\x03\x18\x00' + tag + varint(len(raw)) + raw + b'\x2a\x0cother-field!'


class Context:
    def __init__(self, files):
        self.files = [str(f) for f in files]

    def get_files_found(self):
        return self.files

    @staticmethod
    def get_relative_path(path):
        return path  # as the real Context does without a data folder


class TestGoogleMapsGmm(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        self.root = pathlib.Path(self.tmp.name)
        self.logged = ''

    def tearDown(self):
        self.tmp.cleanup()

    def build(self, records):
        path = self.root / 'data/data/com.google.android.apps.maps/databases/gmm_storage.db'
        path.parent.mkdir(parents=True)
        db = sqlite3.connect(path)
        db.execute('CREATE TABLE gmm_storage_table (_key_pri TEXT, _key_sec TEXT, _data BLOB)')
        db.executemany('INSERT INTO gmm_storage_table VALUES (?, ?, ?)', records)
        db.commit()
        db.close()
        return path

    def run_artifact(self, files):
        with patch.object(lexis.base, 'logfunc') as log:  # where the patched code runs
            headers, rows, source = lexis.get_googleMapsGmm.__wrapped__(Context(files))  # pylint: disable=no-member
        self.logged = ' '.join(str(c.args[0]) for c in log.call_args_list)
        self.assertEqual(tuple(headers), HEADERS)
        self.assertTrue(all(len(r) == len(HEADERS) for r in rows))
        _, standard, _ = public.get_googleMapsGmm.__wrapped__(Context(files))  # pylint: disable=no-member
        # the public rows, in order, with the public values
        self.assertEqual([tuple(r[:7]) for r in rows], [tuple(r) for r in standard])
        return [dict(zip(HEADERS, r)) for r in rows], source

    def one(self, url, tag=b'\x62'):
        rows, _ = self.run_artifact([self.build([('bundled', '1', field(url, tag))])])
        self.assertEqual(len(rows), 1)
        return rows[0]

    def test_start_and_destination_from_the_path(self):
        url = '/dir/10.1234567,20.1234567/11.123456,21.123456/data=!4m2!4m1!3e0'
        path = self.build([('bundled', '1', b'\xac\xed\x00\x05' + field(url) + b'\x00' * 40)])
        rows, source = self.run_artifact([path])
        self.assertEqual(len(rows), 1)
        r = rows[0]
        self.assertEqual(r['Directions URL'], 'https://google.com/maps' + url)  # exactly the URL, nothing after it
        self.assertEqual((r['Latitude'], r['Longitude']), ('10.1234567', '20.1234567'))
        self.assertEqual((r['To Latitude'], r['To Longitude']), ('11.123456', '21.123456'))
        self.assertEqual((r['Via'], r['Copies'], r['Row IDs'], r['Type'], r['URL Reading']),
                         ('', 1, '1', 'bundled', STRING))
        self.assertEqual((r['Source File'], source), (str(path), str(path)))
        self.assertEqual(self.logged, '')

    def test_long_url_two_byte_tag_and_length_destination_in_data(self):
        # a place name as the destination: the position is the last !2d (latitude) and !1d (longitude), as upstream
        url = ('/dir/12.5,22.5/' + 'Some+Invented+Place,+Via+Inventata+1,+00000+Nowhere' +
               '/data=!4m9!4m8!1m1!4e1!1m5!1m1!1s0x0:0x1!2m2!1d23.25!2d13.75!3e2')
        self.assertGreater(len(url), 127)
        r = self.one(url, tag=b'\x82\x01')  # field 16, wire type 2
        self.assertEqual(r['Directions URL'], 'https://google.com/maps' + url)
        self.assertEqual((r['Latitude'], r['Longitude']), ('12.5', '22.5'))
        self.assertEqual((r['To Latitude'], r['To Longitude']), ('13.75', '23.25'))

    def test_start_written_as_a_name_gives_no_position(self):
        r = self.one('/dir/My+Invented+Start/14.5,24.5/data=!4m2!4m1!3e1')
        self.assertEqual((r['Latitude'], r['Longitude']), ('', ''))
        self.assertEqual((r['To Latitude'], r['To Longitude']), ('14.5', '24.5'))

    def test_positions_between_start_and_destination_are_via(self):
        r = self.one('/dir/1.5,2.5/3.5,4.5/Invented+Stop/5.5,6.5/@3.0,4.0,10z/data=!4m2!4m1!3e0')
        self.assertEqual((r['Latitude'], r['To Latitude'], r['To Longitude']), ('1.5', '5.5', '6.5'))
        self.assertEqual(r['Via'], '3.5,4.5 | Invented Stop')

    def test_the_path_ends_at_the_first_view_parameter_or_query(self):
        for url in ('/dir/1.5,2.5/5.5,6.5/@3.0,4.0,10z/am=t/data=!3e0',
                    '/dir/1.5,2.5/5.5,6.5/data=!3m1!4b1/am=t',
                    '/dir/1.5,2.5/5.5,6.5?entry=ttu'):
            with self.subTest(url=url):
                self.tearDown(); self.setUp()  # noqa: E702  pylint: disable=multiple-statements
                r = self.one(url)
                self.assertEqual((r['Latitude'], r['To Latitude'], r['To Longitude'], r['Via']),
                                 ('1.5', '5.5', '6.5', ''))

    def test_a_name_with_accents_is_kept(self):
        r = self.one('/dir/1.5,2.5/Caffè+Inventato/data=!3e2')
        self.assertEqual((r['Latitude'], r['To Latitude']), ('1.5', ''))
        self.assertIn('Caffè', r['Directions URL'])

    def test_the_same_url_in_several_records_is_one_row_each_with_its_copies(self):
        blob = field('/dir/7.5,8.5/9.5,10.5/data=!4m2!4m1!3e0')
        other = field('/dir/7.5,8.5/9.75,10.75/data=!4m2!4m1!3e0')
        path = self.build([('bundled', '3', blob), ('bundled', '9', blob), ('CompletedNavigation', '1', b'\x00'),
                           ('bundled', '10', blob), ('bundled', '11', other), ('OtherType', '1', blob)])
        rows, _ = self.run_artifact([path])
        self.assertEqual([(r['Row ID'], r['Copies'], r['Row IDs'], r['Type']) for r in rows],
                         [(1, 3, '1, 2, 4', 'bundled'), (2, 3, '1, 2, 4', 'bundled'), (4, 3, '1, 2, 4', 'bundled'),
                          (5, 1, '5', 'bundled'), (6, 1, '6', 'OtherType')])

    def test_two_urls_in_one_record_and_a_dir_inside_a_url(self):
        blob = (field('/dir/1.25,2.25/3.25,4.25/data=!3e0') +
                field('/dir/5.25,6.25/7.25,8.25/data=!1sabc/dir/x!3e0'))  # the second /dir/ is inside the URL
        rows, _ = self.run_artifact([self.build([('bundled', '1', blob)])])
        self.assertEqual([r['To Latitude'] for r in rows], ['3.25', '7.25'])
        self.assertEqual(self.logged, '')

    def test_a_dir_that_does_not_start_a_string_field_is_read_as_text(self):
        # inside a full URL the "s" of "maps" would be a length (115) that fits in printable text, but the "p" before
        # it is not a string field's tag; after a varint field (0x08) a fitting length is not one either
        full = field('https://www.google.com/maps/dir/1.5,2.5/' + 'Invented+Place+Name+' * 6 + '/data=!3e0')
        url = '/dir/1.5,2.5/3.5,4.5/data=!3e0'
        varint_field = b'\x08' + bytes([len(url)]) + url.encode()
        rows, _ = self.run_artifact([self.build([('bundled', '1', full), ('bundled', '2', varint_field)])])
        self.assertEqual([(r['Row ID'], r['URL Reading'], r['Latitude']) for r in rows], [(1, TEXT, '1.5'), (2, TEXT, '1.5')])
        self.assertIn('2 /dir/ string', self.logged)

    def test_a_length_that_does_not_fit_or_control_bytes_are_read_as_text(self):
        url = '/dir/1.5,2.5/3.5,4.5/data=!3e0'
        long = b'\x62' + varint(len(url) + 500) + url.encode()  # longer than the record
        ctrl = field('/dir/1.5,2.5/3.5,\x014.5/data=!3e0')
        rows, _ = self.run_artifact([self.build([('bundled', '1', long), ('bundled', '2', ctrl)])])
        self.assertEqual([(r['Row ID'], r['URL Reading']) for r in rows], [(1, TEXT), (2, TEXT)])
        self.assertIn('2 /dir/ string', self.logged)

    def test_the_lexis_module_extends_the_standard_one(self):
        self.assertTrue(lexis.base.lexis_applied)  # patches/googleMapsGmm.diff applies to the live public file
        self.assertEqual(lexis.__artifacts_v2__['get_googleMapsGmm']['name'], 'Google Maps Directions')
        with patch('builtins.print'):
            specs = {spec.name: spec for spec in plugin_loader.PluginLoader().plugins}
        self.assertEqual(specs['get_googleMapsGmm'].module_name, 'LEXIS_GoogleMapsGmm')
        self.assertEqual(specs['get_googleMapsGmm_places'].module_name, 'LEXIS_GoogleMapsGmm')  # the public code


if __name__ == '__main__':
    unittest.main()
