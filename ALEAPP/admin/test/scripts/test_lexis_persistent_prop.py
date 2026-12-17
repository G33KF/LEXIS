"""LEXIS extension of the public persistentProp (patches/persistentProp.diff), the test removed from
test_lexis_artifacts.py by Task 170 restored: Store Records and Matched Text Observations are the public ones through the
LEXIS module, and a store larger than the 16 MiB read says so in the run log. The store layout is the real one (a
repeated record, name = field 1, value = field 2); names are real property names, values are invented."""
import datetime
import pathlib
import sys
import tempfile
import unittest
from types import SimpleNamespace
from unittest.mock import patch

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_PersistentProp  # pylint: disable=wrong-import-position


def context(root, paths):
    return SimpleNamespace(get_files_found=lambda: paths,
                           get_relative_path=lambda p: pathlib.Path(p).relative_to(root).as_posix())


def write(root, relative, content):
    path = root / relative
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(content if isinstance(content, bytes) else content.encode('utf-8'))
    return str(path)


def field(number, value):
    return bytes([number * 8 + 2, len(value)]) + value


def record(name, value):
    return field(1, field(1, name) + field(2, value))


class LexisPersistentPropTest(unittest.TestCase):
    def test_persistent_properties_store_records(self):
        """Every named record of the store, the boot reason lines left to Matched Text Observations; a text file
        gives no record."""
        self.assertTrue(LEXIS_PersistentProp.base.lexis_applied)
        self.assertLessEqual({'get_persistentProp', 'persistentPropertiesAll'}, set(LEXIS_PersistentProp.__artifacts_v2__))
        with tempfile.TemporaryDirectory() as folder:
            root = pathlib.Path(folder)
            proto = write(root, 'a/property/persistent_properties',
                          record(b'persist.sys.timezone', b'Europe/Rome')
                          + record(b'persist.sys.boot.reason.history', b'reboot,shell,1700000000\nreboot,bad\n'))
            text = write(root, 'b/property/persistent_properties', 'reboot,1700000000\n')
            headers, rows, source = LEXIS_PersistentProp.persistentPropertiesAll.__wrapped__(context(root, [proto, text]))  # pylint: disable=no-member
            self.assertEqual(headers, ('Property', 'Value', 'Record Order'))
            self.assertEqual(rows, [('persist.sys.timezone', 'Europe/Rome', 1),
                                    ('persist.sys.boot.reason.history', 'reboot,shell,1700000000\nreboot,bad\n', 2)])
            self.assertEqual(source, 'a/property/persistent_properties')
            _, rows, _ = LEXIS_PersistentProp.get_persistentProp.__wrapped__(context(root, [proto]))  # pylint: disable=no-member
            self.assertEqual(rows[0][0], datetime.datetime.fromtimestamp(1700000000, datetime.timezone.utc))

    def test_a_store_larger_than_the_read_limit_is_logged(self):
        with tempfile.TemporaryDirectory() as folder:
            root = pathlib.Path(folder)
            proto = write(root, 'a/property/persistent_properties', record(b'persist.sys.timezone', b'Europe/Rome'))
            logged = []
            with patch.object(LEXIS_PersistentProp.base, 'MAX_FILE_BYTES', 8), \
                    patch.object(LEXIS_PersistentProp.base, 'logfunc', logged.append):
                LEXIS_PersistentProp.base._load_store(proto, 'a/property/persistent_properties')  # pylint: disable=protected-access
            self.assertIn('Persistent properties: a/property/persistent_properties is larger than 8 bytes; '
                          'only the first 8 are read', logged)


if __name__ == '__main__':
    unittest.main()
