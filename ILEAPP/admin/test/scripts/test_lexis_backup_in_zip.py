"""LEXIS: a backup whose hashed files stay in the zip they came from.

LEXIS stages a UFED/UFADE advanced logical zip's Snapshot as Manifest.db and the plists
beside it, plus a marker naming the zip and the Snapshot's member prefix; FileSeekerItunes
reads each hashed file from the zip as it stages it. The inputs are built here.
"""
import contextlib
import io
import os
import pathlib
import plistlib
import sqlite3
import sys
import tempfile
import time
import unittest
import warnings
import zipfile

REPO_ROOT = pathlib.Path(__file__).resolve().parents[3]
sys.path.insert(0, str(REPO_ROOT))

from scripts import search_files  # pylint: disable=wrong-import-position

PREFIX = 'iPhoneDump/Backup Service/abcdef/Snapshot/'
FILE_ID = 'ab' + '0' * 38
PHOTOS_ID = 'cd' + '1' * 38


class BackupInZipTest(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()  # pylint: disable=consider-using-with
        self.addCleanup(self._tmp.cleanup)
        self.tmp = self._tmp.name

    def _backup(self, marker=True, extra=(), photos=False, parent='_lexis_itunes', rows=()):
        manifest = os.path.join(self.tmp, 'plain.db')
        db = sqlite3.connect(manifest)
        db.execute('CREATE TABLE Files (fileID TEXT, domain TEXT, relativePath TEXT, flags INTEGER, file BLOB)')
        for file_id, relative_path in ((FILE_ID, 'Library/SMS/sms.db'), *rows):
            db.execute('INSERT INTO Files VALUES (?, ?, ?, 1, ?)',
                       (file_id, 'HomeDomain', relative_path,
                        plistlib.dumps({'LastModified': 1706400000, 'Size': 3}, fmt=plistlib.PlistFormat.FMT_BINARY)))
        if photos:
            db.execute('INSERT INTO Files VALUES (?, ?, ?, 1, ?)',
                       (PHOTOS_ID, 'CameraRollDomain', 'Media/PhotoData/Photos.sqlite',
                        plistlib.dumps({'LastModified': 1706400000, 'Size': 6}, fmt=plistlib.PlistFormat.FMT_BINARY)))
        db.commit()
        db.close()
        zip_path = os.path.join(self.tmp, 'ufed.zip')
        with zipfile.ZipFile(zip_path, 'w') as archive:
            archive.write(manifest, PREFIX + 'Manifest.db')
            archive.writestr(f'{PREFIX}{FILE_ID[:2]}/{FILE_ID}', b'sms')
            for file_id, _ in rows:
                archive.writestr(f'{PREFIX}{file_id[:2]}/{file_id}', b'out')
            if photos:
                archive.writestr(f'{PREFIX}{PHOTOS_ID[:2]}/{PHOTOS_ID}', b'photos')
            for name, data in extra:
                archive.writestr(zipfile.ZipInfo(name, (2024, 1, 28, 10, 0, 0)), data)
        folder = os.path.join(self.tmp, parent, 'abcdef-12345678')  # where LEXIS stages it
        os.makedirs(folder)
        os.replace(manifest, os.path.join(folder, 'Manifest.db'))
        if marker:
            with open(os.path.join(folder, search_files.LEXIS_ZIP_MARKER), 'w', encoding='utf-8') as f:
                f.write(f'{zip_path}\n{PREFIX}\n')
        return folder

    def _seeker(self, folder):
        with contextlib.redirect_stdout(io.StringIO()):
            return search_files.FileSeekerItunes(folder, os.path.join(self.tmp, 'out'), 'db', None)

    def test_a_hashed_file_is_read_from_the_zip(self):
        seeker = self._seeker(self._backup())
        try:
            staged = seeker.search('*/Library/SMS/sms.db', return_on_first_hit=True)
            with open(staged, 'rb') as f:
                self.assertEqual(f.read(), b'sms')
            self.assertEqual(seeker.file_infos[staged].times[0], 1706400000)
        finally:
            seeker.cleanup()

    def test_a_relative_path_climbing_out_or_rooted_stays_in_the_data_folder(self):
        # Manifest.db Files rows as a backup stores them; the two relativePath values are crafted
        seeker = self._seeker(self._backup(rows=(('ef' + '2' * 38, '../../../../../../../climb.txt'),
                                                 ('ef' + '3' * 38, '/rooted.txt'))))
        out = os.path.realpath(os.path.join(self.tmp, 'out'))
        try:
            with contextlib.redirect_stdout(io.StringIO()):
                staged = seeker.search('*climb.txt') + seeker.search('*rooted.txt')
            self.assertEqual(len(staged), 2)
            for path in staged:
                self.assertTrue(os.path.realpath(path).startswith(out + os.sep), path)
                with open(path, 'rb') as f:
                    self.assertEqual(f.read(), b'out')
        finally:
            seeker.cleanup()

    def test_the_files_outside_the_backup_are_listed_from_the_zip(self):
        # from Alessio Ferrara's fork (github.com/Medvjed80/LEXIS): AFC media, app documents and
        # Lockdown Service files reach the artifacts too, read from the zip
        with warnings.catch_warnings():
            warnings.simplefilter('ignore', UserWarning)  # zipfile warns on the name stored twice
            folder = self._backup(extra=(
                ('iPhoneDump/AFC Service/DCIM/100APPLE/IMG_0001.JPG', b'jpeg'),
                ('iPhoneDump/AFC Service/Books/dup.epub', b'first'),
                ('iPhoneDump/AFC Service/Books/dup.epub', b'second'),
                ('iPhoneDump/Lockdown Service/device_values.plist', b'values'),
                ('iPhoneDump/../evil.txt', b'nope')))
        seeker = self._seeker(folder)
        try:
            self.assertNotIn('evil', ' '.join(seeker._lexis_extra))  # pylint: disable=protected-access
            staged = seeker.search('*/Media/DCIM/*/IMG_0001.JPG', return_on_first_hit=True)
            with open(staged, 'rb') as f:
                self.assertEqual(f.read(), b'jpeg')
            info = seeker.file_infos[staged]
            self.assertEqual(info.source_path, 'private/var/mobile/Media/DCIM/100APPLE/IMG_0001.JPG')
            self.assertEqual(os.path.getmtime(staged), time.mktime((2024, 1, 28, 10, 0, 0, 0, 0, -1)))
            books = seeker.search('*/Media/Books/*')
            contents = sorted(pathlib.Path(p).read_bytes() for p in books)
            self.assertEqual(contents, [b'first', b'second'])  # a name stored twice keeps both
            self.assertEqual(len(seeker.search('iPhoneDump/Lockdown Service/device_values.plist')), 1)
            self.assertTrue(seeker.search('*/Library/SMS/sms.db'))  # the backup's own files as before
        finally:
            seeker.cleanup()

    def test_a_live_sidecar_of_a_database_the_backup_holds_is_listed_apart(self):
        # a UFED advanced logical zip: Photos.sqlite from the backup, its -wal and -shm from AFC, of another moment;
        # beside the backup's database SQLite would apply them and leave it unreadable
        folder = self._backup(photos=True, extra=(
            ('iPhoneDump/AFC Service/PhotoData/Photos.sqlite-wal', b'wal'),
            ('iPhoneDump/AFC Service/PhotoData/Photos.sqlite-shm', b'shm'),
            ('iPhoneDump/AFC Service/PhotoData/Other.sqlite-wal', b'own')))
        seeker = self._seeker(folder)
        try:
            listed = sorted(k.replace(os.sep, '/') for k in seeker._lexis_extra)  # pylint: disable=protected-access
            self.assertEqual(listed, ['private/var/mobile/Media/PhotoData/Other.sqlite-wal',
                                      'private/var/mobile/Media/PhotoData/Photos~2.sqlite-shm',
                                      'private/var/mobile/Media/PhotoData/Photos~2.sqlite-wal'])
            with contextlib.redirect_stdout(io.StringIO()):
                found = seeker.search('*/Media/PhotoData/Photos.sqlite*')
            names = sorted(os.path.basename(p) for p in found)
            self.assertEqual(names, ['Photos.sqlite'])  # the backup's database alone, no sidecar beside it
        finally:
            seeker.cleanup()

    def test_a_utf8_name_stored_without_the_flag_is_read_as_utf8(self):
        # UFED writes UTF-8 names and leaves the UTF-8 flag unset; zipfile alone reads them as cp437
        class NoFlag(zipfile.ZipInfo):
            def _encodeFilenameFlags(self):
                return self.filename.encode('cp437'), self.flag_bits & ~0x800
        real = 'fs/Emoji/✨/中文.png'
        zip_path = os.path.join(self.tmp, 'noflag.zip')
        with zipfile.ZipFile(zip_path, 'w') as archive:
            archive.writestr(NoFlag(real.encode('utf-8').decode('cp437')), b'png')
            archive.writestr(NoFlag('fs/plain/été.txt'), b'cp437')  # a real cp437 name stays as stored
        with zipfile.ZipFile(zip_path) as plain:
            self.assertNotIn(real, plain.namelist())
        with contextlib.redirect_stdout(io.StringIO()):
            seeker = search_files.FileSeekerZip(zip_path, os.path.join(self.tmp, 'out'))
            try:
                self.assertIn(real, seeker.name_list)
                self.assertIn('fs/plain/été.txt', seeker.name_list)
                staged = seeker.search('*/Emoji/*/*.png', return_on_first_hit=True)
                self.assertEqual(os.path.basename(staged), '中文.png')
                with open(staged, 'rb') as f:
                    self.assertEqual(f.read(), b'png')
            finally:
                seeker.cleanup()

    def test_index_key(self):
        key = search_files._lexis_index_key  # pylint: disable=protected-access
        self.assertEqual(key('iPhoneDump/AFC Service/DCIM/a.jpg'), 'private/var/mobile/Media/DCIM/a.jpg')
        self.assertEqual(key('AFC Service/a'), 'private/var/mobile/Media/a')
        self.assertEqual(key('iPhoneDump/XAFC Service/a'), 'iPhoneDump/XAFC Service/a')
        self.assertEqual(key('iPhoneDump/Applications/x/AFC Service/a'), 'iPhoneDump/Applications/x/AFC Service/a')
        unique = search_files._lexis_unique  # pylint: disable=protected-access
        self.assertEqual(unique('a/b.txt', {'a/b.txt', 'a/b~2.txt'}), 'a/b~3.txt')
        self.assertEqual(unique('a.d/b', {'a.d/b'}), 'a.d/b~2')

    def test_without_the_marker_the_folder_alone_is_read(self):
        seeker = self._seeker(self._backup(marker=False))
        with contextlib.redirect_stdout(io.StringIO()):
            staged = seeker.search('*/Library/SMS/sms.db')
        self.assertFalse(any(os.path.exists(p) for p in staged))  # no file on disk, no zip to read it from

    def test_a_marker_lexis_did_not_stage_or_cannot_read_is_ignored(self):
        # a backup folder from the evidence may hold a marker: it never names the zip to read
        seeker = self._seeker(self._backup(parent='MobileSync'))
        self.assertIsNone(seeker._lexis_zip)  # pylint: disable=protected-access
        seeker.cleanup()
        folder = self._backup()
        with open(os.path.join(folder, search_files.LEXIS_ZIP_MARKER), 'w', encoding='utf-8') as f:
            f.write('one line only\n')
        seeker = self._seeker(folder)
        self.assertIsNone(seeker._lexis_zip)  # pylint: disable=protected-access
        seeker.cleanup()

    def test_an_mbdb_keybag_out_of_shape_is_not_derived(self):
        # tags as an mbdb keybag stores them (SALT, ITER, CLAS, WPKY); values invented
        def tag(name, value):
            return name + len(value).to_bytes(4, 'big') + value
        def keybag(iterations):
            return (tag(b'SALT', b'\x01' * 20) + tag(b'ITER', iterations)
                    + tag(b'CLAS', (1).to_bytes(4, 'big')) + tag(b'WPKY', b'\x02' * 40))
        keys = search_files._mbdb_keybag_class_keys  # pylint: disable=protected-access
        self.assertIsNone(keys(keybag((0x7FFFFFFF).to_bytes(4, 'big')), '1234'))  # hours of PBKDF2
        self.assertIsNone(keys(keybag(b'\xff' * 8), '1234'))  # past what PBKDF2 takes
        self.assertIsNone(keys('not bytes', '1234'))
        self.assertIsNone(keys(keybag((10).to_bytes(4, 'big')), '1234'))  # derived, but not the password


if __name__ == '__main__':
    unittest.main()
