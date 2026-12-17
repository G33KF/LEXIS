"""Brings a LEAPP core to a newer public version, on a copy first (Task 100, F5; spec 2.4).

python tools/leapp_sync.py ALEAPP|iLEAPP <public folder> [--base <public folder the core is on>] [--prova]

1. copies the core folder, puts the public files over it (lexis_* untouched) and drops the public modules the
   new version removed, and with --base every other public file it removed (tests, helpers, results);
   reapplies <core>/lexis_patches;
2-3. runs the LEXIS tests on the copy, the upstream guard among them (hooks, module patches, bases, collisions,
   removed keys, changed overridden files);
4. writes docs/leapp-sync/<core>.md.
The core folder takes the new version only when every patch applies and every test passes, and never with --prova.
Fetching the public copy is a separate step the user authorises.
"""
import pathlib
import shutil
import subprocess
import sys
import tempfile

ROOT = pathlib.Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'tools' / 'leapp'))
import patches  # pylint: disable=wrong-import-position

SKIP = {'.git', '.venv', '__pycache__', 'build', 'dist', '.ruff_cache', '.claude-flow'}
TESTS = {'ALEAPP': ('admin/test/scripts', ['-m', 'pytest', '-q', '-p', 'no:cacheprovider']),
         'ILEAPP': ('admin/scripts', ['-m', 'unittest', 'discover', '-s', 'admin/scripts', '-p', 'test_lexis_*.py'])}


def public_files(public):
    return sorted(p.relative_to(public).as_posix() for p in public.rglob('*')
                  if p.is_file() and not SKIP.intersection(p.relative_to(public).parts))


def overlay(public, target, base=None):
    """The public files written over target; returns the public files target holds that public no longer has:
    the public modules, and with base (the public version target was on) every file base had and public dropped,
    tests, helpers and results included."""
    files = public_files(public)
    for rel in files:
        (target / rel).parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(public / rel, target / rel)
    kept = set(files)
    gone = {p.relative_to(target).as_posix() for p in (target / 'scripts' / 'artifacts').glob('*.py')}
    gone |= {rel for rel in public_files(base) if (target / rel).is_file()} if base else set()
    removed = sorted(gone - kept)
    for rel in removed:
        (target / rel).unlink()
    return removed


def run_tests(core, name, work):
    folder, cmd = TESTS[name]
    files = [] if name == 'ILEAPP' else sorted(p.relative_to(work).as_posix()
                                               for p in (work / folder).glob('test_lexis_*.py'))
    res = subprocess.run([str(core / '.venv' / 'Scripts' / 'python.exe'), *cmd, *files], cwd=work,
                         capture_output=True, text=True, encoding='utf-8', errors='replace', check=False)
    return res.returncode == 0, (res.stdout + res.stderr).strip()


def sync(name, public, prova, base=None):
    core = ROOT / name
    commit = subprocess.run(['git', 'rev-parse', '--short', 'HEAD'], cwd=public, capture_output=True, text=True,
                            check=False).stdout.strip() or '?'
    with tempfile.TemporaryDirectory() as tmp:
        work = pathlib.Path(tmp) / name
        shutil.copytree(core, work, ignore=lambda _d, names: [n for n in names if n in SKIP])
        removed = overlay(public, work, base)
        failed = patches.apply(core, work)
        ok, out = run_tests(core, name, work)
    applied = not failed and ok and not prova
    if applied:
        overlay(public, core, base)
        patches.apply(core, core)
    lines = [f'# Sync {name} al pubblico {commit}', '',
             f"Esito: {'versione nuova applicata' if applied else 'cartella del core invariata'}"
             f"{' (solo prova)' if prova else ''}.", '',
             f'## Patch del core non applicate ({len(failed)})', '', *[f'- {f}' for f in failed], '',
             f"## File pubblici tolti ({len(removed)}{'' if base else ', solo moduli: nessuna --base'})", '',
             *[f'- `{r}`' for r in removed], '',
             f"## Test LEXIS e guardia: {'passati' if ok else 'falliti'}", '', '```', *out.splitlines()[-200:], '```', '']
    report = ROOT / 'docs' / 'leapp-sync' / f'{name}.md'
    report.parent.mkdir(parents=True, exist_ok=True)
    report.write_text('\n'.join(lines), encoding='utf-8')
    print(f'{name} {commit}: patch fallite {len(failed)}, moduli tolti {len(removed)}, test {"ok" if ok else "KO"},'
          f' applicato {applied} -> {report}')
    return 0 if applied or (prova and not failed and ok) else 1


if __name__ == '__main__':
    args = [a for a in sys.argv[1:] if a != '--prova']
    old = args[args.index('--base') + 1] if '--base' in args else None
    sys.exit(sync({'aleapp': 'ALEAPP', 'ileapp': 'ILEAPP'}[args[0].lower()], pathlib.Path(args[1]).resolve(),
                  '--prova' in sys.argv, pathlib.Path(old).resolve() if old else None))
