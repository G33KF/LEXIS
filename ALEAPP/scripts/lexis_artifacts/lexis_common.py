"""LEXIS: helpers shared by the modules in lexis_artifacts.

This module has no ``__artifacts_v2__`` block, so the plugin loader skips it as an artifact."""
import base64
import binascii
import hashlib
import importlib.util
import os
import pathlib

from scripts.android_boot_reason import StoreError, read_persistent_properties
from scripts.ilapfuncs import logfunc

HERE = pathlib.Path(__file__).resolve().parent
ZONE_PROPERTY = 'persist.sys.timezone'


def load(path, name):
    """A private copy of the module at path, under name: its state is not shared with any other copy."""
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def load_source(path, source, name):
    """Module name executed from source as if read from path (its file name in tracebacks and in the report)."""
    module = importlib.util.module_from_spec(importlib.util.spec_from_loader(name, loader=None, origin=str(path)))
    module.__file__ = str(path)
    exec(compile(source, str(path), 'exec'), module.__dict__)  # pylint: disable=exec-used
    return module


PROTECTED = HERE / 'protected'  # only a note in the public copy: the sealed modules come inside each LE licence
LE_REQUESTS = 'LE licence requests: info@gk-forensics.com, https://gk-forensics.com'
_LXP = b'LXP1'


# The key that signs the reserved modules, here and not in a file beside them: the engine runs from a folder the user
# can write. Written by `LexisLicenze public <tree>`; None: this engine opens no reserved module.
LE_PUBLIC_KEY = '-----BEGIN PUBLIC KEY-----\nMFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAERW/Hdpgf+3OomYGBNVX5JnbCdDbh\n/mEaAOxJiObczPPJ2H0zl4e9DA5MVEH4h50q17Vpre2Isv+NU2mb4/2mWw==\n-----END PUBLIC KEY-----\n'  # written by LexisLicenze public
LE_ENVIRONMENT = {}  # LEXIS_LE_KEY, LEXIS_LE_LICENSE and LEXIS_LE_DIR, moved out of os.environ at first use


def _licence():
    """The module key, the licence's name and the folder where LEXIS wrote the licence's sealed modules. Taken out of
    os.environ the first time, so the other modules of the run (an examiner's custom artifacts included) and its
    subprocesses never see the key."""
    if not LE_ENVIRONMENT:
        LE_ENVIRONMENT.update(key=os.environ.pop('LEXIS_LE_KEY', ''),
                              licence=os.environ.pop('LEXIS_LE_LICENSE', '') or '(unnamed)',
                              folder=os.environ.pop('LEXIS_LE_DIR', ''))
    return LE_ENVIRONMENT['key'], LE_ENVIRONMENT['licence'], LE_ENVIRONMENT.get('folder', '')


def unseal(blob, code, key, public_pem):
    """The source sealed in blob for module code (LXP1 | key id | nonce | AES-256-GCM ciphertext | tag; plaintext =
    P-256 signature r||s of key id | code | 0 | source, then the source), or ValueError with the reason. Associated data =
    header + code. The signature binds key id and code too: every licence holder knows the key, so GCM alone would let
    one seal an older source, or another module's, under this code."""
    from Crypto.Cipher import AES  # pylint: disable=import-outside-toplevel
    from Crypto.Hash import SHA256  # pylint: disable=import-outside-toplevel
    from Crypto.PublicKey import ECC  # pylint: disable=import-outside-toplevel
    from Crypto.Signature import DSS  # pylint: disable=import-outside-toplevel
    if len(blob) < 32 + 64 + 16 or blob[:4] != _LXP:
        raise ValueError('not a protected module')
    if hashlib.sha256(key).digest()[:16] != blob[4:20]:
        raise ValueError('sealed with the key of another licence')
    gcm = AES.new(key, AES.MODE_GCM, nonce=blob[20:32])
    gcm.update(blob[:32] + code.encode('utf-8'))
    try:
        plain = gcm.decrypt_and_verify(blob[32:-16], blob[-16:])
    except ValueError:
        raise ValueError('altered, or sealed for another module') from None
    try:
        DSS.new(ECC.import_key(public_pem), 'fips-186-3').verify(
            SHA256.new(blob[4:20] + code.encode('utf-8') + b'\0' + plain[64:]), plain[:64])
    except ValueError:
        raise ValueError('not signed by LEXIS') from None
    return plain[64:].decode('utf-8')


def protected(code):
    """The reserved module code, sealed inside the LE licence (written by LEXIS to LEXIS_LE_DIR as <code>.lxp), opened with
    that licence's key (LEXIS_LE_KEY) and run from memory; None with the reason in the run log. Never raises: the module
    asking keeps working without it. The key is never written anywhere."""
    key, licence, folder = _licence()
    if not key:
        notice(f'LEXIS: {code} is a reserved module: it needs an LE licence (Tools > LE plugins). {LE_REQUESTS}')
        return None
    if not LE_PUBLIC_KEY:
        notice(f'LEXIS: reserved module {code} not loaded: this LEXIS carries no licence key')
        return None
    try:
        blob = (pathlib.Path(folder) if folder else PROTECTED).joinpath(f'{code}.lxp').read_bytes()
    except OSError:
        notice(f'LEXIS: reserved module {code} not loaded: the LE licence in use does not carry it')
        return None
    try:
        source = unseal(blob, code, base64.b64decode(key, validate=True), LE_PUBLIC_KEY)
    except (ValueError, binascii.Error, ImportError) as error:  # ImportError: a source run without PyCryptodome
        notice(f'LEXIS: reserved module {code} not loaded: {error}')
        return None
    try:
        module = load_source(PROTECTED / f'{code}.py', source, f'lexis_protected_{code}')
    except Exception as error:  # pylint: disable=broad-exception-caught  # a reserved module never stops the one importing it
        notice(f'LEXIS: reserved module {code} failed to start: {type(error).__name__}')
        return None
    notice(f'LEXIS: reserved modules unlocked by licence {licence}')
    return module


def apply_patch(text, diff):
    """text with the unified diff applied, in pure Python (the exe has no git). Each hunk needs its old lines exactly,
    at the recorded line or the nearest offset after the previous hunk; ValueError when the public file changed."""
    lines, hunks = text.splitlines(keepends=True), []
    for line in diff.splitlines(keepends=True):
        if line.startswith('@@'):
            hunks.append((int(line.split()[1][1:].split(',')[0]), [], []))
        elif hunks and line[:1] in (' ', '-', '+'):
            if line[0] != '+':
                hunks[-1][1].append(line[1:])
            if line[0] != '-':
                hunks[-1][2].append(line[1:])
    out, pos = [], 0
    for start, old, new in hunks:
        want, last = max(start - 1, pos), len(lines) - len(old)
        at = next((i for d in range(len(lines) + 1) for i in (want + d, want - d)
                   if pos <= i <= last and lines[i:i + len(old)] == old), None)
        if at is None:
            raise ValueError(f'hunk at line {start} no longer matches the public file')
        out += lines[pos:at] + new
        pos = at + len(old)
    return ''.join(out + lines[pos:])


def notice(message):
    """message for the run log (plugin_loader.NOTICES, logged once the log is open) and the console now."""
    from scripts import plugin_loader  # pylint: disable=import-outside-toplevel
    print(message)
    plugin_loader.NOTICES.append(message)


def load_base(name, private):
    """A private copy of the module name with the LEXIS changes: base/<name>.py (a LEXIS module that loads the public
    one and adds to it), else the public artifacts/<name>.py with patches/<name>.diff applied in memory, else the
    public module. When the LEXIS part fails (the public module changed) the public module is used and the run log
    says so: LEXIS never gives less than LEAPP."""
    live = HERE.parent / 'artifacts' / f'{name}.py'
    base, patch = HERE / 'base' / f'{name}.py', HERE / 'patches' / f'{name}.diff'
    try:
        module = None
        if base.exists():
            module = load(base, private)
        elif patch.exists():
            text = live.read_text(encoding='utf-8')
            module = load_source(live, apply_patch(text if text.endswith('\n') else text + '\n',
                                                   patch.read_text(encoding='utf-8')), private)
        if module is not None:
            module.lexis_applied = True  # the public fallback below has no mark (extend)
            return module
    except Exception as ex:  # pylint: disable=broad-exception-caught
        notice(f'LEXIS extension {name} not applied: {type(ex).__name__}: {ex}; the public module is used')
    return load(live, private)


def owned(namespace, func):
    """func, an artifact of a private copy, reported as run by the LEXIS module whose globals() is namespace:
    artifact_processor names the module from func.__module__, which is otherwise the private copy's name."""
    getattr(func, '__wrapped__', func).__module__ = namespace['__name__']
    return func


def extend(namespace, name):
    """The LEXIS module whose globals() is namespace becomes artifacts/<name>.py with the LEXIS part (load_base, form 3
    of the spec): every name of the patched module, for the modules that import them, and each of its artifacts
    reported as run by the LEXIS module. When the LEXIS part no longer applies the LEXIS module declares no artifact, so
    the public module runs and the report names it. Returns the patched module: tests patch names there, where they run."""
    module = load_base(name, f'lexis_{name.lower()}_base')
    if not getattr(module, 'lexis_applied', False):
        namespace['__artifacts_v2__'] = {}
        return module
    namespace.update({k: v for k, v in vars(module).items() if not k.startswith('__')})
    namespace['__artifacts_v2__'] = module.__artifacts_v2__
    for key in module.__artifacts_v2__:
        namespace[key] = owned(namespace, getattr(module, key))
    return module


def republish(namespace, module, note, date):
    """Every artifact of module published from the LEXIS module whose globals() is namespace, under its own key; the
    note and the LEXIS author go into the copy's own entry, which is the one the report reads."""
    for key, info in module.__artifacts_v2__.items():
        info['notes'] = (info.get('notes') or '') + note
        info['author'] = ', '.join(dict.fromkeys(a.strip() for a in f"{info.get('author', '')}, @G33KF, Claude".split(',') if a.strip()))
        info['last_update_date'] = date
        namespace['__artifacts_v2__'][key] = info
        namespace[key] = owned(namespace, getattr(module, key))


def is_sqlite(path):
    try:
        with open(path, 'rb') as handle:
            return handle.read(16) == b'SQLite format 3\x00'
    except OSError:
        return False


def persist_timezones(files, label):
    """The distinct persist.sys.timezone values of the persistent_properties files; label prefixes the log."""
    zones = set()
    for path in files:
        if os.path.basename(path) != 'persistent_properties':
            continue
        try:
            with open(path, 'rb') as f:
                records, _warning = read_persistent_properties(f.read())
        except (OSError, StoreError) as ex:
            logfunc(f'{label}: {os.path.basename(path)} not read ({ex})')
            continue
        zones.update(r.value.strip() for r in records if r.name == ZONE_PROPERTY and r.value.strip())
    return zones
