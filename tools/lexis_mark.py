"""Authorship marks of the LEXIS modules (LICENSE).

  stamp            every module of ours (top level of <core>/scripts/lexis_artifacts, written only by @G33KF and Claude)
                   gets the licence line at the top and, at the end, a token only the holder of the private key can
                   compute (HMAC of the module name); the fingerprints of its functions go to a private registry with
                   the date. A module derived from ALEAPP/iLEAPP (another author, or one that extends or wraps an
                   upstream module) is never stamped: a mark left on one is removed.
  verify PATH...   in any file or folder: tokens of LEXIS modules (also in renamed files) and functions whose body is
                   identical to a registered one (also renamed).

The key and the registry live outside the repository (~/.lexis, or LEXIS_MARK_HOME). Keep a copy of both: without
the key a token cannot be shown to be ours, without the registry a copy with the tokens removed cannot be recognised.
"""
import ast
import datetime
import hashlib
import hmac
import json
import os
import pathlib
import re
import secrets
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
CORES = ('ALEAPP', 'ILEAPP')
NOTICE = '# LEXIS module (c) gk-forensics: free use as provided; its code may not be reused in other software - see LICENSE'
REV = re.compile(r"^_REV = '[0-9a-f]{20}'\r?\n?", re.M)
HEX = re.compile(r'\b[0-9a-f]{20}\b')
MIN_STATEMENTS = 3  # shorter bodies are too common to say anything
OURS = {'@G33KF', 'G33KF', 'Claude'}
AUTHOR = re.compile(r"""['"]author['"]\s*:\s*(['"])(.*?)\1""")
# extends a patched upstream module, loads it as its base, reuses its artifact or calls its function: derived from ALEAPP/iLEAPP
UPSTREAM = re.compile(r'lexis_common\.extend|\bextend\(globals\(\)|\bload_base\(|\b_base\b|__wrapped__')


def ours(text):
    """Written only by us: no other author declared, and nothing taken from an upstream module."""
    if UPSTREAM.search(text):
        return False
    return all({a.strip() for a in found.split(',') if a.strip()} <= OURS for _, found in AUTHOR.findall(text))


def home():
    path = pathlib.Path(os.environ.get('LEXIS_MARK_HOME') or pathlib.Path.home() / '.lexis')
    path.mkdir(parents=True, exist_ok=True)
    return path


def key():
    path = home() / 'mark.key'
    if not path.exists():
        path.write_bytes(secrets.token_bytes(32))
    return path.read_bytes()


def token(secret, name):
    return hmac.new(secret, b'LEXIS|' + name.encode(), hashlib.sha256).hexdigest()[:20]


def modules(root=ROOT):
    for core in CORES:
        for path in sorted((root / core / 'scripts' / 'lexis_artifacts').glob('*.py')):
            yield f'{core}/{path.stem}', path


def functions(text):
    """Fingerprint of each function body (names and docstrings ignored), so a renamed copy still matches."""
    try:
        tree = ast.parse(text)
    except SyntaxError:
        return {}
    found = {}
    for node in ast.walk(tree):
        if isinstance(node, (ast.FunctionDef, ast.AsyncFunctionDef)):
            body = node.body[1:] if ast.get_docstring(node) is not None else node.body
            if len(body) >= MIN_STATEMENTS:
                dump = ast.dump(ast.Module(body=body, type_ignores=[]))
                found[hashlib.sha256(dump.encode()).hexdigest()] = node.name
    return found


def stamped(text, tok):
    newline = '\r\n' if '\r\n' in text else '\n'
    lines = text.splitlines(keepends=True)
    shebang = lines.pop(0) if lines and lines[0].startswith('#!') else ''  # must stay the first line
    if lines and lines[0].startswith('# LEXIS module'):
        lines = lines[1:]
    body = REV.sub('', ''.join(lines))
    if body and not body.endswith(('\n', '\r')):
        body += newline
    return f'{shebang}{NOTICE}{newline}{body}_REV = {tok!r}{newline}'


def unstamped(text):
    lines = text.splitlines(keepends=True)
    shebang = lines.pop(0) if lines and lines[0].startswith('#!') else ''
    if lines and lines[0].startswith('# LEXIS module'):
        lines = lines[1:]
    return shebang + REV.sub('', ''.join(lines))


def load_registry():
    path = home() / 'mark-registry.json'
    return json.loads(path.read_text(encoding='utf-8')) if path.exists() else {'tokens': {}, 'functions': {}}


def stamp(root=ROOT):
    secret, registry, changed = key(), load_registry(), 0
    today = datetime.date.today().isoformat()
    for name, path in modules(root):
        with open(path, encoding='utf-8', newline='') as handle:
            text = handle.read()
        tok = token(secret, name)
        mine = ours(unstamped(text))
        new = stamped(text, tok) if mine else unstamped(text)
        if not mine:
            registry['tokens'].pop(tok, None)
            registry['functions'] = {d: f for d, f in registry['functions'].items() if f['module'] != name}
        if new != text:
            with open(path, 'w', encoding='utf-8', newline='') as handle:
                handle.write(new)
            changed += 1
        if not mine:
            continue
        registry['tokens'][tok] = name
        for digest, func in functions(new).items():
            registry['functions'].setdefault(digest, {'module': name, 'function': func, 'since': today})
    (home() / 'mark-registry.json').write_text(json.dumps(registry, indent=1, sort_keys=True), encoding='utf-8')
    return changed, len(registry['tokens']), len(registry['functions'])


def verify(paths):
    registry, hits = load_registry(), []
    files = [f for p in map(pathlib.Path, paths) for f in ([p] if p.is_file() else p.rglob('*')) if f.is_file()]
    for path in files:
        if path.stat().st_size > 20_000_000:
            continue
        text = path.read_bytes().decode('utf-8', 'ignore')
        for tok in set(HEX.findall(text)) & registry['tokens'].keys():
            hits.append(f'{path}: token of {registry["tokens"][tok]}')
        if path.suffix == '.py':
            for digest, func in functions(text).items():
                if digest in registry['functions']:
                    known = registry['functions'][digest]
                    hits.append(f'{path}: {func}() = {known["module"]}.{known["function"]} (since {known["since"]})')
    return hits


if __name__ == '__main__':
    if sys.argv[1:2] == ['stamp']:
        print('changed %d files; registry: %d modules, %d functions' % stamp())
    elif sys.argv[1:2] == ['verify'] and sys.argv[2:]:
        found = verify(sys.argv[2:])
        print('\n'.join(found) or 'no LEXIS mark found')
    else:
        sys.exit(__doc__)
