"""LEXIS: privateSmsBox.

The public scripts/artifacts/privateSmsBox.py with lexis_artifacts/patches/privateSmsBox.diff applied at run time
(lexis_common.extend): Private SMS Box - Messages, Call Log and Contacts with the upstream columns first and their
values, then Source File. Here each also gets the deleted records of privatesms.db carved
(lexis_carving.with_carving). When the patch no longer applies, the public module runs under its own name."""
from scripts.ilapfuncs import artifact_processor
from scripts.lexis_artifacts.lexis_common import HERE, extend, load

__artifacts_v2__ = {}
base = extend(globals(), 'privateSmsBox')
tables = load(HERE / 'lexis_tables.py', 'lexis_tables_helper_privatesmsbox')


def _carved(key):
    """The patched artifact key with the deleted records of each privatesms.db carved."""
    run = getattr(base, key).__wrapped__

    def artifact(context):
        return tables.carving.with_carving(run, context, key, tables.stores(context, 'privatesms.db'))
    artifact.__name__ = artifact.__qualname__ = key
    return artifact_processor(artifact)


for _key in list(__artifacts_v2__):  # empty when the patch no longer applies
    __artifacts_v2__[_key]['notes'] += (' LEXIS: Source File names the database of each row; deleted records are '
                                        'carved and marked in Record Status (lexis_carving).')
    globals()[_key] = _carved(_key)
