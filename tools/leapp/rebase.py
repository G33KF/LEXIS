"""The LEXIS patches carried to a newer upstream by a three-way merge (Task 100, F5).

python rebase.py <core folder> <old upstream folder> <new upstream folder> <output folder>

For each core patch (<core>/lexis_patches) and module patch (scripts/lexis_artifacts/patches) the LEXIS version is merged
with what upstream changed since the old base (git merge-file, local files only). Nothing in the core is written:
<output>/<path> holds every merged file, <output>/conflicts.txt the ones with conflict markers to resolve by hand.
"""
import difflib
import pathlib
import subprocess
import sys
import tempfile

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import patches  # pylint: disable=wrong-import-position

MODULES = 'scripts/lexis_artifacts/patches'


def merge(mine, old, new):
    """(merged text, conflict count) of git merge-file mine old new; all LF."""
    with tempfile.TemporaryDirectory() as tmp:
        paths = []
        for name, text in (('mine', mine), ('old', old), ('new', new)):
            path = pathlib.Path(tmp, name)
            path.write_bytes(text.encode('utf-8'))
            paths.append(str(path))
        res = subprocess.run(['git', 'merge-file', '-p', '-L', 'LEXIS', '-L', 'old upstream', '-L', 'new upstream',
                              *paths], capture_output=True, check=False)
    if res.returncode < 0:
        raise RuntimeError(res.stderr.decode('utf-8', 'replace'))
    return res.stdout.decode('utf-8'), res.returncode


def module_diff(public_rel, lexis_rel, public, lexis):
    """The module patch format: public file -> LEXIS file."""
    return ''.join(difflib.unified_diff(public.splitlines(keepends=True), lexis.splitlines(keepends=True),
                                        f'a/{public_rel}', f'b/{lexis_rel}'))


def lexis_name(diff):
    return next(line[6:].strip() for line in diff.splitlines() if line.startswith('+++ b/'))


def rebase(core, old, new, out):
    sys.path.insert(0, str(core))
    # the run-time applier itself, so a rebased patch is read exactly as LEXIS reads it
    from scripts.lexis_artifacts.lexis_common import apply_patch  # pylint: disable=import-outside-toplevel,import-error
    conflicts, gone = [], []
    for rel in patches._patched(core):  # pylint: disable=protected-access
        if not (new / rel).is_file():
            gone.append(rel)
            continue
        text, n = merge(patches._text(core / rel), patches._text(old / rel), patches._text(new / rel))  # pylint: disable=protected-access
        (out / rel).parent.mkdir(parents=True, exist_ok=True)
        (out / rel).write_bytes(text.encode('utf-8'))
        if n:
            conflicts.append(f'{rel}: {n}')
    for diff_path in sorted((core / MODULES).glob('*.diff')):
        rel = f'scripts/artifacts/{diff_path.stem}.py'
        if not (new / rel).is_file():
            gone.append(rel)
            continue
        diff = diff_path.read_text(encoding='utf-8')
        # a final newline added as lexis_common.load_base does before applying
        base_text, new_text = ((t if t.endswith('\n') else t + '\n')
                               for t in (patches._text(old / rel), patches._text(new / rel)))  # pylint: disable=protected-access
        text, n = merge(apply_patch(base_text, diff), base_text, new_text)
        target = out / MODULES / diff_path.name
        target.parent.mkdir(parents=True, exist_ok=True)
        if n:
            (out / MODULES / f'{diff_path.stem}.merged.py').write_bytes(text.encode('utf-8'))
            conflicts.append(f'{MODULES}/{diff_path.stem}.merged.py: {n}')
        else:
            target.write_bytes(module_diff(rel, lexis_name(diff), new_text, text).encode('utf-8'))
    out.mkdir(parents=True, exist_ok=True)
    (out / 'conflicts.txt').write_text('\n'.join(conflicts + [f'{g}: removed upstream' for g in gone]) + '\n',
                                       encoding='utf-8')
    return conflicts, gone


if __name__ == '__main__':
    c, g = rebase(*(pathlib.Path(a).resolve() for a in sys.argv[1:5]))
    print('\n'.join(c + g) or 'no conflicts')
    print(f'conflicts {len(c)} removed {len(g)} REBASE END')
