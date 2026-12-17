"""LEXIS_AppContainers gives one row per container metadata plist and skips a plist that is not a dictionary."""
import pathlib
import plistlib
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[2]))
from scripts.lexis_artifacts import LEXIS_AppContainers as lexis  # pylint: disable=wrong-import-position

NAME = '.com.apple.mobile_container_manager.metadata.plist'
DATA = '11111111-2222-3333-4444-555555555555'
BUNDLE = '99999999-8888-7777-6666-555555555555'
BROKEN = 'AAAAAAAA-0000-0000-0000-000000000000'


class Context:
    def __init__(self, files):
        self.files = files

    def get_files_found(self):
        return self.files

    @staticmethod
    def get_relative_path(path):
        return path


class TestAppContainers(unittest.TestCase):
    def test_a_row_per_container_and_a_non_dict_plist_is_skipped(self):
        root = pathlib.Path(tempfile.mkdtemp())
        files = []
        for kind, guid, value in (('mobile/Containers/Data/Application', DATA, {'MCMMetadataIdentifier': 'org.example.app'}),
                                  ('containers/Bundle/Application', BUNDLE, {'MCMMetadataIdentifier': 'org.example.app'}),
                                  ('mobile/Containers/Data/Application', BROKEN, ['not', 'a', 'dict'])):
            folder = root / 'private/var' / kind / guid
            folder.mkdir(parents=True)
            (folder / NAME).write_bytes(plistlib.dumps(value))
            files.append(str(folder / NAME))
        headers, rows, source = lexis.lexisAppContainers.__wrapped__(Context(files))
        self.assertEqual(headers, ('Bundle ID', 'Type', 'Directory GUID', 'Path'))
        self.assertEqual(sorted(r[:3] for r in rows), [('org.example.app', 'Bundle/Application', BUNDLE),
                                                       ('org.example.app', 'Data/Application', DATA)])
        self.assertNotIn(BROKEN, source)
        self.assertEqual(len(source.split('\n')), 2)


if __name__ == '__main__':
    unittest.main()
