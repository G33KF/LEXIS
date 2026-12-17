"""LEXIS: magiskDaemon.

The five Magisk artifacts (Superuser Policies, Daemon Settings, Package and Process Lists, Daemon Log, Installation
Files) are the public scripts/artifacts/magiskDaemon.py with lexis_artifacts/patches/magiskDaemon.diff applied at run
time (lexis_common.extend): the upstream columns first with their values, then Source File on every artifact (upstream
adds it only when more than one database gave rows), and identical lines or files of a second copy reported once. Here
the three magisk.db artifacts also get the deleted records of the database carved (lexis_carving.with_carving). When
the patch no longer applies, the public module runs under its own name."""
from scripts.ilapfuncs import artifact_processor
from scripts.lexis_artifacts.lexis_common import HERE, extend, load

__artifacts_v2__ = {}
base = extend(globals(), 'magiskDaemon')
tables = load(HERE / 'lexis_tables.py', 'lexis_tables_helper_magisk_db')
_DATABASE = ('magisk_policies', 'magisk_settings', 'magisk_lists')


def _carved(key):
    """The patched artifact key with the deleted records of magisk.db carved."""
    run = getattr(base, key).__wrapped__

    def artifact(context):
        return tables.carving.with_carving(run, context, key, tables.stores(context, 'magisk.db'))
    artifact.__name__ = artifact.__qualname__ = key
    return artifact_processor(artifact)


for _key in list(__artifacts_v2__):  # empty when the patch no longer applies
    __artifacts_v2__[_key]['notes'] += ' LEXIS: Source File names the file of each row'
    if _key in _DATABASE:
        __artifacts_v2__[_key]['notes'] += '; deleted records are carved and marked in Record Status (lexis_carving).'
        globals()[_key] = _carved(_key)
    else:
        __artifacts_v2__[_key]['notes'] += '; identical content of a second copy of a file is reported once.'
