"""LEXIS: helpers shared by the modules in lexis_artifacts.

This module has no ``__artifacts_v2__`` block, so the plugin loader skips it as an artifact."""
import importlib.util
import inspect
import pathlib

HERE = pathlib.Path(__file__).resolve().parent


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


def carved(info, func):
    """An artifact LEXIS_Carved publishes: a conversation view, run through artifact_processor with one parameter."""
    return ('conversation' in (info.get('data_views') or {}) and hasattr(func, '__wrapped__')
            and len(inspect.signature(func.__wrapped__).parameters) == 1)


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
