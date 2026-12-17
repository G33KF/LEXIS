"""tools/leapp/rebase.py: LEXIS patches carried to a newer upstream by a three-way merge (Task 100, F5)."""
import pathlib
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import rebase  # pylint: disable=wrong-import-position

HEAD = 'import os\nimport sys\n\n\n'
APPLY = ('def apply_patch(text, diff):\n'
         '    return text if not diff else text.replace("a = 1", "a = 1  # lexis")\n')


def tree(root, files):
    for rel, data in files.items():
        (root / rel).parent.mkdir(parents=True, exist_ok=True)
        (root / rel).write_text(data, encoding='utf-8')


class RebaseTest(unittest.TestCase):
    def test_rebase(self):
        with tempfile.TemporaryDirectory() as tmp:
            core, old, new, out = (pathlib.Path(tmp, n) for n in ('core', 'old', 'new', 'out'))
            tree(old, {'main.py': HEAD + 'x = 1\ny = 2\nz = 3\n', 'conflict.py': HEAD + 'k = 1\n',
                       'scripts/artifacts/mod.py': HEAD + 'a = 1\nc = 0\nd = 0\nb = 2\n'})
            tree(new, {'main.py': HEAD + 'x = 1\ny = 2\nz = 30\n', 'conflict.py': HEAD + 'k = 2\n',
                       'scripts/artifacts/mod.py': HEAD + 'a = 1\nc = 0\nd = 0\nb = 20\n'})
            tree(core, {'main.py': HEAD + 'x = 10\ny = 2\nz = 3\n', 'conflict.py': HEAD + 'k = 3\n',
                        'lexis_patches/main.py.diff': 'p', 'lexis_patches/conflict.py.diff': 'p',
                        'scripts/lexis_artifacts/__init__.py': '', 'scripts/__init__.py': '',
                        'scripts/lexis_artifacts/lexis_common.py': APPLY,
                        'scripts/lexis_artifacts/patches/mod.diff':
                            '--- a/scripts/artifacts/mod.py\n+++ b/scripts/lexis_artifacts/LEXIS_Mod.py\n@@ x\n'})
            conflicts, gone = rebase.rebase(core, old, new, out)
            self.assertEqual(gone, [])
            self.assertEqual(conflicts, ['conflict.py: 1'])
            self.assertEqual((out / 'main.py').read_text(encoding='utf-8'), HEAD + 'x = 10\ny = 2\nz = 30\n')
            diff = (out / 'scripts/lexis_artifacts/patches/mod.diff').read_text(encoding='utf-8')
            self.assertIn('+++ b/scripts/lexis_artifacts/LEXIS_Mod.py', diff)
            self.assertIn('+a = 1  # lexis', diff)
            self.assertNotIn('b = 2\n', diff.replace('b = 20', ''))


if __name__ == '__main__':
    unittest.main()
