"""tools/leapp_sync.py: the ALEAPP AGGIORNATO files go over the core, LEXIS files stay, dropped modules go (Task 100, F5)."""
import pathlib
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1]))
import leapp_sync  # pylint: disable=wrong-import-position


def tree(root, files):
    for rel, data in files.items():
        (root / rel).parent.mkdir(parents=True, exist_ok=True)
        (root / rel).write_text(data, encoding='utf-8')


class OverlayTest(unittest.TestCase):
    def test_overlay(self):
        with tempfile.TemporaryDirectory() as tmp:
            pub, core = pathlib.Path(tmp, 'pub'), pathlib.Path(tmp, 'core')
            tree(pub, {'scripts/artifacts/kept.py': 'new', 'scripts/artifacts/added.py': 'added', 'aleapp.py': 'main',
                       '.git/HEAD': 'ref', 'scripts/__pycache__/x.pyc': 'cache'})
            tree(core, {'scripts/artifacts/kept.py': 'old', 'scripts/artifacts/dropped.py': 'gone upstream',
                        'scripts/lexis_artifacts/LEXIS_X.py': 'ours', 'lexis_patches/aleapp.py.diff': 'patch'})
            self.assertEqual(leapp_sync.overlay(pub, core), ['scripts/artifacts/dropped.py'])
            self.assertEqual((core / 'scripts/artifacts/kept.py').read_text(encoding='utf-8'), 'new')
            self.assertTrue((core / 'scripts/artifacts/added.py').is_file())
            self.assertFalse((core / 'scripts/artifacts/dropped.py').exists())
            self.assertTrue((core / 'scripts/lexis_artifacts/LEXIS_X.py').is_file())
            self.assertTrue((core / 'lexis_patches/aleapp.py.diff').is_file())
            self.assertFalse((core / '.git').exists())
            self.assertFalse((core / 'scripts/__pycache__').exists())

    def test_overlay_with_base_drops_every_public_file_removed(self):
        with tempfile.TemporaryDirectory() as tmp:
            pub, old, core = pathlib.Path(tmp, 'pub'), pathlib.Path(tmp, 'old'), pathlib.Path(tmp, 'core')
            tree(pub, {'scripts/artifacts/kept.py': 'new', 'admin/test/scripts/test_kept.py': 'new'})
            tree(old, {'scripts/artifacts/kept.py': 'old', 'admin/test/scripts/test_kept.py': 'old',
                       'admin/test/scripts/test_gone.py': 'old', 'scripts/helper_gone.py': 'old'})
            tree(core, {'scripts/artifacts/kept.py': 'old', 'admin/test/scripts/test_kept.py': 'old',
                        'admin/test/scripts/test_gone.py': 'old', 'scripts/helper_gone.py': 'old',
                        'admin/test/scripts/test_lexis_x.py': 'ours', 'scripts/lexis_helper.py': 'ours'})
            self.assertEqual(leapp_sync.overlay(pub, core, old),
                             ['admin/test/scripts/test_gone.py', 'scripts/helper_gone.py'])
            self.assertTrue((core / 'admin/test/scripts/test_lexis_x.py').is_file())
            self.assertTrue((core / 'scripts/lexis_helper.py').is_file())


if __name__ == '__main__':
    unittest.main()
