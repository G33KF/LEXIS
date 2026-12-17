"""LEXIS upstream guard: the LEXIS modules stay valid when ALEAPP/iLEAPP is updated.

scripts/lexis_artifacts/ replaces standard artifacts by declaring the same key (the
upstream loader overrides a key found in a second folder) and adds keys of its own.
An upstream update can break that silently, so this test fails when:
- the loader no longer loads lexis_artifacts after scripts/artifacts, or drops the
  accounts layer; the build no longer names the lexis_artifacts modules;
- a standard file that LEXIS overrides changed upstream (check the LEXIS module, then record again);
- a LEXIS patch (patches/) no longer applies to the public file, or a LEXIS base (base/) no longer loads;
- upstream removed or renamed an overridden key (the LEXIS module would run beside it);
- upstream added a key or a display name a LEXIS module also uses (shadowing).

Record after merging: python admin/.../test_lexis_upstream_guard.py --record
The same file is kept in ALEAPP and iLEAPP."""
import ast
import functools
import hashlib
import importlib.util
import inspect
import json
import pathlib
import sys
import unittest
from collections import Counter

ROOT = next(p for p in pathlib.Path(__file__).resolve().parents if (p / 'scripts' / 'plugin_loader.py').is_file())
STD = ROOT / 'scripts' / 'artifacts'
LEX = ROOT / 'scripts' / 'lexis_artifacts'
MANIFEST = LEX / 'upstream_base.json'
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))


def _keys(folder):
    """Artifact key -> file name, read from the source without importing it."""
    res = {}
    for f in sorted(folder.glob('*.py')):
        for node in ast.parse(f.read_text(encoding='utf-8')).body:
            if (isinstance(node, ast.Assign) and isinstance(node.value, ast.Dict)
                    and any(getattr(t, 'id', '') == '__artifacts_v2__' for t in node.targets)):
                res.update({k.value: f.name for k in node.value.keys if isinstance(k, ast.Constant)})
    return res


@functools.lru_cache(maxsize=1)
def _lexis_keys():
    """The LEXIS keys as the loader sees them: several modules build their block at import."""
    from scripts import plugin_loader  # pylint: disable=import-outside-toplevel
    return frozenset(p.name for p in plugin_loader.PluginLoader([LEX]).plugins)


def _hash(path):
    return hashlib.sha256(path.read_bytes().replace(b'\r\n', b'\n')).hexdigest()


def _current():
    std, lex = _keys(STD), _lexis_keys()
    keys = {k: std[k] for k in sorted(lex) if k in std}
    files = sorted(set(keys.values()))
    return {
        'overrides': {f: _hash(STD / f) for f in files},
        'keys': keys,
    }


def record():
    MANIFEST.write_text(json.dumps(_current(), indent=1, sort_keys=True) + '\n', encoding='utf-8')
    print(f'recorded {MANIFEST}')


class UpstreamGuard(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.base = json.loads(MANIFEST.read_text(encoding='utf-8'))
        cls.now = _current()

    def test_loader_loads_lexis_after_standard(self):
        from scripts import plugin_loader  # pylint: disable=import-outside-toplevel
        self.assertIn('_accounts_wrap', inspect.getsource(plugin_loader.PluginLoader._load_plugins),  # pylint: disable=protected-access
                      'the loader lost the LEXIS accounts layer')
        loader = plugin_loader.PluginLoader()
        paths = loader._plugin_paths  # pylint: disable=protected-access
        self.assertEqual(paths[:2], [plugin_loader.PLUGINPATH, plugin_loader.LEXISPATH],
                         'the loader no longer loads lexis_artifacts after scripts/artifacts')
        sources = loader._plugin_sources  # pylint: disable=protected-access
        wrong = sorted(k for k in _lexis_keys() if sources.get(k) != plugin_loader.LEXISPATH)
        self.assertEqual(wrong, [], 'LEXIS keys not served by lexis_artifacts')
        names = Counter(p.artifact_info.get('name') for p in loader.plugins if isinstance(p.artifact_info, dict))
        self.assertEqual(sorted(n for n, c in names.items() if c > 1 and n), [],
                         'a display name is used by a standard and a LEXIS artifact')

    def test_loader_skips_a_module_that_fails_to_import(self):
        """From Alessio Ferrara's fork (github.com/Medvjed80/LEXIS): one bad module does not empty the list."""
        import tempfile  # pylint: disable=import-outside-toplevel
        from scripts import plugin_loader  # pylint: disable=import-outside-toplevel
        with tempfile.TemporaryDirectory() as d:
            (pathlib.Path(d) / 'bad.py').write_text('import no_such_module_lexis\n__artifacts_v2__ = {}\n', encoding='utf-8')
            (pathlib.Path(d) / 'good.py').write_text(
                "__artifacts_v2__ = {'good': {'name': 'Good', 'category': 'Test', 'paths': ('*/x',), 'function': 'good'}}\n"
                "def good(context):\n    return (), [], ''\n", encoding='utf-8')
            self.assertEqual([p.name for p in plugin_loader.PluginLoader([pathlib.Path(d)]).plugins], ['good'])

    def test_failing_extension_gives_way_to_the_public_artifact(self):
        """Spec 2.3: a LEXIS function that raises is replaced, for that run, by the public one of the same key."""
        import tempfile  # pylint: disable=import-outside-toplevel
        from scripts import plugin_loader  # pylint: disable=import-outside-toplevel
        with tempfile.TemporaryDirectory() as d:
            std, lex = pathlib.Path(d, 'std'), pathlib.Path(d, 'lex')
            std.mkdir()
            lex.mkdir()
            block = "__artifacts_v2__ = {'k': {'name': 'K', 'category': 'Test', 'paths': ('*/x',), 'function': 'k'}}\n"
            (std / 'public.py').write_text(block + "def k(*args):\n    return 'public'\n", encoding='utf-8')
            (lex / 'ours.py').write_text(block + "def k(*args):\n    raise ValueError('changed')\n", encoding='utf-8')
            method = plugin_loader.PluginLoader([std, lex])['k'].method
            self.assertEqual(method(1, 2, 3, 4), 'public')
            self.assertEqual(method.module_ran, 'public')
            (lex / 'ours.py').write_text(block + "def k(*args):\n    return 'lexis'\n", encoding='utf-8')
            method = plugin_loader.PluginLoader([std, lex])['k'].method
            self.assertEqual((method(1, 2, 3, 4), method.module_ran), ('lexis', 'ours'))

    def test_a_skipped_module_is_kept_for_the_run_log(self):
        import tempfile  # pylint: disable=import-outside-toplevel
        from scripts import plugin_loader  # pylint: disable=import-outside-toplevel
        with tempfile.TemporaryDirectory() as d:
            (pathlib.Path(d) / 'bad.py').write_text('import no_such_module_lexis\n', encoding='utf-8')
            plugin_loader.PluginLoader([pathlib.Path(d)])
            self.assertTrue(any('bad.py' in n for n in plugin_loader.NOTICES), plugin_loader.NOTICES)

    def test_apply_patch(self):
        import difflib  # pylint: disable=import-outside-toplevel
        from scripts.lexis_artifacts import lexis_common as lc  # pylint: disable=import-outside-toplevel
        old = ''.join(f'line {i}\n' for i in range(1, 30))
        new = old.replace('line 5\n', 'line 5\nadded\n').replace('line 20\n', 'changed 20\n')
        diff = ''.join(difflib.unified_diff(old.splitlines(True), new.splitlines(True), 'a', 'b'))
        self.assertEqual(lc.apply_patch(old, diff), new)
        moved = 'header\nheader\n' + old  # the public file grew above the hunks: found at an offset
        self.assertEqual(lc.apply_patch(moved, diff), 'header\nheader\n' + new)
        with self.assertRaises(ValueError):  # the public file changed inside a hunk
            lc.apply_patch(old.replace('line 19\n', 'other\n'), diff)

    def test_lexis_patches_apply_and_bases_load(self):
        from scripts import plugin_loader  # pylint: disable=import-outside-toplevel
        from scripts.lexis_artifacts import lexis_common as lc  # pylint: disable=import-outside-toplevel
        names = sorted({p.stem for p in (LEX / 'patches').glob('*.diff')} | {p.stem for p in (LEX / 'base').glob('*.py')})
        plugin_loader.NOTICES.clear()
        for name in names:
            lc.load_base(name, f'lexis_guard_{name}')
        self.assertEqual(plugin_loader.NOTICES, [], 'a LEXIS patch or base no longer fits the public module')

    def test_extend_publishes_the_patch_or_nothing(self):
        """F4: a LEXIS module made by extend() has the patched module's artifacts, run as the LEXIS module; when the
        patch no longer applies it declares none, so the public module runs under its own name."""
        import difflib  # pylint: disable=import-outside-toplevel
        import tempfile  # pylint: disable=import-outside-toplevel
        from unittest import mock  # pylint: disable=import-outside-toplevel
        from scripts.lexis_artifacts import lexis_common as lc  # pylint: disable=import-outside-toplevel
        public = ("__artifacts_v2__ = {'k': {'name': 'K', 'category': 'Test', 'paths': ('*/x',), 'function': 'k'}}\n"
                  "def k(*args):\n    return 'public'\n")
        ours = public.replace("return 'public'", "return 'lexis'")
        diff = ''.join(difflib.unified_diff(public.splitlines(True), ours.splitlines(True), 'a', 'b'))
        with tempfile.TemporaryDirectory() as d:
            lex = pathlib.Path(d, 'lexis_artifacts')
            (lex / 'patches').mkdir(parents=True)
            pathlib.Path(d, 'artifacts').mkdir()
            (lex / 'patches' / 'pub.diff').write_text(diff, encoding='utf-8')
            for text, keys in ((public, ['k']), (public.replace('*/x', '*/y'), [])):
                pathlib.Path(d, 'artifacts', 'pub.py').write_text(text, encoding='utf-8')
                namespace = {'__name__': 'LEXIS_Pub'}
                with mock.patch.object(lc, 'HERE', lex):
                    lc.extend(namespace, 'pub')
                self.assertEqual(list(namespace['__artifacts_v2__']), keys)
            namespace = {'__name__': 'LEXIS_Pub'}
            pathlib.Path(d, 'artifacts', 'pub.py').write_text(public, encoding='utf-8')
            with mock.patch.object(lc, 'HERE', lex):
                lc.extend(namespace, 'pub')
            self.assertEqual((namespace['k'](), namespace['k'].__module__), ('lexis', 'LEXIS_Pub'))

    def test_build_names_lexis_modules(self):
        spec = importlib.util.spec_from_file_location('lexis_guard_build', ROOT / 'packaging' / 'build.py')
        build = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(build)
        self.assertTrue(any(m.startswith('scripts.lexis_artifacts.') for m in build.artifact_modules()),
                        'packaging/build.py no longer names the lexis_artifacts modules')

    def test_overridden_standard_files_unchanged(self):
        changed = sorted(f for f, h in self.base['overrides'].items()
                         if not (STD / f).is_file() or _hash(STD / f) != h)
        self.assertEqual(changed, [], 'upstream changed overridden files: merge into the LEXIS copy, then --record')

    def test_overridden_keys_still_upstream(self):
        std = _keys(STD)
        gone = sorted(k for k in self.base['keys'] if k not in std)
        self.assertEqual(gone, [], 'upstream removed or renamed overridden keys: LEXIS would run beside the new one')

    def test_no_new_collision(self):
        new = sorted(set(self.now['keys']) - set(self.base['keys']))
        self.assertEqual(new, [], 'a LEXIS key now shadows a standard key: check, then --record')


if __name__ == '__main__':
    if '--record' in sys.argv:
        record()
    else:
        unittest.main()
