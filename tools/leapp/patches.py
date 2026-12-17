"""LEXIS changes to public ALEAPP/iLEAPP files, kept as one patch per file (Task 100, F2).

export: every file of the public base that the core folder holds changed becomes <core>/lexis_patches/<path>.diff.
check:  the base with every patch applied must equal the core folder (line ends aside).
apply:  what the sync (F5) runs on a new public copy; a patch that no longer applies is reported, never forced.

Usage: python patches.py export|check <core folder> <public base folder>
"""
import os
import pathlib
import shutil
import subprocess
import sys
import tempfile

PATCHES = 'lexis_patches'


def _text(path):
    """The file as text with LF line ends; None when it is not UTF-8 text."""
    try:
        return path.read_bytes().decode('utf-8').replace('\r\n', '\n')
    except UnicodeDecodeError:
        return None


def _git(args, cwd):
    # GIT_CEILING_DIRECTORIES: a temporary folder is never taken for part of an enclosing repository
    env = dict(os.environ, GIT_CEILING_DIRECTORIES=str(pathlib.Path(cwd).resolve().parent))
    return subprocess.run(['git', '-c', 'core.autocrlf=false', '-c', 'core.safecrlf=false', *args],
                          cwd=cwd, env=env, capture_output=True, check=False)


def changed(core, base):
    """(text files, binary files) of the base that the core folder holds with other content; a file the core folder
    does not hold (not vendored) is not a change."""
    texts, binary = [], []
    for path in sorted(p for p in base.rglob('*') if p.is_file() and '__pycache__' not in p.parts):  # bytecode a run left
        rel = path.relative_to(base).as_posix()
        mine = core / rel
        if not mine.is_file() or path.read_bytes() == mine.read_bytes():
            continue
        a, b = _text(path), _text(mine)
        if a is None or b is None:
            binary.append(rel)
        elif a != b:
            texts.append(rel)
    return sorted(texts), sorted(binary)


def _patched(core):
    root = core / PATCHES
    return sorted(d.relative_to(root).as_posix()[:-len('.diff')] for d in root.rglob('*.diff'))


def export(core, base):
    """Rewrites core/lexis_patches from scratch and returns the paths patched."""
    rels, binary = changed(core, base)
    if binary:
        raise SystemExit('binary files changed, a patch cannot hold them: ' + ', '.join(binary))
    out = core / PATCHES
    shutil.rmtree(out, ignore_errors=True)
    with tempfile.TemporaryDirectory() as tmp:
        tmp = pathlib.Path(tmp)
        for rel in rels:
            for side, src in (('base', base), ('local', core)):
                dst = tmp / side / rel
                dst.parent.mkdir(parents=True, exist_ok=True)
                dst.write_bytes(_text(src / rel).encode('utf-8'))
            diff = _git(['diff', '--no-index', '--no-color', '--src-prefix=a/', '--dst-prefix=b/',
                         f'base/{rel}', f'local/{rel}'], tmp).stdout
            target = out / f'{rel}.diff'
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(diff)
    out.mkdir(exist_ok=True)
    (out / '.gitattributes').write_text('*.diff -text\n', encoding='utf-8')
    return rels


def apply(core, target):
    """Every patch of core applied to the public copy at target (its patched files rewritten with LF first)."""
    failed = []
    for rel in _patched(core):
        path = target / rel
        if path.is_file() and _text(path) is not None:
            path.write_bytes(_text(path).encode('utf-8'))
        # -p2: the patch names a/base/<path> and b/local/<path>
        result = _git(['apply', '-p2', '--whitespace=nowarn', str(core / PATCHES / f'{rel}.diff')], target)
        if result.returncode:
            failed.append(f"{rel}: {result.stderr.decode('utf-8', 'replace').strip()}")
    return failed


def check(core, base):
    """[] when the base with every patch applied equals the core folder; otherwise what differs."""
    rels = _patched(core)
    with tempfile.TemporaryDirectory() as tmp:
        target = pathlib.Path(tmp)
        for rel in rels:
            (target / rel).parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(base / rel, target / rel)
        problems = apply(core, target)
        problems += [f'{rel}: patched base differs from the core folder' for rel in rels
                     if _text(target / rel) != _text(core / rel)]
    current, binary = changed(core, base)
    problems += [f'{rel}: changed but has no patch' for rel in sorted(set(current) - set(rels))]
    problems += [f'{rel}: binary file changed' for rel in binary]
    return problems


def main(argv):
    command, core, base = argv[1], pathlib.Path(argv[2]).resolve(), pathlib.Path(argv[3]).resolve()
    if command == 'export':
        print('\n'.join(export(core, base)))
        print('EXPORT END')
        return 0
    problems = check(core, base)
    print('\n'.join(problems) or 'patches ok')
    print('CHECK END')
    return 1 if problems else 0


if __name__ == '__main__':
    sys.exit(main(sys.argv))
