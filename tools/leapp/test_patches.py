"""tools/leapp/patches.py: LEXIS changes to public LEAPP files as one patch per file (Task 100, F2)."""
import pathlib
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import patches  # pylint: disable=wrong-import-position

# git apply anchors a hunk that starts at line 1 to the start of the file: real files have lines above our change
HEAD = b'import os\nimport sys\n\n\n'


def tree(root, files):
    for rel, data in files.items():
        path = root / rel
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)


class PatchesTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()  # pylint: disable=consider-using-with
        self.root = pathlib.Path(self.tmp.name)
        self.base, self.core = self.root / 'base', self.root / 'core'
        tree(self.base, {
            'scripts/a.py': HEAD + b'one\ntwo\nthree\n',
            'packaging/b.py': '﻿"""doc"""\nx = 1\n'.encode('utf-8'),
            'c.py': b'no newline',
            'same.py': b'same\n',
            'admin/test/data.zip': b'PK\x03\x04\xff',  # not vendored: missing in core
        })
        tree(self.core, {
            'scripts/a.py': HEAD.replace(b'\n', b'\r\n') + b'one\r\ntwo LEXIS\r\nthree\r\n',  # CRLF working copy
            'packaging/b.py': b'"""doc"""\nx = 1\n',          # BOM dropped
            'c.py': b'no newline\nLEXIS',
            'same.py': b'same\r\n',                             # only line ends differ
            'scripts/lexis_artifacts/m.py': b'ours\n',          # not public: never patched
        })

    def tearDown(self):
        self.tmp.cleanup()

    def test_export_writes_one_patch_per_changed_file(self):
        self.assertEqual(patches.export(self.core, self.base), ['c.py', 'packaging/b.py', 'scripts/a.py'])
        self.assertTrue((self.core / 'lexis_patches' / 'scripts' / 'a.py.diff').is_file())
        self.assertFalse((self.core / 'lexis_patches' / 'same.py.diff').exists())

    def test_check_passes_after_export(self):
        patches.export(self.core, self.base)
        self.assertEqual(patches.check(self.core, self.base), [])

    def test_check_reports_a_change_made_after_export(self):
        patches.export(self.core, self.base)
        (self.core / 'scripts' / 'a.py').write_bytes(HEAD + b'one\ntwo LEXIS again\nthree\n')
        self.assertTrue(any(p.startswith('scripts/a.py') for p in patches.check(self.core, self.base)))

    def test_check_reports_a_change_without_patch(self):
        patches.export(self.core, self.base)
        (self.core / 'same.py').write_bytes(b'changed\n')
        self.assertIn('same.py: changed but has no patch', patches.check(self.core, self.base))

    def test_apply_on_a_newer_public_copy(self):
        patches.export(self.core, self.base)
        newer = self.root / 'newer'
        tree(newer, {
            'scripts/a.py': b'zero\n' + HEAD + b'one\ntwo\nthree\n',  # a line added upstream above ours
            'packaging/b.py': '﻿"""doc"""\nx = 1\n'.encode('utf-8'),
            'c.py': b'rewritten upstream',
        })
        failed = patches.apply(self.core, newer)
        self.assertEqual([f.split(':')[0] for f in failed], ['c.py'])
        self.assertEqual((newer / 'scripts' / 'a.py').read_bytes(), b'zero\n' + HEAD + b'one\ntwo LEXIS\nthree\n')
        self.assertEqual((newer / 'packaging' / 'b.py').read_bytes(), b'"""doc"""\nx = 1\n')


if __name__ == '__main__':
    unittest.main()
