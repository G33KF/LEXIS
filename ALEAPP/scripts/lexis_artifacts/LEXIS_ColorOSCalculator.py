"""LEXIS: googleCalculator, which also reads the ColorOS calculator's Expressions.db (com.coloros.calculator).

Calculator - History is the public scripts/artifacts/googleCalculator.py with lexis_artifacts/patches/
googleCalculator.diff applied at run time (lexis_common.extend): the upstream columns first with their values, then
Stored Bytes (the expression blob in hex, so a decode can be checked). Here it also gets the deleted records of each
Expressions.db carved (lexis_carving.with_carving), Google and ColorOS alike. When the patch no longer applies, the
public module runs under its own name. It replaces LEXIS's own ColorOS Calculator - History
(coloros_calculator_history), which read the same database."""
from scripts.ilapfuncs import artifact_processor
from scripts.lexis_artifacts.lexis_common import HERE, extend, load

__artifacts_v2__ = {}
base = extend(globals(), 'googleCalculator')
tables = load(HERE / 'lexis_tables.py', 'lexis_tables_helper_calculator')


def _carved(key):
    """The patched artifact key with the deleted records of each Expressions.db carved."""
    run = getattr(base, key).__wrapped__

    def artifact(context):
        return tables.carving.with_carving(run, context, key, tables.stores(context, 'Expressions.db'))
    artifact.__name__ = artifact.__qualname__ = key
    return artifact_processor(artifact)


for _key in list(__artifacts_v2__):  # empty when the patch no longer applies
    __artifacts_v2__[_key]['notes'] += (' LEXIS: Stored Bytes is the expression column in hex. Deleted records are '
                                        'carved and marked in Record Status (lexis_carving).')
    globals()[_key] = _carved(_key)
