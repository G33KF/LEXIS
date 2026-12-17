"""lexis_mark: a stamped module carries the licence line and its token once; a copy is recognised by the token,
and by its functions after the token is removed and the names changed. Synthetic modules, temporary key."""
import os
import pathlib
import shutil
import sys
import tempfile
import unittest
from unittest import mock

sys.path.insert(0, str(pathlib.Path(__file__).parent))
import lexis_mark  # noqa: E402

MODULE = '''"""A module."""
def parse(rows):
    out = []
    for row in rows:
        out.append(row[::-1])
    return out
'''


class Marks(unittest.TestCase):

    def setUp(self):
        self.tmp = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.tmp, True)
        patcher = mock.patch.dict(os.environ, {'LEXIS_MARK_HOME': str(self.tmp / 'home')})
        patcher.start()
        self.addCleanup(patcher.stop)
        folder = self.tmp / 'repo' / 'ALEAPP' / 'scripts' / 'lexis_artifacts'
        folder.mkdir(parents=True)
        self.module = folder / 'LEXIS_Demo.py'
        self.module.write_text(MODULE, encoding='utf-8')

    def test_stamp_is_idempotent_and_the_module_still_parses(self):
        self.assertEqual(lexis_mark.stamp(self.tmp / 'repo')[0], 1)
        first = self.module.read_text(encoding='utf-8')
        self.assertEqual(lexis_mark.stamp(self.tmp / 'repo')[0], 0)
        self.assertEqual(first.count(lexis_mark.NOTICE), 1)
        self.assertEqual(first.count('_REV = '), 1)
        compile(first, 'm', 'exec')
        self.assertIn(lexis_mark.token(lexis_mark.key(), 'ALEAPP/LEXIS_Demo'), first)

    def test_a_copy_is_found_by_token_and_by_function_without_the_token(self):
        lexis_mark.stamp(self.tmp / 'repo')
        copy = self.tmp / 'suspect' / 'other_name.py'
        copy.parent.mkdir()
        copy.write_text(self.module.read_text(encoding='utf-8'), encoding='utf-8')
        self.assertTrue(any('token of ALEAPP/LEXIS_Demo' in hit for hit in lexis_mark.verify([copy.parent])))
        stripped = MODULE.replace('def parse', 'def renamed')
        copy.write_text(stripped, encoding='utf-8')
        hits = lexis_mark.verify([copy])
        self.assertEqual(len(hits), 1)
        self.assertIn('renamed() = ALEAPP/LEXIS_Demo.parse', hits[0])

    def test_a_module_derived_from_upstream_is_never_stamped_and_loses_a_mark(self):
        derived = self.module.with_name('LEXIS_Derived.py')
        body = MODULE + "__artifacts_v2__ = {'d': {'author': '@AlexisBrignoni, @G33KF, Claude'}}\n"
        derived.write_text(lexis_mark.NOTICE + '\n' + body + "_REV = '0123456789abcdef0123'\n", encoding='utf-8')
        wrapper = self.module.with_name('LEXIS_Wrapper.py')
        wrapper.write_text('import lexis_common\nlexis_common.extend(globals(), "x")\n', encoding='utf-8')
        lexis_mark.stamp(self.tmp / 'repo')
        self.assertEqual(derived.read_text(encoding='utf-8'), body)
        self.assertNotIn('_REV', wrapper.read_text(encoding='utf-8'))
        self.assertIn('_REV = ', self.module.read_text(encoding='utf-8'))
        self.assertEqual(set(lexis_mark.load_registry()['tokens'].values()), {'ALEAPP/LEXIS_Demo'})

    def test_an_unrelated_file_has_no_mark(self):
        lexis_mark.stamp(self.tmp / 'repo')
        other = self.tmp / 'other.py'
        other.write_text('def f(x):\n    return x\n', encoding='utf-8')
        self.assertEqual(lexis_mark.verify([other]), [])


class RepositoryModules(unittest.TestCase):
    """A new module of ours fails here until `python tools/lexis_mark.py stamp` is run (no key needed to check);
    a module derived from ALEAPP/iLEAPP must carry no mark."""

    def test_our_modules_carry_the_notice_and_a_token_and_derived_ones_none(self):
        wrong = []
        for name, path in lexis_mark.modules():
            text = path.read_text(encoding='utf-8')
            marked = lexis_mark.NOTICE in text or bool(lexis_mark.REV.search(text))
            if lexis_mark.ours(lexis_mark.unstamped(text)) != marked:
                wrong.append(name)
        self.assertEqual(wrong, [])


if __name__ == '__main__':
    unittest.main()
